# aiflow: shared code of the sh wrappers in bin/. Sourced with `.` after the wrapper's fast exit; DIR is the bin/
# folder of the wrapper. It picks the engine (python or dotnet), the newest installed plugin root, and for dotnet
# finds, downloads, verifies and unpacks the .NET binary; on any failure it falls back to Python.
# POSIX sh only (dash on Ubuntu): no arrays, no [[ ]], no `local`. Variables start with _af_.
#
#   aiflow_main <cli|hook> <marker> <script> [.NET arguments…]
#
# cli:  Python runs scripts/<script> with the same arguments as .NET; no Python: message, exit 127.
# hook: Python runs scripts/<script> without arguments; no Python: stdin is read, exit 0 (a hook never fails).
# <marker> is the file under scripts/ that a newer install must have to be taken.
#
# The engine: AIFLOW_ENGINE, else "engine" in $AIFLOW_HOME/config.json, else python. The default lives here and in
# lib/engine.cmd. `aiflow doctor` is not ported to .NET yet: under dotnet the wrapper gets the binary and runs the
# Python doctor with AIFLOW_DOTNET_BIN (remove that when the .NET CLI ports doctor, see dotnet/PORTED.md).

# A string value of a key of $AIFLOW_HOME/config.json, without Python or jq.
_af_config_value() {
  [ -f "$_af_home/config.json" ] || return 0
  sed -n "s/.*\"$1\"[[:space:]]*:[[:space:]]*\"\\([^\"]*\\)\".*/\\1/p" "$_af_home/config.json" 2>/dev/null | head -n 1
}

# A message on stderr in the interface language (AIFLOW_LANG, else "lang" in config.json, else English).
_af_say() {
  _af_lang=${AIFLOW_LANG:-}
  [ -n "$_af_lang" ] || _af_lang=$(_af_config_value lang)
  case "$_af_lang" in
    ru|RU) echo "aiflow: $1" >&2 ;;
    *) echo "aiflow: $2" >&2 ;;
  esac
}

_af_rid() {
  case "$(uname -s 2>/dev/null)" in
    Linux)
      case "$(uname -m 2>/dev/null)" in
        x86_64|amd64) echo linux-x64 ;;
        aarch64|arm64) echo linux-arm64 ;;
      esac ;;
    Darwin) [ "$(uname -m 2>/dev/null)" = arm64 ] && echo osx-arm64 ;;
    MINGW*|MSYS*|CYGWIN*) echo win-x64 ;;
  esac
}

# A path for a Windows program (the .NET binary, PowerShell, Python): C:\… under Git Bash, unchanged elsewhere.
_af_native() {
  if [ "$_af_rid" = win-x64 ] && command -v cygpath >/dev/null 2>&1; then
    cygpath -w "$1"
  else
    printf '%s\n' "$1"
  fi
}

# 7 to 40 lowercase hex characters: the folder name Claude Code gives an install, and the release build-<sha>.
_af_is_sha() {
  case "$1" in ''|*[!0-9a-f]*) return 1 ;; esac
  [ ${#1} -ge 7 ] && [ ${#1} -le 40 ]
}

# _af_fetch <url> <file>: follows redirects; an HTTP error is a failure.
_af_fetch() {
  if command -v curl >/dev/null 2>&1; then
    curl -fsSL --max-time 60 -o "$2" "$1" >/dev/null 2>&1
  elif command -v powershell.exe >/dev/null 2>&1; then
    powershell.exe -NoProfile -NonInteractive -Command "\$ProgressPreference = 'SilentlyContinue'; try { Invoke-WebRequest -UseBasicParsing -TimeoutSec 60 -Uri '$1' -OutFile '$(_af_native "$2")' -ErrorAction Stop } catch { exit 1 }" >/dev/null 2>&1
  else
    return 1
  fi
}

# SHA-256 of a file in lowercase hex; empty when no tool can count it (then the check fails).
_af_sha256() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1"
  elif command -v shasum >/dev/null 2>&1; then
    shasum -a 256 "$1"
  elif command -v openssl >/dev/null 2>&1; then
    openssl dgst -sha256 -r "$1"
  fi 2>/dev/null | awk '{ sub(/^\\/, "", $1); print tolower($1); exit }'
}

