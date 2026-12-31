#!/usr/bin/env bash
# Tries the way to production with real native builds, on macOS and Linux.
# AGNI_HERE may name a folder with an unreleased agni.dll. Run web/pack.sh first; this script takes the packages from web/feed. It works only in artifacts/try and port 5182.
set -uo pipefail
top="$(cd "$(dirname "$0")/../.." && pwd)"
try="$top/artifacts/try"
rm -rf "$try"
mkdir -p "$try"/{home,tmp,tools,site,evil,run}
[ -f "$top/web/feed/Agni.Web.Tool.0.3.0.nupkg" ] || { echo "run web/pack.sh first"; exit 2; }
export HOME="$try/home" TMPDIR="$try/tmp" NUGET_PACKAGES="$try/packages" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
unset NUGET_FALLBACK_PACKAGES
passed=0 failed=0
ok() { if [ "$1" = 0 ]; then passed=$((passed + 1)); echo "pass  $2"; else failed=$((failed + 1)); echo "FAIL  $2"; fi; }
now() { perl -MTime::HiRes=time -e 'printf "%d\n", time * 1000'; }
has() { grep -qF "$1" "$2"; }
site="$try/site"

printf '<configuration><packageSources><clear /><add key="here" value="%s/web/feed" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>\n' "$top" > "$site/nuget.config"
export AGNI_NUGET_CONFIG="$site/nuget.config"
cp "$top/web/example/main.agni" "$top/web/example/agni.toml" "$site/"
sed -i.bak 's/port: 51[0-9]*/port: 5182/' "$site/main.agni" && rm "$site/main.agni.bak"
if [ -n "${AGNI_HERE:-}" ]; then printf '#!/bin/sh\nexec dotnet "%s/agni.dll" "$@"\n' "$AGNI_HERE" > "$try/tools/agni"; chmod 755 "$try/tools/agni"; else dotnet tool install agni --version 2.1.0 --tool-path "$try/tools" --configfile "$site/nuget.config" > "$try/install.txt" 2>&1 || { cat "$try/install.txt"; exit 1; }; fi
dotnet tool install Agni.Web.Tool --version 0.3.0 --tool-path "$try/tools" --configfile "$site/nuget.config" > "$try/install.txt" 2>&1 || { cat "$try/install.txt"; exit 1; }
export PATH="$try/tools:$PATH"
cd "$site"
rm -rf "$try/tmp"; mkdir -p "$try/tmp"

if [ -n "${AGNI_HERE:-}" ]; then agni add > "$try/lock.txt" 2>&1 || { cat "$try/lock.txt"; exit 1; }; fi

echo "== build"
start=$(now); agniweb build main.agni > "$try/build.txt" 2>&1; code=$?; echo "first build, with downloads: $(($(now) - start)) ms"
cat "$try/build.txt"
ok $code "the website is built"
[ $code = 0 ] || exit 1
start=$(now); agniweb build main.agni > "$try/build.txt" 2>&1; ok $? "it is built again over the old one"; echo "second build: $(($(now) - start)) ms"
start=$(now); agni build main.agni > /dev/null; echo "of this, agni build alone: $(($(now) - start)) ms"
ls -l bin
[ "$(ls bin | sort | tr '\n' ' ')" = "agniweb-front main " ]; ok $? "bin holds only the two programs"
[ -z "$(ls -A "$try/tmp" | grep -E 'agniweb|agni-')" ]; ok $? "nothing is left in the temporary folder"
[ ! -e .agniweb-stage ]; ok $? "nothing is left beside bin"

stop() { kill "$1" 2> /dev/null; wait "$1" 2> /dev/null; for _ in $(seq 100); do pgrep -f "$try/moved/" > /dev/null || return 0; sleep 0.05; done; return 1; }
open() { for _ in $(seq 500); do [ "$(curl -s -o /dev/null -w '%{http_code}' http://localhost:5182/hello)" = 200 ] && return 0; sleep 0.01; done; return 1; }

