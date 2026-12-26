# Архитектура

Карта репозитория для планировщика aiflow. Держите её короткой и актуальной:
после заметных мержей обновляйте задачей `simple` «обнови ARCHITECTURE.md».

## Модули
- `.claude-plugin/` — маркетплейс репозитория; единственный плагин — `plugins/aiflow`.
- `plugins/aiflow/.claude-plugin/plugin.json` — манифест плагина. Версии в нём нет: версия — SHA коммита, каждый смерженный коммит ставится как новая версия.
- `dotnet/` — приложение `aiflow`: решение .NET `Aiflow.slnx` (CLI, очередь, ревью, служба, панель, MCP-сервер,
  нода, hub), его установщики (Velopack `Setup.exe` для Windows, `dotnet/install.sh` для Linux) и выпуски
  `<версия>` (до 2.0 — `app-v<версия>`). Карта проектов — `dotnet/README.md` и `dotnet/ARCHITECTURE.md`.
- `dotnet/src/Aiflow.Core/AppFiles/` — встроенные тексты: `prompts/` (промпты планировщика), `templates/` (файлы
  `aiflow init` и промпты ревьюера); `dotnet/src/Aiflow.Web/Panel/web/` — значки и манифесты PWA панели. Сама страница
  панели — сборка `panel/` (ниже); терминалы её консоли — PTY в службе, `Aiflow.Service/Terminal/`.
  `AppFiles/home/aiflow-home.md` — скилл координатора aiflow (`Aiflow.Queue/HomeCoordinator`: чат Claude в домашней
  папке aiflow, кнопка «Координатор» панели); пишется в `<home>/.claude/skills/aiflow-home/SKILL.md`.
  Терминалы Windows работают на встроенном ConPTY: `conpty.dll` и `x64\`/`arm64\OpenConsole.exe` лежат файлами рядом
  с `aiflow.exe` (`KeepConPtyOutOfBundle` в `Aiflow.csproj`); без них Porta.Pty берёт системный conhost, и `dotnet run`
  тоже его использует (в службе одна строка журнала называет хост).
  Вкладку консоли можно вынести в окно: `/terminal/<id>` (только локальная панель) — та же страница в режиме одной
  консоли; окно и панель договариваются через `BroadcastChannel("aiflow-terminal")`, вынесенные id — в
  `localStorage["aiflow.consoles.out"]`; закрытие окна закрывает консоль (`DELETE /api/terminal/{id}`).
  Предпросмотр интерфейса задачи (`panel/src/sections/preview/`, только локальная панель) — страница процесса
  `aiflow serve` в iframe на месте доски. Адрес всегда `http://localhost:<порт процесса>`: это другой origin, чем у
  панели, а CSP локальной панели разрешает `frame-src http://localhost:*` (CSP хаба — нет). Ответил ли порт, панель
  спрашивает действием `serve_ready`, пока показывает «запускается»; поле `at` процесса меняется при его перезапуске,
  и страница загружается снова. Своё окно — `/preview?project=…&task=…&name=…&path=…`, договаривается с панелью через
  `BroadcastChannel("aiflow-preview")`; что открыто у каждой задачи — `localStorage["aiflow.preview"]`.
  Агентские CLI машины: каталог и ключ `tools` файла службы — `Aiflow.Core/CliTools/` (`CliCatalog`, `CliToolConfig`;
  ключи машины `tools` и `tools_setup` в проекты не копируются), проверки версий, входа и моделей с кэшем на 60 с —
  `Aiflow.Service/CliTools/CliDetector`, действия карточки «Инструменты» и мастера первого запуска —
  `Actions/PanelActions.Tools.cs`, разметка — `panel/src/sections/settings/` (только локальная панель).
  Порог лимита, после которого агенты ждут разрешения пользователя (`limits_approval` файла службы): паузы подписок —
  `Aiflow.Core/LimitHolds` (`<home>/limits/approval.json`, пишет только служба), их ставит `Aiflow.Service/Limits/LimitsMonitor`,
  снимает действие `allow_limit`. Подписку хода определяет `Subscriptions.Of` (CLI, модель, есть ли ключ opencode Go),
  а `LimitGate` отвечает, ждёт ли она. Каждое место, которое само начинает ход, спрашивает до первого своего действия:
  в очереди — `HeldLaunch`/`HeldWake`/`HeldReview` (`Dispatch/Dispatcher.LimitHold.cs`), раунд ревью — `RoundSetup`,
  сообщения после сброса лимита — `WaitingMessages`. Новый запуск или пробуждение в очереди обязаны спросить так же:
  проверки внутри `Launch` и `Wake` нет, отложенный шаг — не сбой, его повторит следующий проход.
  Расход Codex: служба раз в 5 минут запускает `aiflow-holder codex-limits` (`Aiflow.Service/Limits/CodexUsage`), пока
  Codex включён и найден; токен Codex aiflow не читает. Более свежие значения берутся из записей сессий
  (`adapter_state.rate_limits`), но только поверх удачного ответа. Неудачный запрос ничего не меняет; аккаунт без
  лимитов (ключ API) снимает паузу Codex (`LimitHolds.Drop`).
