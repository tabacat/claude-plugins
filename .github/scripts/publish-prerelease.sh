#!/usr/bin/env bash
# Publishes the one pre-release of master and removes the previous ones (the job `release` of dotnet.yml):
#   publish-prerelease.sh <version> <folder with the files> <notes file>
# The tag and the title are the version (a version-shaped tag lists with the versions on the releases page; never `v*`:
# that publishes the hub image). It is never marked latest.
# - An existing pre-release has a newer commit of master (this build is older): nothing is published.
# - Else the new pre-release is created first, and only then every other pre-release (any tag, also the legacy
#   `prerelease`) is deleted with its tag: a failed publish leaves the previous one in place.
# The pre-releases are found by isPrerelease, never by the list order. Needs GITHUB_SHA, GH_TOKEN and GH_REPO.
set -euo pipefail

version=$1
files=$2
notes=$3

git fetch --force --tags origin 2>/dev/null || true
old_tags=$(gh release list --limit 1000 --json tagName,isPrerelease --jq '.[] | select(.isPrerelease) | .tagName')
for t in $old_tags; do
  old=$(git rev-list -n 1 "refs/tags/$t" 2>/dev/null || true)
  if [ -n "$old" ] && [ "$old" != "$GITHUB_SHA" ] && git merge-base --is-ancestor "$GITHUB_SHA" "$old"; then
    echo "the pre-release $t already has the newer commit $old: $version is not published" \
      | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
    exit 0
  fi
done

if gh release view "$version" >/dev/null 2>&1; then
  # A re-run of the workflow (the version has the commit in it): replace the files and the notes.
  gh release upload "$version" "$files"/* --clobber
  gh release edit "$version" --draft=false --prerelease --latest=false --target "$GITHUB_SHA" --title "$version" \
    --notes-file "$notes"
else
  # gh uploads the files into a draft and publishes it after the last one.
  gh release create "$version" "$files"/* --prerelease --latest=false --target "$GITHUB_SHA" --title "$version" \
    --notes-file "$notes"
fi

for t in $old_tags; do
  if [ "$t" != "$version" ]; then
    gh release delete "$t" --cleanup-tag --yes
  fi
done
# A stray tag of the legacy fixed name, without a release.
if git ls-remote --exit-code --tags origin refs/tags/prerelease >/dev/null 2>&1; then
  git push origin :refs/tags/prerelease
fi
