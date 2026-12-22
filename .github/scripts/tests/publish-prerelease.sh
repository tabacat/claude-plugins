#!/usr/bin/env bash
# Tests of .github/scripts/publish-prerelease.sh in a temporary git repository. A stub of gh on PATH keeps the releases
# as files (<tag>: pre or stable) and logs the calls that change them, so nothing is published.
set -euo pipefail

script="$(cd "$(dirname "$0")/.." && pwd)/publish-prerelease.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

failures=0
check() { # name, expected, actual
  if [ "$2" = "$3" ]; then
    echo "ok   $1"
  else
    echo "FAIL $1: expected '$2', got '$3'"
    failures=$((failures + 1))
  fi
}

# An exported shell function `gh` of the caller would win over the stub on PATH.
unset -f gh
mkdir -p "$work/bin" "$work/files"
echo x > "$work/files/a.tar.gz"
echo notes > "$work/notes.md"
cat > "$work/bin/gh" <<'EOF'
#!/usr/bin/env bash
# gh release <command> [<tag>] ...
case "$2" in
  list) grep -lx pre "$STUB_RELEASES"/* 2>/dev/null | while read -r f; do basename "$f"; done ;;
  view) [ -f "$STUB_RELEASES/$3" ] ;;
  create)
    [ -z "${STUB_CREATE_FAILS:-}" ] || exit 1
    echo pre > "$STUB_RELEASES/$3"
    echo "create $3" >> "$STUB_LOG" ;;
  upload | edit) echo "$2 $3" >> "$STUB_LOG" ;;
  delete)
    rm "$STUB_RELEASES/$3"
    echo "delete $3" >> "$STUB_LOG" ;;
esac
EOF
chmod 755 "$work/bin/gh"

git init -q --bare "$work/origin.git"
git init -q -b master "$work/repo"
cd "$work/repo"
git config user.email test@example.invalid
git config user.name test
git config commit.gpgsign false
git config tag.gpgsign false
git remote add origin "$work/origin.git"
for c in one two three; do
  git commit -q --allow-empty -m "$c"
  git tag "at-$c"
done

setup() { # the releases before the run: <tag>=<pre|stable>@<commit>
  rm -rf "$work/releases"
  mkdir -p "$work/releases"
  : > "$work/log"
  for r in "$@"; do
    tag=${r%%=*}
    kind=${r#*=}
    echo "${kind%@*}" > "$work/releases/$tag"
    git tag -f "$tag" "at-${kind#*@}" >/dev/null
  done
}
run() { # version, commit, then env assignments; prints the calls on one line, `failed` when the script fails
  version=$1
  commit=$2
  shift 2
  result=""
  env "$@" PATH="$work/bin:$PATH" STUB_RELEASES="$work/releases" STUB_LOG="$work/log" GITHUB_STEP_SUMMARY=/dev/null \
    GITHUB_SHA="$(git rev-parse "at-$commit")" bash "$script" "$version" "$work/files" "$work/notes.md" \
    >/dev/null 2>&1 || result=" failed"
  echo "$(paste -sd, "$work/log")$result"
}
left() { (cd "$work/releases" && printf '%s\n' * | paste -sd,); }

setup 2.3.0=stable@one 2.3.1-1.gaaaaaaa=pre@one prerelease=pre@one
check "created before the old ones are deleted" "create 2.3.1-2.gbbbbbbb,delete 2.3.1-1.gaaaaaaa,delete prerelease" \
  "$(run 2.3.1-2.gbbbbbbb two)"
check "the stable release stays" "2.3.0,2.3.1-2.gbbbbbbb" "$(left)"

setup 2.3.1-1.gaaaaaaa=pre@one
check "a failed publish fails the script" " failed" "$(run 2.3.1-2.gbbbbbbb two STUB_CREATE_FAILS=1)"
check "a failed publish keeps the previous pre-release" "2.3.1-1.gaaaaaaa" "$(left)"

setup 2.3.1-3.gccccccc=pre@three
check "an older build changes nothing" "" "$(run 2.3.1-2.gbbbbbbb two)"

setup 2.3.1-1.gaaaaaaa=pre@one 2.3.1-2.gbbbbbbb=pre@two
check "a re-run replaces the files and is not deleted" \
  "upload 2.3.1-2.gbbbbbbb,edit 2.3.1-2.gbbbbbbb,delete 2.3.1-1.gaaaaaaa" "$(run 2.3.1-2.gbbbbbbb two)"

setup
check "the first pre-release" "create 2.3.1-2.gbbbbbbb" "$(run 2.3.1-2.gbbbbbbb two)"

git push -q origin at-one:refs/tags/prerelease
setup
run 2.3.1-2.gbbbbbbb two >/dev/null
check "the stray legacy tag is removed" "" "$(git ls-remote --tags origin)"

[ "$failures" -eq 0 ] || { echo "$failures failure(s)"; exit 1; }
echo "publish-prerelease.sh: all passed"
