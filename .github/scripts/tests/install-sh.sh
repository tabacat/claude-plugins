#!/usr/bin/env bash
# Tests of dotnet/install.sh: the download address for no variable, AIFLOW_CHANNEL=prerelease and AIFLOW_RELEASE_BASE.
# Stubs of curl and uname on PATH record the URLs and serve a fake release archive, so nothing is downloaded.
set -euo pipefail

install_sh="$(cd "$(dirname "$0")/../../.." && pwd)/dotnet/install.sh"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

failures=0
check() { # name, expected, actual
  if [ "$2" = "$3" ]; then
    echo "ok   $1"
  else
    echo "FAIL $1: expected '$2', got '$3'"
    failures=$((failures + 1))
  fi
}

# The fake release: an `aiflow` script in the archive and its checksum.
mkdir -p "$work/release" "$work/pkg" "$work/bin"
printf '#!/bin/sh\necho "aiflow 9.9.9-test"\n' > "$work/pkg/aiflow"
chmod 755 "$work/pkg/aiflow"
tar -czf "$work/release/aiflow-linux-x64.tar.gz" -C "$work/pkg" aiflow
# Text mode: the release job writes `<hash>  <name>`; Git for Windows defaults to the binary mark `*`.
(cd "$work/release" && sha256sum --text aiflow-linux-x64.tar.gz > SHA256SUMS)

# curl -fsSL <url> -o <file>: logs the URL, copies the release file of the same name.
cat > "$work/bin/curl" <<'EOF'
#!/bin/sh
url=""
out=""
while [ $# -gt 0 ]; do
  case "$1" in
    -o) out="$2"; shift 2 ;;
    -*) shift ;;
    *) url="$1"; shift ;;
  esac
done
echo "$url" >> "$STUB_LOG"
cp "$STUB_RELEASE/${url##*/}" "$out"
EOF
cat > "$work/bin/uname" <<'EOF'
#!/bin/sh
case "$1" in
  -s) echo Linux ;;
  -m) echo x86_64 ;;
  *) echo Linux ;;
esac
EOF
chmod 755 "$work/bin/curl" "$work/bin/uname"

run() { # name, then env assignments; prints the first URL curl got
  name=$1
  shift
  home="$work/home-$name"
  log="$work/$name.log"
  mkdir -p "$home"
  : > "$log"
  if env -u AIFLOW_RELEASE_BASE -u AIFLOW_CHANNEL "$@" PATH="$work/bin:$PATH" HOME="$home" XDG_DATA_HOME="$home/data" \
    STUB_LOG="$log" STUB_RELEASE="$work/release" sh "$install_sh" >/dev/null; then
    head -n 1 "$log"
  else
    echo "install.sh failed"
  fi
}

releases=https://github.com/tabacat/claude-plugins/releases
check "no variable: latest stable" "$releases/latest/download/aiflow-linux-x64.tar.gz" "$(run stable)"
check "AIFLOW_CHANNEL=prerelease" "$releases/download/prerelease/aiflow-linux-x64.tar.gz" "$(run pre AIFLOW_CHANNEL=prerelease)"
check "AIFLOW_CHANNEL=stable" "$releases/latest/download/aiflow-linux-x64.tar.gz" "$(run explicit AIFLOW_CHANNEL=stable)"
check "AIFLOW_RELEASE_BASE wins" "file:///rel/aiflow-linux-x64.tar.gz" \
  "$(run base AIFLOW_RELEASE_BASE=file:///rel AIFLOW_CHANNEL=prerelease)"
check "the binary is installed" "aiflow 9.9.9-test" "$("$work/home-pre/data/aiflow/aiflow")"

[ "$failures" -eq 0 ] || { echo "$failures failure(s)"; exit 1; }
echo "install.sh: all passed"
