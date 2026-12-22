#!/usr/bin/env bash
# The differences between releases in the Velopack package of Windows (the job `publish` of dotnet.yml): an update
# downloads them instead of the whole package.
#   package-deltas.sh fetch <version> <prerelease|stable> <folder>
#     before `vpk pack`: the package of the previous release of the channel and its differences from older ones go into the
#     folder, and vpk makes the difference to the new package from it. Without a previous release: nothing.
#   package-deltas.sh trim <version> <folder>
#     after `vpk pack`: the previous package leaves the folder and the list of the updater (releases.win.json, RELEASES);
#     of the differences the last 10 stay, the updater takes no more at once.
# `fetch` needs GH_TOKEN and GH_REPO.
set -euo pipefail

case $1 in
  fetch)
    version=$2 channel=$3 folder=$4
    if [ "$channel" = stable ]; then filter='select(.isLatest)'; else filter='select(.isPrerelease)'; fi
    previous=$(gh release list --exclude-drafts --limit 100 --json tagName,isLatest,isPrerelease --jq "[.[] | $filter | .tagName][0] // \"\"")
    # vpk refuses a version that is not newer than the packages in the folder (a re-run, a build of an older commit)
    if [ -z "$previous" ] || [ "$previous" = "$version" ] || [ "$(printf '%s\n%s\n' "$previous" "$version" | sort -V | tail -n 1)" != "$version" ]; then
      echo "no previous release for $version: only the whole package"
      exit 0
    fi
    mkdir -p "$folder"
    gh release download "$previous" --dir "$folder" --pattern '*-full.nupkg' --pattern '*-delta.nupkg'
    echo "the difference is from $previous"
    ;;
  trim)
    version=$2 folder=$3
    cd "$folder"
    keep=$(jq --arg version "$version" '
      ([.Assets[] | select(.Type == "Full" and .Version == $version)]
       + ([.Assets[] | select(.Type == "Delta")] | sort_by(.Version | [scan("[0-9]+") | tonumber]) | .[-10:]))
      | {Assets: .}' releases.win.json)
    printf '%s\n' "$keep" > releases.win.json
    names=$(jq -r '.Assets[].FileName' releases.win.json | tr -d '\r')
    for file in *.nupkg; do
      grep -qxF "$file" <<< "$names" || rm "$file"
    done
    if [ -f RELEASES ]; then
      { grep -F "$names" RELEASES || true; } > RELEASES.new
      mv RELEASES.new RELEASES
    fi
    ;;
  *)
    echo "unknown command: $1" >&2
    exit 2
    ;;
esac
