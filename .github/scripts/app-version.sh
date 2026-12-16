#!/usr/bin/env bash
# The app version MAJOR.MINOR.PATCH of the commit HEAD, on stdout.
#
# MAJOR.MINOR is AppVersionPrefix of dotnet/Directory.Build.props. PATCH is the number of commits since the last commit
# that changed the AppVersionPrefix line: that commit is MAJOR.MINOR.0, each later commit adds one. A new prefix
# starts again at .0.
#
# Needs the full history (fetch-depth: 0).
set -euo pipefail

props=dotnet/Directory.Build.props
prefix=$(sed -n 's:.*<AppVersionPrefix>\(.*\)</AppVersionPrefix>.*:\1:p' "$props")
[ -n "$prefix" ] || { echo "no AppVersionPrefix in $props" >&2; exit 1; }

base=$(git log -1 --format=%H -G'<AppVersionPrefix>' HEAD -- "$props")
[ -n "$base" ] || { echo "no commit changes AppVersionPrefix in $props: is the clone shallow?" >&2; exit 1; }

echo "$prefix.$(git rev-list --count "$base..HEAD")"
