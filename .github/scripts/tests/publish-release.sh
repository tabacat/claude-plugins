#!/usr/bin/env bash
# Tests of .github/scripts/publish-release.sh in a temporary git repository. A stub of gh on PATH keeps the releases as JSON
# files (<tag>, with the fields of `gh release view --json`) and logs the calls that change them, so nothing is published.
# Needs jq.
set -euo pipefail

script="$(cd "$(dirname "$0")/.." && pwd)/publish-release.sh"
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
set -euo pipefail
command=$2
file="$STUB_RELEASES/${3:-}"
all=" $* "
option() { # the value after the option $1
  local name=$1
  shift
  while [ $# -gt 0 ]; do
    if [ "$1" = "$name" ]; then echo "$2"; return; fi
    shift
  done
}
has() { case "$all" in *" $1 "*) return 0 ;; *) return 1 ;; esac; }
change() { jq "$1" "$file" > "$file.new" && mv "$file.new" "$file"; }
if [ "${STUB_FAILS:-}" = "$command" ]; then
  # another run has published this release meanwhile
  if [ -n "${STUB_RACE:-}" ]; then file="$STUB_RELEASES/$STUB_RACE"; change '.isDraft = false'; fi
  exit 1
fi
case "$command" in
  list) { cat "$STUB_RELEASES"/* 2>/dev/null || true; } | jq -s . | jq -r "$(option --jq "$@")" ;;
  view)
    [ -f "$file" ] || { echo "release not found" >&2; exit 1; }
    jq -r "$(option --jq "$@")" "$file" ;;
  create)
    jq -n --arg tag "$3" --arg target "$(option --target "$@")" \
      --argjson draft "$(has --draft && echo true || echo false)" \
      --argjson pre "$(has --prerelease && echo true || echo false)" \
      '{tagName: $tag, isDraft: $draft, isPrerelease: $pre, targetCommitish: $target}' > "$file"
    echo "create $3" >> "$STUB_LOG" ;;
  upload) echo "upload $3" >> "$STUB_LOG" ;;
  edit)
    if has --draft=false; then
      change '.isDraft = false'
      if has --latest; then echo "publish $3 latest" >> "$STUB_LOG"; else echo "publish $3" >> "$STUB_LOG"; fi
    else
      echo "edit $3" >> "$STUB_LOG"
    fi ;;
  delete)
    rm "$file"
    echo "delete $3" >> "$STUB_LOG" ;;
  *) exit 2 ;;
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

setup() { # the releases before the run: <tag>=<pre|stable>[-draft]@<commit>; a draft has no git tag
  local r tag kind commit
  rm -rf "$work/releases"
  mkdir -p "$work/releases"
  : > "$work/log"
  for r in "$@"; do
    tag=${r%%=*}
    kind=${r#*=}
    commit=$(git rev-parse "at-${kind#*@}")
    kind=${kind%@*}
    git tag -d "$tag" >/dev/null 2>&1 || true
    case "$kind" in *-draft) ;; *) git tag "$tag" "$commit" ;; esac
    jq -n --arg tag "$tag" --arg kind "$kind" --arg target "$commit" '{tagName: $tag, isDraft: ($kind | endswith("-draft")),
      isPrerelease: ($kind | startswith("pre")), targetCommitish: $target}' > "$work/releases/$tag"
  done
}
run() { # draft or publish, version, channel, commit, then env assignments; prints the calls, `failed` when the script fails
  local command=$1 version=$2 channel=$3 commit=$4 result="" more=()
  shift 4
  if [ "$command" = draft ]; then more=("$work/files" "$work/notes.md"); fi
  : > "$work/log"
  env "$@" PATH="$work/bin:$PATH" STUB_RELEASES="$work/releases" STUB_LOG="$work/log" GITHUB_STEP_SUMMARY=/dev/null \
    GITHUB_SHA="$(git rev-parse "at-$commit")" bash "$script" "$command" "$version" "$channel" ${more[@]+"${more[@]}"} \
    >"$work/out" 2>&1 || result=" failed"
  echo "$(paste -sd, "$work/log")$result"
}
left() { (cd "$work/releases" && printf '%s\n' * | paste -sd,); }
public() { find "$work/releases" -type f -exec cat {} + | jq -rs '[.[] | select(.isDraft | not) | .tagName] | sort | join(",")'; }

old=2.3.1-1.gaaaaaaa
new=2.3.1-2.gbbbbbbb
newer=2.3.1-3.gccccccc

setup 2.3.0=stable@one $old=pre@one prerelease=pre@one
check "a draft is created" "create $new" "$(run draft $new prerelease two)"
check "nothing is public before publish" "2.3.0,$old,prerelease" "$(public)"
check "the draft is of the commit of the run" "$(git rev-parse at-two)" "$(jq -r .targetCommitish "$work/releases/$new")"
check "public before the old ones are deleted" "publish $new,delete $old,delete prerelease" "$(run publish $new prerelease two)"
check "the stable release stays" "2.3.0,$new" "$(public)"

setup $old=pre@one $new=pre-draft@two
check "a failed publish fails the script" " failed" "$(run publish $new prerelease two STUB_FAILS=edit)"
check "a failed publish keeps the previous pre-release" "$old" "$(public)"

setup $old=pre@one
check "publish without a draft fails" " failed" "$(run publish $new prerelease two)"
check "the message names the draft" "1" "$(grep -c "there is no draft of $new" "$work/out")"
check "publish without a draft changes nothing" "$old" "$(left)"
check "a failed upload fails the script" " failed" "$(run draft $new prerelease two STUB_FAILS=create)"

setup $newer=pre@three $new=pre-draft@two
check "an older build uploads nothing" "" "$(run draft $new prerelease two)"
check "an older build publishes nothing" "" "$(run publish $new prerelease two)"
check "the newer pre-release stays" "$newer" "$(public)"

setup $newer=pre-draft@three
check "a newer draft does not stop the upload" "create $new" "$(run draft $new prerelease two)"
check "a newer draft does not stop the publish and stays" "publish $new" "$(run publish $new prerelease two)"
check "the newer draft is still a draft" "$new" "$(public)"

setup $newer=pre-draft@three
git tag $newer at-three
check "an upload that a newer publish has cut off is not an error" "" \
  "$(run draft $new prerelease two STUB_FAILS=create STUB_RACE=$newer)"

setup $old=pre-draft@one $new=pre-draft@two 2.3.1=stable-draft@one
check "an old draft is deleted, a stable draft stays" "publish $new,delete $old" "$(run publish $new prerelease two)"
check "the stable draft is left" "2.3.1,$new" "$(left)"

setup $new=pre-draft@two
check "a re-run makes the draft again" "delete $new,create $new" "$(run draft $new prerelease two)"

setup $old=pre@one $new=pre@two
check "a re-run replaces the files of a public release" "upload $new,edit $new" "$(run draft $new prerelease two)"
check "a public release is not deleted by its own re-run" "delete $old" "$(run publish $new prerelease two)"

setup 2.3.0=stable@one $old=pre@one $newer=pre-draft@one
check "a stable draft" "create 2.3.1" "$(run draft 2.3.1 stable two)"
check "a stable draft is not a pre-release" "false" "$(jq .isPrerelease "$work/releases/2.3.1")"
check "stable is latest and deletes nothing" "publish 2.3.1 latest" "$(run publish 2.3.1 stable two)"
check "every other release stays" "2.3.0,2.3.1,$old,$newer" "$(left)"
check "a re-run of a public stable release does not move latest" "" "$(run publish 2.3.1 stable two)"

setup 2.3.1=stable-draft@one
check "the draft of another commit is not published" " failed" "$(run publish 2.3.1 stable two)"
check "the draft of another commit is made again" "delete 2.3.1,create 2.3.1" "$(run draft 2.3.1 stable two)"
check "then it is published" "publish 2.3.1 latest" "$(run publish 2.3.1 stable two)"

git push -q origin at-one:refs/tags/prerelease
setup $new=pre-draft@two
run publish $new prerelease two >/dev/null
check "the stray legacy tag is removed" "" "$(git ls-remote --tags origin)"

check "an unknown channel is an error" " failed" "$(run publish $new nightly two)"

[ "$failures" -eq 0 ] || { echo "$failures failure(s)"; exit 1; }
echo "publish-release.sh: all passed"