- `plugins/aiflow/cli/` — плагин aiflow для других агентских CLI (ручная работа в них): `codex/` (локальный
  маркетплейс и плагин Codex), `gemini/`, `qwen/` (расширения), `opencode/` (агент), общий `AIFLOW.md`; навыки —
  общие `plugins/aiflow/skills/`. Приложение встраивает их с префиксом `plugin/` (`AppFiles.PluginFiles`) и пишет
  пакет CLI в `<home>/plugins/<cli>/` со штампом `aiflow-version` (`Aiflow.Service/Harness/PluginStage`). Харнессы
  `codex`, `gemini`, `qwen`, `opencode` (`Harness/StagedHarness.cs`, `OpenCodeHarness.cs`) ставят пакет командой CLI
  или правкой конфига opencode; `aiflow plugin install|update`, `aiflow mcp install` проверяют операцию харнесса в
  `Harnesses.Resolve`. Хуки плагина — `aiflow hook <имя> --cli <cli> --plugin`: в сессии aiflow (`AIFLOW_SESSION`)
  и для CLI без адаптера ничего не делают. Строка плагина в «Инструментах» — `CliDetector.PluginHarness`, действия
  `install_plugin`/`update_plugin`.
- `desktop/` — окно aiflow для Windows: оболочка Electron над локальной панелью (TypeScript, `npm test`,
  `npm run package`). Окно без рамки, заголовок — шапка панели (`titleBarOverlay`), один экземпляр, страница
  ожидания, пока служба не отвечает, внешние ссылки — в браузер; новое окно открывают только вынесенная консоль
  (`/terminal/<id>`, `isTerminalWindow`) и предпросмотр (`/preview`, `isPreviewWindow`), оно переживает главное. Закрытие главного окна его прячет (панель
  остаётся загруженной); спрятанная оболочка пингует службу и выходит, когда та не отвечает. CI кладёт её в пакет Velopack как
  `current\desktop\aiflow-desktop.exe`; `ServiceState.OpenWindow` открывает её первой.
  Панель требует входа: перед каждой загрузкой оболочка берёт у службы одноразовую ссылку (`panel_link`), а ссылку
  из `--url` (панель одного проекта) использует один раз.
  Проверка или замер оболочки скриптом — только с `--background` и своим `--home`: окна прозрачные, без фокуса и без
  кнопки на панели задач, а страница работает и рисуется как в обычном окне.
  Список перехода кнопки панели задач (`src/jumplist.ts`): частые проекты и «Добавить проект». Проекты и их открытия сообщает
  панель (`setProjects`, `projectOpened`), счёт — в `<home>/desktop/projects.json`; пункт запускает оболочку с `--project=<ключ>` или
  `--add-project`, и панель один раз получает `#chat=1&project=…` или `#add-project=1`. Меню значка у часов рисует скрипт `Tray.cs`.
  Одна служба на домашнюю папку: мьютекс `Global\aiflow-service-<ключ>` и канал `aiflow-<ключ>` (ключ — начало
  SHA-256 пути домашней папки); клиенты и оболочка не открывают окно сами, а шлют службе `show` (`ping`, `stop`,
  `panel_link`).