# _af_unpack <archive> <folder>
_af_unpack() {
  case "$1" in
    *.zip)
      _af_systar=
      [ -n "${SYSTEMROOT:-}" ] && command -v cygpath >/dev/null 2>&1 && _af_systar="$(cygpath -u "$SYSTEMROOT")/System32/tar.exe"
      if command -v unzip >/dev/null 2>&1; then
        unzip -qo "$1" -d "$2"
      elif [ -n "$_af_systar" ] && [ -f "$_af_systar" ]; then
        "$_af_systar" -xf "$(_af_native "$1")" -C "$(_af_native "$2")"
      elif command -v powershell.exe >/dev/null 2>&1; then
        powershell.exe -NoProfile -NonInteractive -Command "try { Expand-Archive -LiteralPath '$(_af_native "$1")' -DestinationPath '$(_af_native "$2")' -Force -ErrorAction Stop } catch { exit 1 }"
      else
        return 1
      fi ;;
    *) tar -xzf "$1" -C "$2" ;;
  esac >/dev/null 2>&1
}

# Downloads build-<sha> into $AIFLOW_HOME/bin/.tmp-<pid>/, checks it against SHA256SUMS, unpacks it and renames the
# folder to $AIFLOW_HOME/bin/<sha>/. Never leaves a half-made <sha>/ folder.
_af_install() {
  if [ "$_af_rid" = win-x64 ]; then _af_asset="aiflow-$_af_rid.zip"; else _af_asset="aiflow-$_af_rid.tar.gz"; fi
  _af_base="${AIFLOW_RELEASE_URL:-https://github.com/tabacat/claude-plugins/releases/download}/build-$_af_sha"
  _af_tmp="$_af_home/bin/.tmp-$$"
  rm -rf "$_af_tmp"
  mkdir -p "$_af_tmp/pkg" 2>/dev/null || return 1
  for _af_get in SHA256SUMS "$_af_asset"; do
    if ! _af_fetch "$_af_base/$_af_get" "$_af_tmp/$_af_get"; then
      _af_say "не скачался $_af_base/$_af_get, работает Python" "download failed $_af_base/$_af_get, using Python"
      rm -rf "$_af_tmp"
      return 1
    fi
  done
  _af_want=$(awk -v a="$_af_asset" '$2 == a || $2 == "*" a { print tolower($1); exit }' "$_af_tmp/SHA256SUMS" 2>/dev/null)
  _af_got=$(_af_sha256 "$_af_tmp/$_af_asset")
  if [ -z "$_af_want" ] || [ "$_af_want" != "$_af_got" ]; then
    _af_say "контрольная сумма $_af_asset не совпала, работает Python" "checksum mismatch for $_af_asset, using Python"
    rm -rf "$_af_tmp"
    return 1
  fi
  if ! _af_unpack "$_af_tmp/$_af_asset" "$_af_tmp/pkg" || [ ! -f "$_af_tmp/pkg/aiflow$_af_exe" ]; then
    _af_say "нет .NET-сборки для $_af_sha, работает Python" "no .NET binary for $_af_sha, using Python"
    rm -rf "$_af_tmp"
    return 1
  fi
  chmod +x "$_af_tmp/pkg/aiflow$_af_exe"
  # Another process may have installed the same version meanwhile: its copy stays.
  [ -d "$_af_home/bin/$_af_sha" ] || mv "$_af_tmp/pkg" "$_af_home/bin/$_af_sha" 2>/dev/null
  rm -rf "$_af_home/bin/$_af_sha/pkg" "$_af_tmp"
  [ -f "$_af_bin" ]
}

