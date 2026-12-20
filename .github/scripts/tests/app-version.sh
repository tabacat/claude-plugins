#!/usr/bin/env bash
# Tests of .github/scripts/app-version.sh in a temporary git repository: the first run of a new prefix, the versions
# after a stable tag, a re-run on the tagged commit and the numeric order of PATCH.
set -euo pipefail

script="$(cd "$(dirname "$0")/.." && pwd)/app-version.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"

failures=0
check() { # name, expected, actual
  if [ "$2" = "$3" ]; then
    echo "ok   $1"
  else
    echo "FAIL $1: expected '$2', got '$3'"
    failures=$((failures + 1))
  fi
}

git init -q -b master .
git config user.email test@example.invalid
git config user.name test
git config commit.gpgsign false
git config tag.gpgsign false
mkdir -p dotnet

props() { printf '<Project><PropertyGroup><AppVersionPrefix>%s</AppVersionPrefix></PropertyGroup></Project>\n' "$1" > dotnet/Directory.Build.props; }
commit() { git commit -q --allow-empty -m "$1"; }
sha7() { git rev-parse HEAD | cut -c1-7; }
v() { bash "$script" "$@"; }

props 2.2
git add dotnet/Directory.Build.props
commit "prefix 2.2"
commit one
git tag 2.2.1
commit two

# An old prefix with tags: the new prefix counts from the commit that set it.
props 2.3
git add dotnet/Directory.Build.props
commit "prefix 2.3"
check "first prefix commit, prerelease" "2.3.0-1.g$(sha7)" "$(v)"
check "first prefix commit, stable" "2.3.0" "$(v stable)"
commit a
commit b
check "two commits after the prefix" "2.3.0-3.g$(sha7)" "$(v prerelease)"

# A stable tag of the prefix: the next version is PATCH+1, n counts from the tag (the tagged commit is 1).
git tag 2.3.0
check "stable re-run on the tagged commit" "2.3.0" "$(v stable)"
check "prerelease on the tagged commit" "2.3.1-1.g$(sha7)" "$(v)"
commit c
check "after the stable tag, stable" "2.3.1" "$(v stable)"
check "after the stable tag, prerelease" "2.3.1-2.g$(sha7)" "$(v)"

# PATCH sorts numerically (2.3.10 above 2.3.9); pre-release tags and other tags do not count.
git tag 2.3.9
commit d
git tag 2.3.10
git tag 2.3.11-1.gabcdef0
git tag prerelease
git tag app-v9.9.9
commit e
check "numeric PATCH order" "2.3.11" "$(v stable)"
check "numeric PATCH order, prerelease" "2.3.11-2.g$(sha7)" "$(v)"

# The count is a separate dot-separated number, so SemVer compares it numerically (the app's version comparison has
# its own tests).
for i in $(seq 8); do commit "x$i"; done
check "two-digit count" "2.3.11-10.g$(sha7)" "$(v)"

if v bogus >/dev/null 2>&1; then
  echo "FAIL an unknown mode must fail"
  failures=$((failures + 1))
else
  echo "ok   unknown mode fails"
fi

[ "$failures" -eq 0 ] || { echo "$failures failure(s)"; exit 1; }
echo "app-version.sh: all passed"