- `panel/` — страница панели на Svelte 5 (TypeScript, Vite, Storybook). Сборка `Aiflow.Web` сама собирает её на Node 24.2+ и
  встраивает `panel/dist` в приложение (`Aiflow.Web/Panel.targets`; повторно — только после изменений в `panel/`; готовую
  сборку даёт `-p:PanelDist=<папка>`, так делают Dockerfile). Команды, папки, правила разделов и Storybook — в `panel/README.md`.
- `tools/readme-shots/` — скрипт, который снимает скриншоты панели для README с демо-панели.
- `dotnet/protocol/` — контракт протокола нода ↔ сервер v1: JSON Schema, примеры, вектор подписи (проверяют тесты hub в `dotnet/tests`).
- `plugins/aiflow/` — плагин, только тексты: без бинарника и скриптов, хуки и мониторы вызывают `aiflow` из PATH.
- `plugins/aiflow/agents/` — агенты: orchestrator, designer, planner, worker, session, explorer, researcher (`worker.md` встроен в приложение).
- `plugins/aiflow/skills/` — скиллы intake, discuss, resume, ui (`intake/SKILL.md` встроен в приложение).
- `plugins/aiflow/hooks/hooks.json`, `monitors/monitors.json`, `.mcp.json` — регистрация хуков, мониторов и MCP-сервера плагина.
- `docs/` — документация и скриншоты для README.

## Соглашения
- Тесты: из `dotnet/` — `dotnet test`. `tests/Aiflow.Testing` даёт подделки `claude` и `gh`, временный проект и
  часы; тест падает, если запустил бы настоящий `claude`, `gh` или `opencode`.
- Проверки: `dotnet format --verify-no-changes`, `dotnet build -warnaserror`. CI (`.github/workflows/dotnet.yml`)
  проверяет формат на Linux, гоняет сборку и тесты на Windows и Linux и сквозной тест `dotnet/e2e`; push в `master`
  ещё собирает и устанавливает пакеты приложения и публикует выпуск `<версия>` (тег и название — сама версия, как и тег образа hub).
- Интерфейс двуязычный (ru/en, `AIFLOW_LANG`): новые строки — через `L(ru, en)`. Исключение — справка CLI (`aiflow -h`, `aiflow <команда> -h`): только английский, без `L(ru, en)`.
- Проход очереди: местные события (конец хода сессии задачи, конец ревью, команды очереди) будят проект сразу через
  канал службы; периодический проход по `tick_seconds` остаётся только для опроса GitHub и времени.
- Публичный репозиторий: никаких личных путей, логинов и почт в файлах и коммитах.

## Внешние зависимости
- `claude` (Claude Code CLI версии `ClaudeHolderCli.MinVersion` или новее) — сессии задач, координаторы и чат в
  держателе `aiflow-holder`, через Claude Agent SDK. Карта сессий строится из файлов, поэтому проход очереди идёт и без
  `claude`: причину сообщает запуск сессии, которой он нужен.
- `gh` — PR, метки, CI. Без него проход очереди выполняет только команды очереди и падает с причиной.
- `opencode` — ревьюер по умолчанию (`reviewer_tool`, `reviewer_model`). Ревьюер opencode (раунды кода и проверка
  плана) — сессия держателя `aiflow-holder` с ролью `reviewer`/`plan_reviewer` и фиксированным запуском
  (`Queue/Review/Reviewer.Hosted.cs`, `OpencodeCli.ReviewerLaunch`): права только на чтение, вопрос или запрос прав
  получает ответ очереди, после вердикта держатель закрывается; следующий раунд продолжает ту же сессию по
  `hosted_sid` из `reviewer.json`. В панели ревьюер открывается чатом только для чтения (действия `session_*` для фиксированного запуска отклоняются); для внешнего терминала — `aiflow session-events <sid> --follow`. Ревьюер и проверка плана могут идти и на
  другом агентском CLI. `qwen` — такая же сессия держателя (`QwenCli.ReviewerLaunch` с
  `--approval-mode plan`). `claude` — тоже сессия держателя, через
  Claude Agent SDK (`ClaudeHolderCli.ReviewerLaunch`: режим `dontAsk` и список инструментов только для чтения; нужен
  Claude Code версии `MinVersion` или новее). `codex` и свой CLI — один
  неинтерактивный запуск только для чтения на раунд (`Queue/Review/OneShotCommand.cs`, `Reviewer.OneShot.cs`; Codex — через
  `aiflow-holder once` с `codex app-server`, песочница `read-only`). Antigravity CLI и Cursor CLI ревьюером быть не
  могут (флаг `Reviews` каталога): они только для ролей с сессией. Тесты настоящие CLI не запускают.
