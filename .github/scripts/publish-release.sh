#!/usr/bin/env bash
# The GitHub release of a build of master, in two steps (the jobs `upload-release` and `release` of dotnet.yml):
#   publish-release.sh draft <version> <prerelease|stable> <folder with the files> <notes file>
#     uploads the files into a draft, which users do not see, while the checks still run. A draft that is there already is
#     made again. A public release (a re-run of the workflow) gets the files and the notes in place.
#   publish-release.sh publish <version> <prerelease|stable>
#     after every check: makes the draft public. Without a draft of this commit it fails.
# The tag and the title are the version (a version-shaped tag lists with the versions on the releases page; never `v*`:
# that publishes the hub image).
# - stable: marked latest; no other release changes.
# - prerelease: never marked latest. It is the one pre-release of master: it is published first, and only then every other
#   public pre-release (any tag, also the legacy `prerelease`) is deleted with its tag, so a failed publish leaves the
#   previous one in place. When a public pre-release has a newer commit of master (this build is older), both commands do
#   nothing. The drafts that failed or cancelled runs left are deleted when their commit is an ancestor of this one: the
#   draft of a newer run and a stable draft stay.
# The releases are found by isPrerelease and isDraft, never by the list order. Needs the full history of master, GITHUB_SHA,
# GH_TOKEN and GH_REPO.
set -euo pipefail

usage() {
  sed -n '3,7p' "$0" | sed 's/^# *//' >&2
  exit 2
}

command=${1:-}
version=${2:-}
channel=${3:-}
[ -n "$version" ] || usage
case "$channel" in prerelease | stable) ;; *) usage ;; esac

# The tags of the pre-releases: the public ones (false) or the drafts (true).
prereleases() {
  gh release list --limit 1000 --json tagName,isPrerelease,isDraft \
    --jq ".[] | select(.isPrerelease and .isDraft == $1) | .tagName"
}

# A public pre-release has a newer commit of master. A draft never counts: its checks are not green.
superseded() {
  [ "$channel" = prerelease ] || return 1
  local tags t commit
  tags=$(prereleases false) || exit 1
  git fetch --force --tags origin 2>/dev/null || true
  for t in $tags; do
    commit=$(git rev-list -n 1 "refs/tags/$t" 2>/dev/null || true)
    if [ -n "$commit" ] && [ "$commit" != "$GITHUB_SHA" ] && git merge-base --is-ancestor "$GITHUB_SHA" "$commit"; then
      echo "the pre-release $t already has the newer commit $commit: $version is not published" \
        | tee -a "${GITHUB_STEP_SUMMARY:-/dev/null}"
      return 0
    fi
  done
  return 1
}

upload() { # folder, notes file
  local draft kind=()
  if draft=$(gh release view "$version" --json isDraft --jq .isDraft 2>/dev/null); then
    if [ "$draft" = false ]; then
      gh release upload "$version" "$1"/* --clobber && gh release edit "$version" --notes-file "$2"
      return
    fi
    # Not `upload --clobber`: the draft can be of another commit (a stable version) and have files that this build has not.
    gh release delete "$version" --yes || return
  fi
  if [ "$channel" = prerelease ]; then kind=(--prerelease); fi
  gh release create "$version" "$1"/* --draft ${kind[@]+"${kind[@]}"} --target "$GITHUB_SHA" --title "$version" \
    --notes-file "$2"
}

case "$command" in
  draft)
    [ $# -eq 5 ] || usage
    if superseded; then exit 0; fi
    if ! upload "$4" "$5"; then
      # A newer run that was published during the upload has deleted this draft: that is not an error.
      if superseded; then exit 0; fi
      echo "the files of $version are not uploaded" >&2
      exit 1
    fi
    ;;
  publish)
    [ $# -eq 3 ] || usage
    if superseded; then exit 0; fi
    if ! state=$(gh release view "$version" --json isDraft,targetCommitish --jq '"\(.isDraft) \(.targetCommitish)"'); then
      echo "there is no draft of $version: the job upload-release makes it. Nothing is published" >&2
      exit 1
    fi
    read -r draft target <<< "$state"
    if [ "$draft" = true ]; then
      if [ "$target" != "$GITHUB_SHA" ]; then
        echo "the draft of $version has the commit $target, not $GITHUB_SHA: nothing is published" >&2
        exit 1
      fi
      if [ "$channel" = stable ]; then
        gh release edit "$version" --draft=false --prerelease=false --latest
      else
        gh release edit "$version" --draft=false --prerelease --latest=false
      fi
    fi
    [ "$channel" = prerelease ] || exit 0

    old=$(prereleases false)
    for t in $old; do
      if [ "$t" != "$version" ]; then
        gh release delete "$t" --cleanup-tag --yes
      fi
    done
    # A draft has no git tag: its commit is the target of the release.
    drafts=$(prereleases true)
    for t in $drafts; do
      [ "$t" != "$version" ] || continue
      target=$(gh release view "$t" --json targetCommitish --jq .targetCommitish)
      if [[ "$target" =~ ^[0-9a-f]{40}$ ]] && git merge-base --is-ancestor "$target" "$GITHUB_SHA" 2>/dev/null; then
        gh release delete "$t" --yes
      fi
    done
    # A stray tag of the legacy fixed name, without a release.
    if git ls-remote --exit-code --tags origin refs/tags/prerelease >/dev/null 2>&1; then
      git push origin :refs/tags/prerelease
    fi
    ;;
  *) usage ;;
esac
