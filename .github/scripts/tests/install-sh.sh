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
    grep 'tar\.gz$' "$log" | head -n 1
  else
    echo "install.sh failed"
  fi
}

# The fake release list: a draft pre-release and stable entries first, the pre-release after them; nested objects deeper.
cat > "$work/release/api.json" <<'EOF'
[
  {
    "url": "https://api.github.com/repos/x/y/releases/1",
    "author": {
      "login": "bot",
      "draft": true
    },
    "tag_name": "2.4.0-9.gdraft00",
    "name": "2.4.0-9.gdraft00",
    "draft": true,
    "prerelease": true
  },
  {
    "tag_name": "2.3.0",
    "name": "2.3.0",
    "draft": false,
    "prerelease": false
  },
  {
    "tag_name": "2.4.0-3.gabc1234",
    "name": "2.4.0-3.gabc1234",
    "draft": false,
    "prerelease": true,
    "assets": []
  }
]
EOF
cat > "$work/release/api-none.json" <<'EOF'
[
  {
    "tag_name": "2.3.0",
    "draft": false,
    "prerelease": false
  }
]
EOF

releases=https://github.com/tabacat/claude-plugins/releases
api=https://api.test/api.json
check "no variable: latest stable" "$releases/latest/download/aiflow-linux-x64.tar.gz" "$(run stable)"
check "AIFLOW_CHANNEL=prerelease: the tag of the pre-release" "$releases/download/2.4.0-3.gabc1234/aiflow-linux-x64.tar.gz" \
  "$(run pre AIFLOW_CHANNEL=prerelease AIFLOW_API_RELEASES=$api)"
check "prerelease: no pre-release in the list" "install.sh failed" \
  "$(run none AIFLOW_CHANNEL=prerelease AIFLOW_API_RELEASES=https://api.test/api-none.json)"
check "prerelease: the API cannot be read" "install.sh failed" \
  "$(run down AIFLOW_CHANNEL=prerelease AIFLOW_API_RELEASES=https://api.test/missing.json)"
check "AIFLOW_CHANNEL=stable" "$releases/latest/download/aiflow-linux-x64.tar.gz" "$(run explicit AIFLOW_CHANNEL=stable)"
check "AIFLOW_RELEASE_BASE wins" "file:///rel/aiflow-linux-x64.tar.gz" \
  "$(run base AIFLOW_RELEASE_BASE=file:///rel AIFLOW_CHANNEL=prerelease)"
check "the binary is installed" "aiflow 9.9.9-test" "$("$work/home-pre/data/aiflow/aiflow")"

[ "$failures" -eq 0 ] || { echo "$failures failure(s)"; exit 1; }
echo "install.sh: all passed"
