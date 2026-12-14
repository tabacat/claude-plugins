# Ported to .NET

What of the Python engine (`plugins/aiflow/scripts/`) is ported to `dotnet/`, by the module map of section 4 of
`docs/aiflow-dotnet-plan.md`. A change to a ported Python module is repeated in C# in the same PR, with a test.

## Modules

| Python module | .NET project | Status |
| --- | --- | --- |
| `aiflow_core.py` | `Aiflow.Core` | partly: interface language (`lang`, `forget_lang`, `L`, `LDict`, `aiflow_home`) → `Lang`, `LDict`, `AiflowPaths`; `BUILD` → `BuildInfo`. The rest is not ported, also the engine setting (`ENGINES`, `engine`, `dotnet_expected`) |
| `aiflow_task.py` | `Aiflow.Core` | not ported |
| `aiflow_store.py` | `Aiflow.Core` | not ported |
| `aiflow_events.py` | `Aiflow.Core` | not ported |
| `aiflow_tools.py` | `Aiflow.Tools` | not ported |
| `aiflow_usage.py` | `Aiflow.Tools` | not ported |
| `aiflow_prompts.py` | `Aiflow.Queue` | not ported |
| `aiflow_dispatcher.py` | `Aiflow.Queue` | not ported |
| `review.py` | `Aiflow.Queue` | not ported |
| `aiflow_view.py` | `Aiflow.View` | not ported |
| `aiflow_ui.py` (HTTP part) | `Aiflow.Web` | not ported |
| `aiflow_actions.py` | registry: `Aiflow.Web`; handlers: `Aiflow.Service` | not ported |
| `aiflow_service.py` | `Aiflow.Service` | not ported |
| `aiflow_serve.py` | `Aiflow.Service` | not ported |
| `aiflow_pwa.py` | `Aiflow.Service` | not ported |
| `aiflow_tray.py` | `Aiflow.Service` | not ported |
| `aiflow_mcp.py` | `Aiflow.Service` | not ported |
| `aiflow_agentation.py` | `Aiflow.Service` | not ported |
| `aiflow_node.py` | `Aiflow.Service` | not ported |
| `aiflow.py` | `Aiflow` | partly: `--version`; `up --hub` starts the hub. Every other command answers "not ported" with exit code 1. `doctor` (with the engine line `engine_check`) is not ported |
| `search_guard.py` | `Aiflow` | not ported; the wrapper `bin/aiflow-guard` calls it as `aiflow hook search-guard` |
| `write_fence.py` | `Aiflow` | not ported |
| `prompt_hook.py` | `Aiflow` | not ported; the wrapper `bin/aiflow-prompt` calls it as `aiflow hook prompt` |
| `inbox_hook.py` | `Aiflow` | not ported; the wrapper `bin/aiflow-inbox` calls it as `aiflow hook inbox` |

## Wrappers

`plugins/aiflow/lib/engine.sh` and `lib/engine.cmd` choose the engine for the commands in `plugins/aiflow/bin/`
(see `dotnet/README.md`). Temporary routing to remove when the command is ported:

- `aiflow doctor` under the `dotnet` engine: the wrapper finds or downloads the binary, then runs the Python
  `aiflow.py doctor` with `AIFLOW_DOTNET_BIN=<binary>` (the engine line shows it). When the .NET CLI ports `doctor`,
  remove this routing from both wrappers and port the engine line (`engine_check`, `engine`, `dotnet_expected`).

## Tests

| Python tests | xUnit | Not ported, and why |
| --- | --- | --- |
| `test_lang.py` | `Aiflow.Core.Tests/LanguageTests`: `test_english_by_default_and_the_setting_switches` → `EnglishByDefaultAndTheSettingSwitches`, `test_env_overrides` → `EnvOverrides`; added: `UnknownOrBrokenSettingIsEnglish`, `ChangedFileIsReadAgainWithoutForget`, `ForgetDropsTheCachedLanguage`, `LDictGivesTheTextOfTheLanguage` | `test_installation_from_before_the_choice_stays_russian`, `test_new_installation_is_english`: they check `settle_lang` of the service start (`aiflow_service.py`), ported with `dotnet-service`. The setting in the ported tests is written to `config.json` directly, not through `set_lang` (service code) |
| — | `Aiflow.Core.Tests/BuildTests` (manifest version, folder in the plugin cache, `dev`, plugin root lookup) | Python has no test of `BUILD` |
| — | `Aiflow.Tests/CliTests` (`--version`, `up` with and without `--hub`, other commands, no arguments) | — |
| every other `plugins/aiflow/tests/test_*.py` | — | not ported: their modules are not ported yet |

## Known divergences

- `aiflow up --hub` without `--foreground` runs the hub in the foreground the same as with it. Python `up` starts the
  local service in the background; the hub always runs in the foreground (Docker).
- `aiflow` without a command prints the usage and `the following arguments are required: cmd` like argparse, but the
  usage line is shorter: it does not list the Python commands, which are not ported.
- `BUILD` when `version` in `plugin.json` is not a string: Python takes `str(value)` of any truthy value, .NET takes the
  JSON text of a number (`1.0` stays `1.0`, `1e2` stays `1e2`, Python gives `100.0`; `0` gives `0`, for Python it is no
  version), `True` for `true` and nothing for an array or an object. Real manifests have a string version.
- Errors in Python: none found.