# Sets _af_bin to the .NET binary to run; on failure prints the reason and returns 1.
_af_dotnet() {
  _af_rid=$(_af_rid)
  _af_exe=
  [ "$_af_rid" = win-x64 ] && _af_exe=.exe
  # The repository working copy: the local build, no download.
  if [ -z "$_af_cache" ] && [ -d "$_af_root/../../dotnet/src/Aiflow" ]; then
    _af_bin="$(CDPATH= cd -- "$_af_root/../../dotnet" && pwd)/artifacts/aiflow/aiflow$_af_exe"
    [ -f "$_af_bin" ] && return 0
    _af_say "нет .NET-сборки $_af_bin: соберите её в dotnet/ командой dotnet publish src/Aiflow -c Release -r ${_af_rid:-<rid>} -o artifacts/aiflow, работает Python" \
      "no .NET build $_af_bin: build it in dotnet/ with dotnet publish src/Aiflow -c Release -r ${_af_rid:-<rid>} -o artifacts/aiflow, using Python"
    return 1
  fi
  _af_sha=${_af_root##*/}
  _af_bin="$_af_home/bin/$_af_sha/aiflow$_af_exe"
  [ -f "$_af_bin" ] && return 0
  _af_mark="$_af_home/bin/$_af_sha.failed"
  # No release for this platform or this folder name; or a download failed less than 10 minutes ago.
  if [ -z "$_af_rid" ] || ! _af_is_sha "$_af_sha" || { [ -f "$_af_mark" ] && [ -n "$(find "$_af_mark" -mmin -10 2>/dev/null)" ]; }; then
    _af_say "нет .NET-сборки для $_af_sha, работает Python" "no .NET binary for $_af_sha, using Python"
    return 1
  fi
  if _af_install; then
    rm -f "$_af_mark"
    return 0
  fi
  mkdir -p "$_af_home/bin" 2>/dev/null && touch "$_af_mark" 2>/dev/null
  return 1
}

aiflow_main() {
  _af_mode=$1
  _af_marker=$2
  _af_script=$3
  shift 3
  export PYTHONUTF8=1
  _af_home=${AIFLOW_HOME:-$HOME/.aiflow}
  _af_root=$(CDPATH= cd -- "$DIR/.." && pwd)
  _af_cache=
  _af_rid=
  # A Claude session keeps on PATH the plugin version it started with. So that an update reaches sessions already
  # running, take the newest install next to this one (…/plugins/cache/<marketplace>/aiflow/<version>/). Newer is the
  # one installed later (mtime of plugin.json, as install_rank in scripts/aiflow_core.py): SHA folder names do not
  # compare. In the repository other plugins lie next to this one: there it takes its own root.
  case "$DIR" in */plugins/cache/*/aiflow/*/bin)
    _af_cache=1
    _af_newest=$(ls -td "$DIR"/../../*/.claude-plugin/plugin.json 2>/dev/null | head -n 1)
    _af_newest=${_af_newest%/.claude-plugin/plugin.json}
    [ -n "$_af_newest" ] && [ -f "$_af_newest/scripts/$_af_marker" ] && _af_root=$(CDPATH= cd -- "$_af_newest" && pwd) ;;
  esac
  _af_engine=${AIFLOW_ENGINE:-}
  [ -n "$_af_engine" ] || _af_engine=$(_af_config_value engine)
  case "$_af_engine" in
    ''|python) _af_engine=python ;;
    dotnet) ;;
    *)
      _af_say "неизвестный движок \"$_af_engine\", работает python" "unknown engine \"$_af_engine\", using python"
      _af_engine=python ;;
  esac
  if [ "$_af_engine" = dotnet ]; then
    if [ "$_af_mode" = cli ] && [ "${1:-}" = doctor ]; then
      # doctor is not ported to .NET: the Python doctor shows the binary it is given.
      unset AIFLOW_DOTNET_BIN
      if _af_dotnet; then
        AIFLOW_DOTNET_BIN=$(_af_native "$_af_bin")
        export AIFLOW_DOTNET_BIN
      fi
    elif _af_dotnet; then
      AIFLOW_PLUGIN_ROOT=$(_af_native "$_af_root")
      export AIFLOW_PLUGIN_ROOT
      exec "$_af_bin" "$@"
    fi
  fi
  [ -n "$_af_rid" ] || _af_rid=$(_af_rid)
  _af_main=$(_af_native "$_af_root/scripts/$_af_script")
  for _af_py in python3 python py; do
    if command -v "$_af_py" >/dev/null 2>&1 && "$_af_py" -c 'import sys; sys.exit(0 if sys.version_info >= (3, 9) else 1)' >/dev/null 2>&1; then
      [ "$_af_mode" = cli ] && exec "$_af_py" "$_af_main" "$@"
      exec "$_af_py" "$_af_main"
    fi
  done
  if [ "$_af_mode" = cli ]; then
    echo "aiflow: нужен Python 3.9+ в PATH" >&2
    exit 127
  fi
  cat >/dev/null
  exit 0
}
