#!/usr/bin/env bash
set -euo pipefail

tag="${1:?Usage: eng/release-check.sh <tag>}"
if [ "$(git cat-file -t "refs/tags/$tag")" != "tag" ]; then
  echo "Not released: $tag carries no test record. Run eng/release-tests.sh and create the tag with the file it writes."
  exit 1
fi

commit="$(git rev-parse "refs/tags/$tag^{commit}")"
record="$(git for-each-ref --format='%(contents)' "refs/tags/$tag")"
first=""
for system in macos linux windows; do
  line="$(grep -E "^tests $system " <<< "$record" || true)"
  if ! [[ "$line" =~ ^tests\ $system\ total\ ([0-9]+)\ passed\ ([0-9]+)\ failed\ 0\ cancelled\ 0\ skipped\ 0\ commit\ $commit$ ]]; then
    echo "Not released: $tag has no full test run without failures on $system for commit $commit."
    echo "Found: ${line:-nothing}"
    exit 1
  fi
  total="${BASH_REMATCH[1]}"
  passed="${BASH_REMATCH[2]}"
  if [ "$total" != "$passed" ] || [ "$total" -lt 1000 ] || [ "$total" != "${first:-$total}" ]; then
    echo "Not released: $system ran $total tests and $passed passed; a full run has at least 1000 tests, all pass, and every system runs the same number."
    exit 1
  fi
  first="$total"
  echo "$line"
done
echo "All $first tests passed on macOS, Linux and Windows for this commit."
