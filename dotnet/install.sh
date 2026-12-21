#!/bin/sh
# Installs or updates the aiflow app for the current user on Linux (x64, arm64):
#   curl -fsSL https://github.com/tabacat/claude-plugins/releases/latest/download/install.sh | sh
# The pre-release (the newest build of master; its tag is its version). Take the script from master: the one of a stable
# release may be older than the pre-release layout:
#   curl -fsSL https://raw.githubusercontent.com/tabacat/claude-plugins/master/dotnet/install.sh | AIFLOW_CHANNEL=prerelease sh
# It downloads aiflow-linux-<arch>.tar.gz and SHA256SUMS of the same release, checks the archive, puts the binary (and
# the session holder in holder/) into ~/.local/share/aiflow (XDG_DATA_HOME) and links it as aiflow in ~/.local/bin. No root rights, nothing else is touched:
# the settings in ~/.aiflow stay. AIFLOW_RELEASE_BASE replaces the download address (a release folder; for tests) and
# wins over AIFLOW_CHANNEL. AIFLOW_API_RELEASES replaces the release list of the GitHub API (for tests).
set -eu

repo_releases="https://github.com/tabacat/claude-plugins/releases"
api_releases="${AIFLOW_API_RELEASES:-https://api.github.com/repos/tabacat/claude-plugins/releases?per_page=100}"

fail() {
    echo "aiflow: $*" >&2
    exit 1
}

# The tag of the pre-release: the release job keeps one, so the order of the list does not matter. The list is
# pretty-printed JSON; the fields of a release are at the indent of 4 spaces, its object is at 2.
prerelease_tag() {
    list="$(mktemp)"
    curl -fsSL "$api_releases" -o "$list" || { rm -f "$list"; fail "cannot read the release list $api_releases"; }
    found="$(awk '
        /^  \{/ { tag = ""; draft = ""; pre = "" }
        /^    "tag_name":/ { tag = $0; sub(/^[^:]*: *"/, "", tag); sub(/".*$/, "", tag) }
        /^    "draft":/ { draft = ($0 ~ /true/) ? "true" : "false" }
        /^    "prerelease":/ { pre = ($0 ~ /true/) ? "true" : "false" }
        /^  \}/ { if (pre == "true" && draft != "true" && tag != "") { print tag; exit } }
    ' "$list")"
    rm -f "$list"
    [ -n "$found" ] || fail "no pre-release found in $api_releases"
    echo "$found"
}

if [ -n "${AIFLOW_RELEASE_BASE:-}" ]; then
    base="$AIFLOW_RELEASE_BASE"
elif [ "${AIFLOW_CHANNEL:-}" = prerelease ]; then
    command -v curl >/dev/null 2>&1 || fail "curl is needed"
    prerelease="$(prerelease_tag)"
    base="$repo_releases/download/$prerelease"
else
    base="$repo_releases/latest/download"
fi

case "$(uname -s)" in
    Linux) ;;
    *) fail "install.sh is for Linux; on Windows download aiflow-<version>-win-x64-Setup.exe from the latest release page (releases/latest)" ;;
esac

case "$(uname -m)" in
    x86_64 | amd64) rid=linux-x64 ;;
    aarch64 | arm64) rid=linux-arm64 ;;
    *) fail "no build for $(uname -m): only x86_64 and aarch64" ;;
esac

command -v curl >/dev/null 2>&1 || fail "curl is needed"
command -v sha256sum >/dev/null 2>&1 || fail "sha256sum is needed"

archive="aiflow-$rid.tar.gz"
root="${XDG_DATA_HOME:-$HOME/.local/share}/aiflow"
bindir="$HOME/.local/bin"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT INT TERM

curl -fsSL "$base/$archive" -o "$tmp/$archive" || fail "cannot download $base/$archive"
curl -fsSL "$base/SHA256SUMS" -o "$tmp/SHA256SUMS" || fail "cannot download $base/SHA256SUMS"

line="$(grep "  $archive\$" "$tmp/SHA256SUMS" || true)"
[ -n "$line" ] || fail "SHA256SUMS has no line for $archive"
(cd "$tmp" && printf '%s\n' "$line" | sha256sum -c - >/dev/null) || fail "wrong checksum of $archive"

mkdir -p "$tmp/x" "$root" "$bindir"
tar -xzf "$tmp/$archive" -C "$tmp/x"
[ -f "$tmp/x/aiflow" ] || fail "$archive has no aiflow binary"
chmod 755 "$tmp/x/aiflow"
# A rename, not a copy over the file: a running service keeps its old binary until it restarts.
cp "$tmp/x/aiflow" "$root/aiflow.new"
mv -f "$root/aiflow.new" "$root/aiflow"
ln -sf "$root/aiflow" "$bindir/aiflow"
# The session holder beside the binary (holder/aiflow-holder). A session runs its own copy from ~/.aiflow/holder/, so a
# running session keeps working while this file is replaced.
if [ -f "$tmp/x/holder/aiflow-holder" ]; then
    mkdir -p "$root/holder"
    cp "$tmp/x/holder/aiflow-holder" "$root/holder/aiflow-holder.new"
    chmod 755 "$root/holder/aiflow-holder.new"
    mv -f "$root/holder/aiflow-holder.new" "$root/holder/aiflow-holder"
fi

echo "Installed $("$root/aiflow" --version) into $root, command: $bindir/aiflow"
case ":$PATH:" in
    *":$bindir:"*) ;;
    *) echo "Add $bindir to PATH (for example in ~/.profile) and open a new terminal." ;;
esac
echo "A running service keeps the old version until it restarts: aiflow down, then aiflow up."