- Настройки ревьюера на Claude Code и opencode даёт aiflow и сам пользователь, но не проверяемая ветка (запуск на Qwen
  Code, Codex и своём CLI настройки проекта не отключает). Claude Code не загружает файлы настроек
  пользователя и проекта, серверы MCP и память (`launch.claude`: `settingSources: []`, `strictMcpConfig`); из
  `settings.json` пользователя держатель берёт при старте CLI только настройки входа, провайдера и модели
  (`withConnection` в `holder/src/claude.ts`), в запись сессии и логи они не попадают. opencode (и `opencode models`
  ревью) не загружает конфиг, плагины и файлы инструкций проекта (`OpencodeCli.ReviewerVariables`); провайдер модели
  ревьюера должен быть в конфиге пользователя. Команды обоих — точный список только для чтения
  (`OpencodeCli.ReviewerCommands`, `ClaudeHolderCli.ReviewerTools`). Свои инструкции проекта
  (`.opencode/aiflow-reviewer.md`, `.opencode/aiflow-plan-reviewer.md`) берутся из `origin/<base_branch>`, а правила
  проекта ревьюер читает оттуда же: так велит бриф (`ReviewTexts.ProjectRules`).
- `codex`, `qwen`, `agy` (Antigravity CLI), `opencode`, `cursor-agent` (Cursor CLI) и свои CLI с командой
  продолжения — роли с сессией (дизайнер, планировщик, исполнитель, сессия, обсуждение, вопрос, координатор, цель) при
  `*_tool: codex|qwen|antigravity|opencode|cursor|custom-…`. Сессию ведёт сам aiflow (`Aiflow.Tools/Sessions/`:
  `SessionClis`, `HostedSessions`, `HostedCli` и `CodexCli`/`QwenCli`/`AntigravityCli`/`OpencodeCli`/`CursorCli`/
  `CustomSessionCli`, чтение логов — `HostedEvents`, `HostedEventReaders`, `HostedTurn`; ход —
  `aiflow agent-host <sid>`), запись сессии помнит свой CLI. Все, кроме своих CLI, идут иначе: сессию
  держит отдельная программа `aiflow-holder` (`holder/`, TypeScript на Bun, по одной на сессию, `HolderCli`; адаптер
  выбирает `launch.harness`). Она поднимает свой `opencode serve` (HTTP), `codex app-server` (JSON-RPC на stdio), либо
  говорит по Agent Client Protocol с `qwen --acp`, `cursor-agent acp` и `agy acp` (`holder/src/acp.ts`, диалекты
  `acp-qwen.ts`, `acp-cursor.ts` и `acp-antigravity.ts`), пишет
  единый лог событий `aiflow-events/1` (схема — `dotnet/protocol/session-events/`) и статус
  записи, принимает команды по каналу `aiflow-holder-<sid>` (сообщение, ответ на вопрос, прерывание, порог сжатия) и
  переживает перезапуск сервиса. Сервис запускает держателя напрямую (`DetachedProcess`), сам читает его вывод и пишет его в
  `service.log` с id сессии: других писателей у лога нет. Конец процесса он видит сразу: сессия, чей держатель не
  поднялся или умер посреди хода, тут же получает `failed` с кодом и последними строками, а очередь проекта — проход.
  После перезапуска сервиса вывод держателя никто не читает, поэтому всё важное держатель пишет в запись и лог событий.
  Старт держателя сервис занимает заявкой `starting` в записи (`HolderStart`), а сообщения
  агенту лежат в `pending`, пока он их не примет: сообщение во время старта не запускает второго держателя, а после
  сбоя непринятые сообщения отдаёт следующий старт. Если ход упёрся в лимит использования, держатель возвращает сообщения
  пользователя в `pending` и пишет в запись `limit_wait` (когда лимит сбросится и сколько попыток было). Сервис
  (`WaitingMessages`) после сброса сам поднимает такую сессию, не больше трёх раз подряд; дальше сообщения отправляет
  пользователь кнопкой в чате. Держатель сам сжимает контекст сессии: после хода, чей `usage.context` дошёл до
  порога, он один раз просит CLI сжать историю. Порог — поле записи `window` (без него `window_default` роли:
  `planner_context`, `designer_context`, `worker_context`, у opencode всегда 200K, у остальных 500K); выбранный в панели
  (`session_window`, `window_source: "session"`) пробуждение не перезаписывает. Codex, кроме того, сам сжимает историю
  посреди хода на `model_auto_compact_token_limit` (порог записи на момент запуска держателя). Состав контекста —
  событие `context`, только то, что сообщил CLI; окно «Контекст» чата (`panel/src/sections/console/chat/`) считает долю от порога, а
  не от окна модели. Antigravity CLI, Cursor CLI и Qwen Code сжать контекст по команде не умеют: порог для них не задаётся
  (`compact: false`). Так же, если версия CLI ответила, что не знает маршрута сжатия: держатель помнит её в
  `compact_missing` и пробует снова только после обновления CLI. Модель и effort чата пользователь меняет в панели между
  ходами (`session_model`, списки — `session_models`): сервис закрывает простаивающего держателя командой `close` с
  `if_idle`, пишет `model`, `effort` и `model_source: "session"` в запись, и следующий ход продолжает тот же разговор на
  новой модели, теряя только кеш контекста. Такой выбор пробуждение не перезаписывает, настройки проекта он не меняет.
  В том же окне чат можно перевести в другой CLI (`session_model` с `tool`; куда можно — `session_tools`: включён, установлен,
  выполнен вход). Разговор чужого CLI не читает никто, поэтому `ChatMove` (`dotnet/src/Aiflow.Queue/ChatMove.cs`) под
  `tick.lock` создаёт новую сессию, останавливает старую и ставит новую на её место в роли задачи или в метке координатора:
  очередь будит уже её. Прежний разговор уходит текстом с первым сообщением (поле записи `handover`, `Sessions/Handover.cs`),
  до этого сообщения новая сессия не запускается. Чат ревьюера и CLI пользователя (`custom-…`) не переводятся.
  Сообщение, ответ на которое пользователь остановил, можно изменить (`session_edit`, поле записи `edit`): Claude Code,
  Codex и opencode 1 забывают прежний вариант (новый держатель открывает разговор до него), остальные получают новый
  текст как поправку. Файлы на диске остаются, их список агент получает припиской. Простаивающую сессию держатель закрывает (`session_idle_minutes`). Панель читает лог через
  `GET /api/session/<sid>/history`, новые — из WebSocket `/api/live`, команды шлёт действиями `session_*`: вкладка консоли такой
  сессии — чат (`panel/src/sections/console/chat/`) вместо xterm; `open_session` отвечает `kind: "chat"`, строки
  шагов держателя несут `chat: true`. Консоль CLI —
  `aiflow session-events <sid> --follow`. Поправка к работающей сессии уходит в неё сообщением; Qwen Code
  и Cursor CLI сообщение посреди хода не берут (`HolderCli.SteersMidTurn`): поправку отдаёт хук входящих (у Cursor
  хуков нет — она приходит со следующим ходом). Хуки —
  `aiflow hook <имя> --cli <tool>` (`Hooks/AgentCliHooks.cs`); у opencode, Cursor CLI и своих CLI хуков нет. Свой CLI без команды продолжения ролям с
  сессией недоступен. Gemini CLI убран из каталога: сохранённое `gemini` — неизвестный CLI.