echo "== moved, started from another folder, with false programs in that folder and on the PATH"
mkdir "$try/moved"; cp bin/* "$try/moved/"
for name in agniweb-front dotnet main; do printf '#!/bin/sh\ntouch "%s/evil/was-run"\n' "$try" > "$try/evil/$name"; chmod 755 "$try/evil/$name"; done
rm -f "$try/evil/was-run"
cd "$try/evil"
start=$(now); PATH="$try/evil:/usr/bin:/bin" DOTNET_ROOT= "$try/moved/main" > "$try/run/screen" 2>&1 & pid=$!
open; ok $? "it answers"; echo "start until the first answer: $(($(now) - start)) ms"
stop $pid; start=$(now); PATH="$try/evil:/usr/bin:/bin" "$try/moved/main" > "$try/run/screen" 2>&1 & pid=$!
open; ok $? "it answers after a second start"; echo "second start until the first answer: $(($(now) - start)) ms"
key=$(sed -n 's/^Key of ann: //p' "$try/run/screen")
[ "$(curl -s -H "Authorization: Bearer $key" -H 'Content-Type: application/json' -d '{"title":"a","count":3}' http://localhost:5182/echo)" = '{"title":"a","count":3}' ]; ok $? "a signed-in person can send data"
[ "$(curl -s -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' -d '{}' http://localhost:5182/echo)" = 401 ]; ok $? "a stranger cannot"
sleep 1
all=$(pgrep -f "$try/moved/")
echo "programs running: $(echo "$all" | wc -l | tr -d ' ')"; ps -o rss=,command= -p "$(echo "$all" | paste -sd, -)" | awk '{ sum += $1; n = split($2, part, "/"); print "  " part[n] ": " int($1 / 1024) " MB" } END { print "  together: " int(sum / 1024) " MB" }'
[ -r /proc/self/smaps_rollup ] && for p in $all; do awk '/^Pss:/ { print $2 }' "/proc/$p/smaps_rollup"; done | awk '{ sum += $1 } END { print "  together, shared parts counted once: " int(sum / 1024) " MB" }'
[ ! -e "$try/evil/was-run" ]; ok $? "the false programs were not run"
stop $pid; ok $? "everything ends with the program"

echo "== the front file is wrong"
refuse() { ( cd "$try/evil" && PATH="$try/evil:/usr/bin:/bin" perl -e 'alarm 20; exec @ARGV' "$try/moved/main" ) > "$try/run/screen" 2>&1; code=$?; [ $code -ne 0 ] && [ $code -lt 128 ] && has "$1" "$try/run/screen" && [ ! -e "$try/evil/was-run" ]; ok $? "$2 (exit code $code): $(tail -1 "$try/run/screen")"; }
front="$try/moved/agniweb-front"
rm "$front"; refuse "is missing" "missing"
cp "$site/bin/agniweb-front" "$front"; chmod 644 "$front"; refuse "may not be run" "not executable"
rm "$front"; printf 'not a program' > "$front"; chmod 755 "$front"; refuse "Not started" "not a program"
rm "$front"; ln -s "$site/bin/agniweb-front" "$front"; refuse "only a link" "a symbolic link"
rm "$front"; cp "$site/bin/agniweb-front" "$front"
order() { perl -e 'print pack("V", length $ARGV[0]), $ARGV[0]' "$1" | "$front" > "$try/run/screen" 2>&1; code=$?; [ $code = 1 ] && has "$2" "$try/run/screen"; ok $? "$3 (exit code $code): $(tail -1 "$try/run/screen")"; }
order '{"library":"0.0.9"}' "has version 0.3.0 and the program needs 0.0.9" "a program of another version"
order '{"site":{}}' "needs another version" "a program that names no version"
order '{"library":"0.3.0"}' "is not clear" "the right version with a broken order"

echo "== broken off in the middle"
cd "$site"
whole() { [ "$(ls bin 2> /dev/null | sort | tr '\n' ' ')" = "$1" ] && [ ! -e .agniweb-stage ] && [ -z "$(ls -A "$try/tmp" | grep -E 'agniweb|agni-')" ]; }
for signal in INT TERM HUP; do
    for wait in 0.3 1 2 3 4 5 6 7; do
        for old in none there; do
            if [ $old = none ]; then rm -rf bin; else mkdir -p bin; cp "$try/moved/main" "$try/moved/agniweb-front" bin/; fi
            perl -e '$SIG{INT} = "DEFAULT"; exec @ARGV' agniweb build main.agni > "$try/run/screen" 2>&1 & pid=$!
            sleep $wait; kill -$signal $pid 2> /dev/null; wait $pid; code=$?
            result="$(ls bin 2> /dev/null | sort | tr '\n' ' ')"
            if [ $old = none ] && [ $code -ne 0 ]; then whole "" || whole "agniweb-front main "; else whole "agniweb-front main "; fi
            ok $? "SIG$signal after $wait s, old website $old: exit code $code, bin: ${result:-no files}"
        done
    done
done
sleep 1
[ -z "$(ls -A "$try/tmp" | grep -E 'agniweb|agni-')" ]; ok $? "nothing is left in the temporary folder"
rm -rf bin; cp main.agni main.good; echo 'fn wrong(' >> main.agni; agniweb build main.agni > "$try/run/screen" 2>&1; code=$?
[ $code = 1 ] && [ ! -e bin ]; ok $? "a mistake in the program: exit code $code and no bin"; mv main.good main.agni

echo "== something is missing"
lacks() { agniweb="$try/tools/agniweb"; PATH="$1" "$agniweb" build main.agni > "$try/run/screen" 2>&1; code=$?; [ $code = 1 ] && has "$2" "$try/run/screen" && [ ! -e bin ]; ok $? "$3: $(tail -1 "$try/run/screen")"; }
dotnetroot="$(dirname "$(perl -MCwd=realpath -e 'print realpath($ARGV[0])' "$(command -v dotnet)")")"; export DOTNET_ROOT="$dotnetroot"
lacks "/usr/bin:/bin" "agni was not found" "no agni"
mkdir "$try/old"; printf '#!/bin/sh\necho 1.9.0\n' > "$try/old/agni"; chmod 755 "$try/old/agni"
lacks "$try/old:/usr/bin:/bin" "has 1.9.0" "an old agni"
unset DOTNET_ROOT

if [ "$(uname)" = Linux ]; then
    echo "== a root with only the needed system libraries and no .NET"
    agniweb build main.agni > /dev/null 2>&1
    for file in main agniweb-front; do echo "$file needs:"; ldd "bin/$file" | sed 's/ (0x.*//'; done
    root="$try/root"; mkdir -p "$root"/{app,tmp,proc,dev,work}; cp bin/* "$root/app/"
    for library in $(ldd bin/main bin/agniweb-front | grep -oE '/[^ ]+' | grep '\.so' | sort -u); do mkdir -p "$root$(dirname "$library")"; cp -L "$library" "$root$library"; done
    bare() { bwrap --bind "$root" / --proc /proc --dev /dev --tmpfs /tmp --chdir /work --unshare-pid --die-with-parent --clearenv /app/main > "$try/run/screen" 2>&1 & pid=$!; }
    bare; wait $pid; code=$?; [ $code != 0 ] && has "libssl" "$try/run/screen"; ok $? "without OpenSSL it does not start (exit code $code): $(tail -1 "$try/run/screen")"
    for library in $(ldconfig -p | awk '/x86-64|aarch64/ && /lib(ssl|crypto)\.so\.3 / { print $NF }'); do
        for one in "$library" $(ldd "$library" | grep -oE '/[^ ]+' | grep '\.so'); do mkdir -p "$root$(dirname "$one")"; [ -e "$root$one" ] || cp -L "$one" "$root$one"; done
    done
    echo "the whole root:"; (cd "$root" && find . -type f)
    bare; open; ok $? "it answers in the bare root with OpenSSL"; kill $pid; wait $pid 2> /dev/null; sed 's/^\(Key of [a-z]*: \).*/\1.../' "$try/run/screen"
    for file in main agniweb-front; do echo "$file needs at least $(grep -aoE 'GLIBC_2\.[0-9]+' "bin/$file" | sort -t. -k2 -n -u | tail -1)"; done
fi
echo "$passed passed, $failed failed"
[ $failed = 0 ]
