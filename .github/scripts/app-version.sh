#!/usr/bin/env bash
# The app version of the commit HEAD, on stdout. One argument: `prerelease` (the default) or `stable`.
#
# MAJOR.MINOR is AppVersionPrefix of dotnet/Directory.Build.props. The next stable version is the newest stable tag
# MAJOR.MINOR.PATCH of that prefix (merged into HEAD) with PATCH+1, or MAJOR.MINOR.0 when the prefix has no stable tag
# yet.
#   stable      the next stable version, e.g. 2.3.0. When HEAD itself carries a stable tag of the prefix (a re-run of
#               a stable release), that tag.
#   prerelease  <next stable>-<n>.g<sha7>, e.g. 2.3.0-12.gabc1234: n counts from 1: the commit of the newest stable
#               tag of the prefix, or the commit that changed the AppVersionPrefix line when there is none, is 1, each
#               later commit adds one. SemVer
#               sorts it above the last stable and below the next stable, and by n among pre-releases of one version.
#               The `g` keeps a hash of digits only from being a numeric identifier.
#
# Needs the full history and the tags (fetch-depth: 0).
set -euo pipefail

mode="${1:-prerelease}"
case "$mode" in
  stable | prerelease) ;;
  *) echo "usage: app-version.sh [stable|prerelease]" >&2; exit 2 ;;
esac

props=dotnet/Directory.Build.props
prefix=$(sed -n 's:.*<AppVersionPrefix>\(.*\)</AppVersionPrefix>.*:\1:p' "$props")
[ -n "$prefix" ] || { echo "no AppVersionPrefix in $props" >&2; exit 1; }

# The stable tags of the prefix in HEAD's history, highest PATCH last.
escaped=${prefix//./\\.}
last=$(git tag --list "$prefix.*" --merged HEAD | grep -E "^$escaped\.[0-9]+\$" | sort -t. -k3,3n | tail -n 1 || true)

if [ -n "$last" ]; then
  if [ "$mode" = stable ] && [ "$(git rev-list -n 1 "$last")" = "$(git rev-parse HEAD)" ]; then
    echo "$last"
    exit 0
  fi
  next="$prefix.$((${last##*.} + 1))"
  from="$last"
else
  next="$prefix.0"
  from=$(git log -1 --format=%H -G'<AppVersionPrefix>' HEAD -- "$props")
  [ -n "$from" ] || { echo "no commit changes AppVersionPrefix in $props: is the clone shallow?" >&2; exit 1; }
fi

if [ "$mode" = stable ]; then
  echo "$next"
else
  n=$(($(git rev-list --count "$from..HEAD") + 1))
  sha=$(git rev-parse HEAD | cut -c1-7)
  echo "$next-$n.g$sha"
fi
