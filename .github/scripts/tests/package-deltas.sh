#!/usr/bin/env bash
# The test of package-deltas.sh, with a fake gh.
set -euo pipefail
script=$(cd "$(dirname "$0")/.." && pwd)/package-deltas.sh
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
fail() { echo "FAIL: $1" >&2; exit 1; }

mkdir "$tmp/bin"
cat > "$tmp/bin/gh" <<'G'
#!/usr/bin/env bash
if [ "$2" = list ]; then echo "$PREVIOUS"; else echo "$*" >> "$CALLS"; fi
G
chmod +x "$tmp/bin/gh"
export PATH="$tmp/bin:$PATH" CALLS="$tmp/calls"
: > "$CALLS"

PREVIOUS=2.3.2-9.gaaa bash "$script" fetch 2.3.2-10.gbbb prerelease "$tmp/out" > /dev/null
grep -q 'release download 2.3.2-9.gaaa' "$CALLS" || fail "the previous package is not downloaded"
: > "$CALLS"
for previous in "" 2.3.2-10.gbbb 2.3.2-11.gccc; do
  PREVIOUS=$previous bash "$script" fetch 2.3.2-10.gbbb prerelease "$tmp/out" > /dev/null
done
[ ! -s "$CALLS" ] || fail "a package that is not older is downloaded"

# twelve releases before: their differences, the package of the last one and the new one
cd "$tmp/out"
asset() { printf '{"Version":"%s","Type":"%s","FileName":"%s"}' "$1" "$2" "$3"; }
list=
for n in 12 11 10 9 8 7 6 5 4 3 2 1; do
  file=aiflow-1.0.0-$n.gabc123-delta.nupkg
  touch "$file"; echo "hash $file 1" >> RELEASES
  list+=$(asset "1.0.0-$n.gabc123" Delta "$file"),
done
for n in 11 12; do
  file=aiflow-1.0.0-$n.gabc123-full.nupkg
  touch "$file"; echo "hash $file 1" >> RELEASES
  list+=$(asset "1.0.0-$n.gabc123" Full "$file"),
done
echo "{\"Assets\":[${list%,}]}" > releases.win.json
bash "$script" trim 1.0.0-12.gabc123 .
expected=$( (echo aiflow-1.0.0-12.gabc123-full.nupkg; for n in 3 4 5 6 7 8 9 10 11 12; do echo "aiflow-1.0.0-$n.gabc123-delta.nupkg"; done) | sort)
[ "$(ls ./*.nupkg | sed 's|^\./||' | sort)" = "$expected" ] || fail "wrong files are left: $(ls)"
[ "$(jq -r '.Assets[].FileName' releases.win.json | tr -d '\r' | sort)" = "$expected" ] || fail "releases.win.json does not have the same files"
[ "$(cut -d' ' -f2 RELEASES | sort)" = "$expected" ] || fail "RELEASES does not have the same files"
echo ok
