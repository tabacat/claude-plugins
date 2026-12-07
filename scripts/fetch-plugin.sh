#!/usr/bin/env bash
# Vendors the aiflow node protocol (and later ui.html) from a tag of the plugin repository.
#
#   scripts/fetch-plugin.sh <tag-or-ref>
#
# Writes vendor/aiflow-plugin/protocol/** and vendor/aiflow-plugin/VERSION (ref and commit).
# Commit the result: builds and tests never download anything.
set -euo pipefail

REPO="${AIFLOW_PLUGIN_REPO:-https://github.com/tabacat/claude-plugins}"
PLUGIN_DIR="plugins/aiflow"

if [ $# -ne 1 ] || [ -z "$1" ]; then
    echo "usage: $0 <tag-or-ref>" >&2
    exit 2
fi
REF="$1"

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DEST="$ROOT/vendor/aiflow-plugin"

# Resolve the commit: a tag (peeled if annotated), a branch, or a commit id as is.
COMMIT="$(git ls-remote "$REPO" "refs/tags/$REF^{}" "refs/tags/$REF" "refs/heads/$REF" | head -n 1 | cut -f 1)"
if [ -z "$COMMIT" ]; then
    if printf '%s' "$REF" | grep -Eq '^[0-9a-f]{40}([0-9a-f]{24})?$'; then
        COMMIT="$REF"
    else
        echo "ref '$REF' not found in $REPO" >&2
        exit 1
    fi
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

# codeload serves a tarball of any commit of a public GitHub repository.
TARBALL_URL="${REPO/https:\/\/github.com/https://codeload.github.com}/tar.gz/$COMMIT"
curl -fsSL "$TARBALL_URL" -o "$TMP/plugin.tgz"
mkdir "$TMP/src"
tar -xzf "$TMP/plugin.tgz" -C "$TMP/src" --strip-components=1

if [ ! -d "$TMP/src/$PLUGIN_DIR/protocol" ]; then
    echo "$PLUGIN_DIR/protocol is missing at $REF ($COMMIT)" >&2
    exit 1
fi

rm -rf "$DEST/protocol"
mkdir -p "$DEST"
cp -R "$TMP/src/$PLUGIN_DIR/protocol" "$DEST/protocol"

# The server panel (a later task) also takes ui.html from the same tag.
if [ -n "${AIFLOW_FETCH_UI:-}" ] && [ -f "$TMP/src/$PLUGIN_DIR/ui.html" ]; then
    cp "$TMP/src/$PLUGIN_DIR/ui.html" "$DEST/ui.html"
fi

printf 'ref: %s\ncommit: %s\nrepository: %s\n' "$REF" "$COMMIT" "$REPO" > "$DEST/VERSION"
echo "vendored $PLUGIN_DIR/protocol from $REF ($COMMIT) into vendor/aiflow-plugin"
