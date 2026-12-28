#!/usr/bin/env bash
# Builds the libraries into web/feed, so that web/example can use them. Writes only into this folder.
# To run the example afterwards: export NUGET_PACKAGES=<this folder>/packages, then agni run main.agni in example/.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p feed
rm -f feed/*.nupkg
export NUGET_PACKAGES="$PWD/packages" NUGET_FALLBACK_PACKAGES="$HOME/.nuget/packages"
rm -rf packages/agni.web packages/agni.web.wire packages/agni.web.tool
dotnet build front -c Release -v q -nologo
dotnet pack wire -c Release -o feed -v q -nologo
dotnet pack tool -c Release -o feed -v q -nologo
dotnet pack watch-tool -c Release -o feed -v q -nologo
for folder in library example; do
    printf '<configuration><packageSources><clear /><add key="agniweb-here" value="%s/feed" /></packageSources></configuration>\n' "$PWD" > "$folder/nuget.config"
done
rm -rf library/bin library/agni.lock example/bin example/agni.lock library/.agni example/.agni
(cd library && agni build web.agni --pack)
cp library/bin/*.nupkg feed/
(cd example && agni check main.agni)
