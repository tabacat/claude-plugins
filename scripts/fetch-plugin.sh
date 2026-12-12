#!/usr/bin/env bash
# Vendors the aiflow node protocol and the panel (ui.html, PWA files, fonts) from a tag or commit of the plugin repository.
#
#   scripts/fetch-plugin.sh <tag-or-ref>   vendor into vendor/aiflow-plugin
#   scripts/fetch-plugin.sh --check        verify that vendor/aiflow-plugin is exactly the recorded ref;
#                                          the ref must be a vX.Y.Z tag or a full commit id
#
# Writes vendor/aiflow-plugin/{protocol/**,ui.html,web/*,web/fonts/*,VERSION}.
# Commit the result: builds and tests never download anything. Do not edit the vendored files by hand.
set -euo pipefail

REPO="${AIFLOW_PLUGIN_REPO:-https://github.com/tabacat/claude-plugins}"
PLUGIN_DIR="plugins/aiflow"
WEB_FILES="icon-192.png icon-512.png manifest.ru.webmanifest manifest.en.webmanifest"

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
DEST="$ROOT/vendor/aiflow-plugin"

MODE="fetch"
if [ $# -eq 1 ] && [ "$1" = "--check" ]; then
    MODE="check"
    if [ ! -f "$DEST/VERSION" ]; then
        echo "vendor/aiflow-plugin/VERSION is missing" >&2
        exit 1
    fi
    REF="$(sed -n 's/^ref: //p' "$DEST/VERSION" | tr -d '\r')"
    RECORDED="$(sed -n 's/^commit: //p' "$DEST/VERSION" | tr -d '\r')"
    if printf '%s' "$REF" | grep -Eq '^v[0-9]+\.[0-9]+\.[0-9]+$'; then
        REF_KIND="tag"
    elif printf '%s' "$REF" | grep -Eq '^[0-9a-f]{40}([0-9a-f]{24})?$'; then
        REF_KIND="commit"
    else
        echo "VERSION ref '$REF' is neither a vX.Y.Z tag nor a full commit id" >&2
        exit 1
    fi
elif [ $# -ne 1 ] || [ -z "$1" ]; then
    echo "usage: $0 <tag-or-ref> | --check" >&2
    exit 2
else
    REF="$1"
fi

# Resolve the commit: a tag (peeled if annotated), a branch, or a commit id as is.
if [ "$MODE" = "check" ] && [ "$REF_KIND" = "commit" ]; then
    # No lookup: the download below proves that the commit exists, the diff proves the content.
    COMMIT="$REF"
    if [ "$COMMIT" != "$RECORDED" ]; then
        echo "VERSION ref is $REF, but it records commit $RECORDED" >&2
        exit 1
    fi
elif [ "$MODE" = "check" ]; then
    COMMIT="$(git ls-remote "$REPO" "refs/tags/$REF^{}" "refs/tags/$REF" | head -n 1 | cut -f 1)"
    if [ -z "$COMMIT" ]; then
        echo "tag '$REF' not found in $REPO" >&2
        exit 1
    fi
    if [ "$COMMIT" != "$RECORDED" ]; then
        echo "tag $REF resolves to $COMMIT, VERSION records $RECORDED" >&2
        exit 1
    fi
else
    COMMIT="$(git ls-remote "$REPO" "refs/tags/$REF^{}" "refs/tags/$REF" "refs/heads/$REF" | head -n 1 | cut -f 1)"
    if [ -z "$COMMIT" ]; then
        if printf '%s' "$REF" | grep -Eq '^[0-9a-f]{40}([0-9a-f]{24})?$'; then
            COMMIT="$REF"
        else
            echo "ref '$REF' not found in $REPO" >&2
            exit 1
        fi
    fi
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT

# codeload serves a tarball of any commit of a public GitHub repository.
TARBALL_URL="${REPO/https:\/\/github.com/https://codeload.github.com}/tar.gz/$COMMIT"
curl -fsSL "$TARBALL_URL" -o "$TMP/plugin.tgz"
mkdir "$TMP/src"
tar -xzf "$TMP/plugin.tgz" -C "$TMP/src" --strip-components=1

SRC="$TMP/src/$PLUGIN_DIR"
if [ ! -d "$SRC/protocol" ]; then
    echo "$PLUGIN_DIR/protocol is missing at $REF ($COMMIT)" >&2
    exit 1
fi
if [ ! -f "$SRC/scripts/ui.html" ]; then
    echo "$PLUGIN_DIR/scripts/ui.html is missing at $REF ($COMMIT)" >&2
    exit 1
fi
if ! grep -q '__AIFLOW_MODE__' "$SRC/scripts/ui.html"; then
    echo "ui.html at $REF ($COMMIT) has no __AIFLOW_MODE__ placeholder: the tag does not include the server panel" >&2
    exit 1
fi
for f in $WEB_FILES; do
    if [ ! -f "$SRC/web/$f" ]; then
        echo "$PLUGIN_DIR/web/$f is missing at $REF ($COMMIT)" >&2
        exit 1
    fi
done
if [ -z "$(ls -A "$SRC/web/fonts" 2>/dev/null)" ]; then
    echo "$PLUGIN_DIR/web/fonts is missing or empty at $REF ($COMMIT)" >&2
    exit 1
fi

# Build the vendored layout in a staging folder.
STAGE="$TMP/stage"
mkdir -p "$STAGE/web"
cp -R "$SRC/protocol" "$STAGE/protocol"
cp "$SRC/scripts/ui.html" "$STAGE/ui.html"
for f in $WEB_FILES; do
    cp "$SRC/web/$f" "$STAGE/web/$f"
done
cp -R "$SRC/web/fonts" "$STAGE/web/fonts"
printf 'ref: %s\ncommit: %s\nrepository: %s\n' "$REF" "$COMMIT" "$REPO" > "$STAGE/VERSION"

if [ "$MODE" = "check" ]; then
    # VERSION is compared too, except the repository line is kept as recorded.
    if ! diff -r "$STAGE" "$DEST" > "$TMP/diff.txt"; then
        echo "vendor/aiflow-plugin differs from $REF ($COMMIT):" >&2
        head -n 40 "$TMP/diff.txt" >&2
        exit 1
    fi
    echo "vendor/aiflow-plugin matches $REF ($COMMIT)"
    exit 0
fi

rm -rf "$DEST/protocol" "$DEST/web" "$DEST/ui.html"
mkdir -p "$DEST"
cp -R "$STAGE/." "$DEST/"
echo "vendored $PLUGIN_DIR from $REF ($COMMIT) into vendor/aiflow-plugin"
