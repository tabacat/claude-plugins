#!/bin/sh
# Installs or updates the aiflow app for the current user on Linux (x64, arm64):
#   curl -fsSL https://github.com/tabacat/claude-plugins/releases/latest/download/install.sh | sh
# The pre-release (the newest build of master, the release with the fixed tag `prerelease`):
#   curl -fsSL https://github.com/tabacat/claude-plugins/releases/download/prerelease/install.sh | AIFLOW_CHANNEL=prerelease sh
# It downloads aiflow-linux-<arch>.tar.gz and SHA256SUMS of the same release, checks the archive, puts the binary into
# ~/.local/share/aiflow (XDG_DATA_HOME) and links it as aiflow in ~/.local/bin. No root rights, nothing else is touched:
# the settings in ~/.aiflow stay. AIFLOW_RELEASE_BASE replaces the download address (a release folder; for tests) and
# wins over AIFLOW_CHANNEL.
set -eu

repo_releases="https://github.com/tabacat/claude-plugins/releases"
if [ -n "${AIFLOW_RELEASE_BASE:-}" ]; then
    base="$AIFLOW_RELEASE_BASE"
elif [ "${AIFLOW_CHANNEL:-}" = prerelease ]; then
    base="$repo_releases/download/prerelease"
else
    base="$repo_releases/latest/download"
fi

fail() {
    echo "aiflow: $*" >&2
    exit 1
}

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

echo "Installed $("$root/aiflow" --version) into $root, command: $bindir/aiflow"
case ":$PATH:" in
    *":$bindir:"*) ;;
    *) echo "Add $bindir to PATH (for example in ~/.profile) and open a new terminal." ;;
esac
echo "A running service keeps the old version until it restarts: aiflow down, then aiflow up."
