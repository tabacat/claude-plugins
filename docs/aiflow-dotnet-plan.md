# aiflow на .NET: одно приложение — служба, нода и hub

План переноса aiflow на C#. Итог — одно приложение `aiflow` на .NET 10 с одним веб-сервером. Локальная
служба и hub — это один и тот же сервер с одним кодом, запущенный с разными флагами:
`aiflow up` — локальная служба со своими проектами, `aiflow up --hub` — сервер, который показывает
проекты нод. Нода — тоже флаг той же службы (`aiflow node join`). Код лежит в одном репозитории и
выходит одним релизом, `ui.html` один.

Что есть сейчас:

- **Плагин** — `plugins/aiflow/`: Python, только стандартная библиотека. Около 18 тыс. строк в
  `scripts/` и 13,7 тыс. строк тестов в `tests/`. Это и служба, и панель, и нода (`aiflow_node.py`),
  и CLI для агентов.
- **Сервер** — отдельный репозиторий `aiflow-server`. Он уже готов: ASP.NET Core minimal API, EF Core
  + SQLite, OIDC, ноды, команды, панель, сквозной тест, образ в реестре. Его `ui.html`, протокол и
  PWA-файлы — копия из закреплённого коммита плагина (`vendor/aiflow-plugin/`). Поэтому на сервере
  старая панель, пока копию не обновят руками.

Вместе это двойная работа: состояние для панели, действия, правила «можно удалённо» и протокол
живут на двух языках в двух репозиториях, а каждая правка панели требует вендоринга.

## Координатору

- Документ лежит в ветке `master` репозитория `claude-plugins`: `docs/aiflow-dotnet-plan.md`.
  Сессии задач его видят.
- Все задачи — в проекте `claude-plugins`. Одна задача из раздела «Задачи» — одна задача очереди,
  id задачи — id из заголовка раздела (`hub-move`, `dotnet-core`…). Зависимости — через `after`.
- Текст задачи: «Задача `<id>` из `docs/aiflow-dotnet-plan.md`. Общие правила — разделы 1–6 того же
  документа, обязательны», и следом раздел задачи целиком, как есть.
- Ставить можно все сразу с зависимостями: очередь возьмёт их по готовности. `python-removal`
  ставится только после подтверждения человека (см. задачу).
- Шаги «человеку» в задачах делает пользователь. Сессия их не делает и не ждёт: она пишет в
  отчёте и описании PR, что осталось сделать человеку, и доводит задачу до конца без них.
- Вопросы по ходу работы решают планировщик и исполнитель сами: по этому документу, по коду
  Python и по разделу «Открытые вопросы». Решение и причина — в плане или в PR. Человека спрашивать
  только о том, без чего задачу сделать нельзя совсем.

## 1. Цель

- Одна кодовая база на C#. Локальная служба, нода и hub — режимы одного приложения. Веб-сервер
  (панель, `/api/*`, `/node/v1/*`), действия, состояние проекта для панели, протокол и тексты
  существуют в одном экземпляре. Режим лишь выбирает, откуда берутся проекты, куда идут действия
  и как входит пользователь (раздел 6). Панель — один файл `plugins/aiflow/scripts/ui.html`, его
  вшивает сборка. Копий и вендоринга нет.
- Пользователь читает и правит код сам. C# он знает лучше Python.
- Локальное состояние со временем переедет в SQLite (EF Core), как у hub (задача `local-db`).
- Перенос идёт по частям: Python-версия работает, пока .NET-версия не догонит её по тестам.
  Переключение — одна настройка на машине, откат — та же настройка.

## 2. Что не меняется и что не входит

Не меняется (внешние контракты; .NET-версия повторяет их точно):

- команды CLI, их аргументы, вывод и коды выхода: их читают агенты, оркестратор и мониторы;
- формат `.aiflow/` проекта и `~/.aiflow/` (до задачи `local-db`);
- `agents/`, `prompts/`, `skills/`, `hooks/hooks.json`, `monitors/monitors.json`: они вызывают
  `bin/*`, а не Python;
- `ui.html` и его API (`/api/state`, `/api/action`, …), режимы `local` и `server`;
- протокол нод v1 (`plugins/aiflow/protocol/`): старые Python-ноды работают с hub до конца переноса;
- тексты интерфейса на обоих языках — слово в слово.

Не входит: новые функции в ходе переноса, смена протокола, несколько пользователей с ролями,
несколько экземпляров hub.

## 3. Решения

Не пересматривать без человека.

| Тема | Решение |
| --- | --- |
| Платформа | .NET 10, C#. SDK закреплён в `global.json`, версии пакетов — в `Directory.Packages.props` |
| Репозиторий | `claude-plugins`, папка `dotnet/` (решение `dotnet/Aiflow.slnx`). Сервер переезжает сюда с историей (`hub-move`). Репозиторий `aiflow-server` после переезда архивируется |
| Приложение | Один исполняемый файл `aiflow`, один веб-сервер. Команды — как у Python-CLI. `aiflow up` — локальная служба, `aiflow up --foreground --hub` — сервер (так его запускает Docker-образ). Отдельного кода «сервера» и «локальной панели» нет (раздел 6) |
| Сборка | self-contained single-file + ReadyToRun для win-x64, linux-x64, linux-arm64. macOS не собирается: не нужна. Native AOT не цель: с ним не работают EF Core и OIDC hub. Hub — Docker-образ того же приложения |
| Данные | EF Core + SQLite (как в hub). Локальная очередь до `local-db` остаётся в файлах `.aiflow/` |
| HTTP | Kestrel minimal API, один набор маршрутов. Локальная служба слушает `127.0.0.1`, hub — адрес из `ASPNETCORE_URLS` за nginx (как сейчас) |
| JSON | System.Text.Json; имена полей и форма — как у Python (`snake_case`, те же ключи) |
| Тексты | Пары `(ru, en)` в месте использования, как `L("…", "…")` в Python. Язык — тот же выбор, что у Python (`AIFLOW_LANG`, настройка, система) |
| Тесты | xUnit. Тесты Python переносятся по сценариям (раздел 5). Подделки `claude`, `gh`, `opencode` — через интерфейсы в конструкторе, как в Python |
| Ключ ноды | `ECDsa` из .NET, без `openssl`. Файл `~/.aiflow/node/key.pem` тот же (PKCS#8 PEM): нода, вошедшая из Python, работает без нового `join` |
| Переключение | Обёртки `bin/*` выбирают движок по `engine` в `~/.aiflow/config.json`: `python` (по умолчанию до `switch`) или `dotnet`. Переменная `AIFLOW_ENGINE` важнее настройки |
| Поставка бинарника | CI на каждый пуш в `master` публикует релиз `build-<sha>` с архивами платформ и `SHA256SUMS`. Обёртка при первом запуске версии плагина скачивает архив своей платформы, проверяет сумму и кладёт его в `~/.aiflow/bin/<sha>/`. В рабочей копии репозитория обёртка берёт сборку из `dotnet/` |
| Python в ходе переноса | Работает и правится как обычно. Правка Python-модуля, который уже перенесён (он есть в `dotnet/PORTED.md`), повторяется в C# в том же PR, вместе с тестом |
| Hub | Всё, что решено для сервера, остаётся: OIDC через Authelia, nginx пользователя не трогаем, ключ ноды + токен на час, подлинность сервера — системный TLS, удалённая постановка задач без подтверждения |

## 4. Устройство решения

```
dotnet/
  Aiflow.slnx, global.json, Directory.Build.props, Directory.Packages.props, PORTED.md
  src/
    Aiflow.Core/       ядро: пути, состояния, настройки, модели, время, JSON, язык, Store, события
    Aiflow.Tools/      внешние программы: Claude, GH, opencode; расход токенов и цена
    Aiflow.Queue/      тексты для сессий, Dispatcher, раунд ревью
    Aiflow.View/       состояние для панели и `aiflow status`, статистика
    Aiflow.Web/        веб-сервер (вырастает из Aiflow.Server): панель, /api/*, /node/v1/*, вход,
                       источники проектов и цели действий (раздел 6), реестр действий, аудит, база hub
    Aiflow.Service/    служба: проходы очереди по проектам, локальный источник проектов, локальные
                       действия, dev-серверы, клиент ноды, PWA, трей, MCP
    Aiflow/            исполняемый файл: разбор CLI, хуки, сборка режима из флагов
  tests/
    Aiflow.*.Tests/    по проекту тестов на проект
```

Слои — как у Python: нижний проект не знает о верхних. `Aiflow.Web` зависит от `Aiflow.Core` и
`Aiflow.View`, но не от `Aiflow.Queue` и `Aiflow.Service`: служба подключает к нему свой источник
проектов и свою цель действий через интерфейсы (раздел 6). Поэтому образ hub может не содержать
очереди, а локальная служба — не включать вход через OIDC.

Соответствие модулей:

| Python (`plugins/aiflow/scripts/`) | .NET |
| --- | --- |
| `aiflow_core.py`, `aiflow_task.py`, `aiflow_store.py`, `aiflow_events.py` | `Aiflow.Core` |
| `aiflow_tools.py`, `aiflow_usage.py` | `Aiflow.Tools` |
| `aiflow_prompts.py`, `aiflow_dispatcher.py`, `review.py` | `Aiflow.Queue` |
| `aiflow_view.py` | `Aiflow.View` |
| `aiflow_ui.py` (HTTP-часть), реестр из `aiflow_actions.py` | `Aiflow.Web` (рядом с кодом сервера) |
| `aiflow_service.py`, `aiflow_actions.py` (обработчики), `aiflow_serve.py`, `aiflow_pwa.py`, `aiflow_tray.py`, `aiflow_mcp.py`, `aiflow_agentation.py`, `aiflow_node.py` | `Aiflow.Service` |
| `aiflow.py`, `search_guard.py`, `write_fence.py`, `prompt_hook.py`, `inbox_hook.py` | `Aiflow` |

Проекты можно объединить или разделить иначе, если так проще. Слои и правило «нижний не знает
верхнего» сохраняются. Отступление записывается в `dotnet/README.md`.

## 5. Правила переноса (для каждой задачи `dotnet-*`)

- **Поведение — как у Python.** Источник правды — код Python и его тесты в `master` на момент
  задачи. Найденную ошибку Python не исправлять молча: повторить поведение, записать ошибку в
  отчёт и `dotnet/PORTED.md` («известное расхождение: нет»).
- **Тесты.** Каждый тест Python, который проверяет переносимый модуль, переносится в xUnit с тем
  же сценарием и теми же проверками. Имя класса и метода — по смыслу, как в Python. В
  `dotnet/PORTED.md` — строка на каждый файл Python: модуль → проект .NET, файл тестов → классы
  xUnit, тесты, которые не переносятся, с причиной (проверяют только Python, например импорт).
- **Тексты** переносятся слово в слово на обоих языках. Тесты проверяют русские тексты, как в
  Python. Тесты `test_lang*.py` проверяют английские.
- **Файлы.** .NET читает всё, что пишет Python, и пишет так, что Python читает: те же имена файлов,
  ключи, форматы времени (ISO 8601 UTC с `Z`), кодировка UTF-8 без BOM. Файловая блокировка
  (`FileLock`) совместима: тот же файл и тот же протокол захвата, чтобы два движка на одной машине
  не портили друг другу очередь.
- **Внешние программы** вызываются с теми же аргументами, что в Python (`claude`, `gh`, `git`,
  `opencode`). Тесты не запускают настоящие `claude`, `gh`, `opencode`: как в `tests/helpers.py`,
  тест, который до них дошёл, падает.
- **Время** — через `TimeProvider`, в тестах ручные часы.
- **Сборка без предупреждений**: `dotnet build -warnaserror`, `dotnet format --verify-no-changes`,
  `dotnet test` из `dotnet/`. CI запускает это на Windows и Linux.
- **Ошибки Python, исправленные во время переноса,** записываются в `dotnet/BUGS.md`: что ломалось, как
  исправлено в Python, где исправление в C# и каким тестом закреплено в обоих движках. Задача, которая переносит
  модуль, сверяется с `BUGS.md`: исправление из журнала переносится вместе с модулем, запись обновляется. Ошибки
  из журнала в .NET-движке быть не должно.
- **Документация.** В `dotnet/README.md` — таблица модулей .NET, как раздел «Code» в README плагина.
  Новый модуль — новая строка.
- **Python не трогать**, кроме правок, которых требует задача (обёртки `bin/*`, тест совпадения
  вывода). Python-тесты в CI остаются зелёными.

## 6. Один сервер, режимы флагами

Сервер hub уже работает. Его поведение, API, настройки, аудит и тесты описаны в README и
`docs/ARCHITECTURE.md` репозитория сервера; после `hub-move` они лежат в `dotnet/`. Его код становится
веб-сервером `Aiflow.Web` для всех режимов: локальная панель не пишется отдельно, а подключается к
нему.

Веб-сервер один. Режим выбирают три вещи, и каждая — интерфейс с двумя реализациями:

| Что | Локальная служба (`aiflow up`) | Hub (`aiflow up --hub`) |
| --- | --- | --- |
| Источник проектов (`IProjectSource`) | `LocalProjects`: проекты службы, состояние из `Aiflow.View` (как `/api/state` Python) | `NodeProjects`: последние снимки нод; ключ `<node_id>/<project>`, у проекта поле `node` |
| Цель действий (`IActionTarget`) | `LocalActions`: обработчик сразу, `origin = panel` | `NodeCommands`: команда ноде, ожидание до 15 с, иначе `202` и `/api/commands/<id>` |
| Вход (`AuthMode`) | `local`: только `127.0.0.1`, токен страницы, как сейчас у Python | `oidc`: OIDC (Authelia), cookie, antiforgery, политика групп |

- **Маршруты одни.** `/`, `/api/state`, `/api/action`, `/api/settings`, PWA-файлы, шрифты — один код
  для обоих режимов. `/api/state` собирает проекты со всех подключённых источников. `/node/v1/*`,
  `/api/nodes*`, `/api/audit`, `/api/commands/*` включаются только с `--hub`.
- **Реестр действий один** (`Aiflow.Web`): имя, `remote_ok`, «только локально». Обработчики локальных
  действий даёт служба. Hub проверяет действие по тому же реестру, прежде чем ставить команду; нода
  проверяет по нему же, прежде чем исполнить. Отдельного списка у hub нет.
- **Только локально** (открыть сессию, терминал, ссылку, убрать проект, `test_command`,
  `worktree_setup`, `allow-path`) работает только для проектов `LocalProjects` и только в режиме
  входа `local`.
- **`ui.html`** получает режим `server`, если включён `--hub`, иначе `local`. Сама страница не меняется.
- **Флаги.** `aiflow up [--foreground]` — служба со своими проектами, панель на `127.0.0.1:<ui_port>`.
  `aiflow up --foreground --hub` — hub: настройки из тех же переменных окружения, что сейчас
  (`Aiflow__PublicOrigin`, `Oidc__*`, `Aiflow__KnownProxies`, `Aiflow__DataDir`, `Aiflow__Lang`,
  `ASPNETCORE_URLS`), проходов очереди нет, своих проектов нет. Запуск hub вместе с собственными
  проектами не цель, но устройство его не запрещает: источники — список.
- **Нода** — не режим веб-сервера, а клиент в службе. Он работает при любом режиме, если есть
  `~/.aiflow/node/node.json`.
- **База hub** (ноды, токены, снимки, команды, аудит; EF Core, миграции) создаётся только с `--hub`.
  Образ, том `/data`, база и миграции — прежние: обновление развёрнутого сервера не теряет нод и
  журнала.
- `ui.html`, `web/*` и JSON-схемы протокола берутся из `plugins/aiflow/` того же коммита. Папка
  `vendor/`, `scripts/fetch-plugin.sh` и CI-задание `vendor-check` удаляются. Панель на сервере
  всегда той же версии, что у нод из этого релиза.
- **CI и образ — только на GitHub.** `claude-plugins` публичный, поэтому всё идёт на раннерах GitHub,
  без `self-hosted`. Образ hub публикуется в GitHub Container Registry (`ghcr.io/<владелец>/aiflow`)
  с `GITHUB_TOKEN` (`permissions: packages: write`) после пуша в `master` (тег `edge`) и тега `v*`
  (тег версии и `latest`). Пакет публичный: сервер тянет образ без входа в реестр.

## Задачи

Порядок: `hub-move` → `dotnet-skeleton` → `dotnet-core` → `dotnet-tools` → (`dotnet-view`,
`dotnet-review`, `dotnet-dispatch-sessions` одновременно) → `dotnet-dispatch-flow` → `dotnet-cli` →
(`dotnet-service`, `dotnet-hooks` одновременно) → `dotnet-node` → `switch` → `python-removal` →
`local-db`. Параллельно основной цепочке: `dotnet-dist` после `dotnet-skeleton`; `web-modes` после
`dotnet-view` (нужна до `dotnet-service`).

### hub-move — сервер в `claude-plugins/dotnet` · без зависимостей

Перенести репозиторий сервера (`git@github-tabacat:tabacat/aiflow-server.git`, ветка `main`) в
`dotnet/` с историей (`git subtree add --prefix=dotnet …` или подобное; без `.aiflow/` сервера).

- `Aiflow.Server` → `Aiflow.Web`, решение → `dotnet/Aiflow.slnx`. Пространства имён можно оставить.
  Устройство кода не менять: режимы делает `web-modes`.
- `ui.html`, `web/*`, `web/fonts/*` и схемы протокола — из `plugins/aiflow/` (относительные пути в
  `.csproj` и тестах). Удалить `vendor/`, `scripts/fetch-plugin.sh`, задание `vendor-check` и
  упоминания вендоринга в README и `docs/ARCHITECTURE.md`.
- Сквозной тест (`e2e/`): нода собирается из `plugins/aiflow/` того же коммита, а не из коммита
  из `VERSION`.
- CI: новый workflow `dotnet.yml` в `.github/workflows/` — формат, сборка, тесты, `docker build`,
  e2e на раннерах GitHub, на `pull_request` и `push`. Публикация образа — отдельный workflow в
  `ghcr.io` на раннерах GitHub, только `push` в `master` и теги `v*` (раздел 6); метки OCI и теги
  образа — как в `publish.yml` сервера, кроме реестра. `self-hosted` и секретов `REGISTRY*` в
  `claude-plugins` нет. Python-CI не меняется.
- `docs/ARCHITECTURE.md` сервера → `dotnet/ARCHITECTURE.md`. В README плагина — строка о том, где
  лежит hub.

Человеку: после первой публикации сделать пакет `aiflow` в GitHub публичным (настройки пакета) и
перевести развёрнутый сервер на образ из `ghcr.io` (тот же том `/data`). После мержа — архивировать
`aiflow-server`.

Приёмка: тесты hub проходят в новом месте без изменения проверок. `docker build` и e2e зелёные.
Панель hub отдаёт текущий `ui.html` из `plugins/aiflow/scripts/` (тест: страница содержит строку,
которая есть только в текущем `ui.html`).

### dotnet-skeleton — проекты и исполняемый файл · после hub-move

- Проекты раздела 4 (пустые, кроме нужного ниже) и проекты тестов. `Aiflow.Web` становится
  библиотекой. Исполняемый файл `Aiflow` (имя сборки `aiflow`) запускает hub командой
  `aiflow up --foreground --hub`; образ Docker запускает её же. Без `--hub` команда `up` пока
  отвечает «не перенесено» с кодом ошибки.
- `aiflow --version` печатает версию так же, как Python (`BUILD` из `aiflow_core.py`: версия из
  манифеста, папка версии в кэше плагинов или `dev`).
- Тексты: помощник `L(ru, en)` и выбор языка, как в `aiflow_core.py`. Перенести его тесты.
- Публикация: single-file, self-contained, ReadyToRun для четырёх платформ раздела 3 — задание CI
  собирает их как артефакты (без релиза).
- Замер: время `aiflow --version` у .NET и `python aiflow.py --version` на Windows и Linux. Цифры —
  в `dotnet/README.md`. Если .NET медленнее 200 мс, предложить в отчёте, что с этим делать (ничего не
  менять самой задачей).
- `dotnet/PORTED.md` с таблицей раздела 4 (пока всё «не перенесено»), `dotnet/README.md`.

Приёмка: CI зелёный; `aiflow up --foreground --hub` поднимает hub, e2e проходит; бинарники четырёх платформ
собираются; замер записан.

### dotnet-core — ядро и Store · после dotnet-skeleton

Перенести `aiflow_core.py`, `aiflow_task.py`, `aiflow_store.py`, `aiflow_events.py` в `Aiflow.Core`:
пути, состояния задач, настройки по умолчанию и их загрузку, выбор модели, время, процессы,
JSON-файлы, `FileLock`, `Store`, отчёты сессий, события.

Тесты: перенести тесты этих модулей (`test_settings_loading.py`, `test_events.py` и проверки ядра и
`Store` из `test_dispatcher.py`: `TaskSchema`, `StateDir`, `OldSettings`, `TaskDates`).
Плюс совместимость: тест, который запускает Python (`plugins/aiflow/scripts`) на временной папке,
пишет состояние одним движком и читает другим в обе стороны (очередь, задача, настройки, события,
блокировка). Python в CI есть. Без Python тест пропускается.

Приёмка: перенесённые тесты зелёные; тест совместимости зелёный на Windows и Linux; `PORTED.md`
обновлён.

### dotnet-tools — Claude, GH, opencode, расход · после dotnet-core

Перенести `aiflow_tools.py` (классы `Claude`, `GH`, opencode, `failed_tests` и прочее) и
`aiflow_usage.py` в `Aiflow.Tools`. Интерфейсы для подделок, сами подделки — в общем проекте
тестов (как `FakeClaude` и подделка `gh` в `tests/helpers.py`).

Тесты: `test_session_launch.py`, `test_session_list.py`, `test_opencode2.py`, `test_gh_account.py`,
`test_cache_hit.py`, `test_transcript.py`, `test_daily.py`, классы `Cost`, `ReviewerUsage`,
`CoordinatorUsage`, `ContextWindow` из `test_dispatcher.py` — те их части, что проверяют эти модули.

Приёмка: тесты зелёные; аргументы вызова `claude`, `gh`, `opencode` совпадают с Python (тест на
сравнение командных строк по таблице случаев).

### dotnet-view — состояние для панели и статус · после dotnet-tools

Перенести `aiflow_view.py` в `Aiflow.View`: состояние проекта для панели, текст `aiflow status`,
статистика.

Тесты: `test_lang_view.py`, класс `Stats` и проверки вида из `test_dispatcher.py` (`BoardSteps`,
`StepTimeAndCycles`). Плюс тест совпадения: на наборе фикстур `.aiflow/` (собрать из тестовых
сценариев Python, без личных данных и путей) JSON состояния панели и вывод `status` / `status --json`
у .NET и Python одинаковы. Фикстуры и эталоны — в `dotnet/tests/fixtures/`, скрипт, который
пересобирает эталоны из Python, — рядом.

Приёмка: тесты и сравнение с эталонами зелёные.

### web-modes — один веб-сервер для службы и hub · после dotnet-view

Разложить `Aiflow.Web` (бывший сервер) по разделу 6: интерфейсы `IProjectSource`, `IActionTarget`,
режим входа `AuthMode` и один реестр действий.

- Код hub становится реализациями `NodeProjects`, `NodeCommands` и режима входа `oidc`. Поведение hub
  не меняется.
- Реестр действий: имена, `remote_ok` и «только локально» — по `aiflow_actions.py`. Реестр
  описывает действия, обработчики локальных действий в него подставляет служба (`dotnet-service`).
  `RemoteActions` hub заменяется этим реестром.
- Режим входа `local`: слушать только `127.0.0.1`, токен страницы и проверки запросов — как в
  `aiflow_ui.py` (токен в странице, заголовок `X-Aiflow-Token`, проверка заголовка `Host`). OIDC и база hub в этом режиме не регистрируются.
- Маршруты `/node/v1/*`, `/api/nodes*`, `/api/audit`, `/api/commands/*` — только с `--hub`.
- `LocalProjects` на `Store` и `Aiflow.View` (состояние проектов для `/api/state`), `/api/settings`
  локального проекта. `LocalActions` пока без обработчиков: отвечает «не перенесено».

Приёмка: тесты hub зелёные без изменения проверок; новые тесты — сервер в режиме `local` с
подделанными источником и целью отдаёт `/api/state` и исполняет `/api/action`; в режиме `local` нет
`/node/v1/*` и входа OIDC; в режиме hub действие «только локально» отклоняется до постановки
команды; `/api/state` в режиме `local` на фикстурах `dotnet-view` совпадает с Python.

### dotnet-review — раунд ревью · после dotnet-tools

Перенести `review.py` в `Aiflow.Queue`: CI-гейт, защищённые пути, модель ревьюера, инлайн-ревью,
автомерж, ревью плана. Вызов как отдельного процесса — `aiflow` с той же подкомандой и
аргументами, с какими его сейчас запускает очередь (`spawn_review_process` в `aiflow_dispatcher.py`).

Тесты: `test_review.py` целиком, `AutoReview`, `ReviewerModelName`, `MergeWorkflows`,
`SkippedJobsInTheSummary`, `FailedBuildLog`, `PushRunsFromGh` из `test_dispatcher.py`.

Приёмка: тесты зелёные; комментарии ревью и вызовы `gh` совпадают с Python на тех же подделках.

### dotnet-dispatch-sessions — Dispatcher: сессии и проход · после dotnet-tools

Первая половина `aiflow_dispatcher.py` и `aiflow_prompts.py` в `Aiflow.Queue`: `Dispatcher`, проход
(`tick`, `tick_task`), запуск, пробуждение и подхват сессий, отчёты, лимиты и паузы, команды очереди,
поправки и входящие, удержание задач, планирование до одобрения плана, `needs_human`, повтор.
`aiflow_serve.py` — та часть, без которой проход не работает.

Тесты из `test_dispatcher.py`: `Planning`, `ReportChecks`, `TurnWithoutReport`, `HungBackground`,
`Retry`, `NeedsHuman`, `PlanCheck`, `PlanQuestions`, `Pauses`, `PauseTheButtonCannotLift`,
`RateLimit`, `Dependencies`, `SessionModel`, `Models`, `ModelCycles`, `Coordinator`,
`PlannerInstructions`, `SearchRule`, `ApproveWhilePlannerWorks`, `BlockedSessionSaysWhy`,
`SettleWaitingSessions`, `EarlyPr`, `AmendmentNotInThePlanYet`, `LongChecksInTheInstructions`,
`EntryModuleNames`, `Misc`; плюс `test_session.py`, `test_amend_moved.py`, `test_goal.py`,
`test_lang_dispatcher.py`. Граница с `dotnet-dispatch-flow` — по коду; если тест нужен обеим, его
переносит эта задача.

Приёмка: перечисленные тесты зелёные; тексты пробуждения сессий совпадают с Python (сравнение на
эталонах, как в `dotnet-view`).

### dotnet-dispatch-flow — Dispatcher: ревью, мерж, base-ветка · после dotnet-dispatch-sessions, dotnet-review

Вторая половина `aiflow_dispatcher.py`: очередь ревью, работа в ревью, мерж и `after_merge`,
worktree (создание, настройка, удаление), dev-серверы задачи (`aiflow_serve.py` полностью), красная
base-ветка и задача её починки, связанные проекты, обновление версии службы.

Тесты из `test_dispatcher.py`: `ReviewQueue`, `InReview`, `ReviewStartedByTheWorker`,
`RetryAfterTheReviewLimit`, `BaseBranchCi`, `RedBaseHoldsOnlyReviews`, `BaseFix`, `WorktreeSetup`,
`LinkedProjects`, `ServiceVersion`, `McpServer` (часть про очередь); плюс `test_base_red.py`,
`test_ci_checks.py`, `test_worktree_drop.py`, `test_version_update.py`. Всё, что осталось
неперенесённым из `test_dispatcher.py` после обеих задач, — перенести здесь или записать в
`PORTED.md` с причиной.

Приёмка: тесты зелёные; в `PORTED.md` у `aiflow_dispatcher.py` и `test_dispatcher.py` нет
неразобранных строк.

### dotnet-cli — команды CLI · после dotnet-dispatch-flow, dotnet-view

Перенести `aiflow.py` в `Aiflow`: все команды из раздела «Commands» README плагина и служебные
(`report`, `review`, `reply`, `enqueue`, `run --events`, `doctor --hook`, `gh-env --hook` и все
остальные, что есть в разборе аргументов). Аргументы, справка, вывод и коды выхода — как у Python.
Команды службы (`up`, `down`, `ui`, `app`) пока отвечают «не перенесено» с кодом ошибки; их делает
`dotnet-service`.

Тесты: `test_lang_cli.py`, `test_orchestrator_tab.py`, CLI-части остальных тестов. Плюс тест
совпадения: таблица вызовов CLI на фикстурах (код выхода, stdout, stderr, изменения в `.aiflow/`) у
.NET и Python одинаковы.

Приёмка: тесты зелёные; агент, у которого `bin/aiflow` указывает на .NET (`AIFLOW_ENGINE=dotnet`),
проходит сценарий «отчёт планировщика → план → отчёт исполнителя» на подделках.

### dotnet-service — служба и локальная панель · после dotnet-cli, web-modes

Перенести `aiflow_service.py`, `aiflow_actions.py` (обработчики), `aiflow_pwa.py` в `Aiflow.Service`,
а то, что осталось от `aiflow_ui.py` после `web-modes`, — в `Aiflow.Web`: служба на несколько
проектов, проходы очереди, автозапуск, регистрация `aiflow://`, приложение-панель, обработчики
действий в `LocalActions`. Локальная панель — это `Aiflow.Web` в режиме `local` (раздел 6): своего
HTTP-сервера у службы нет. Команды `up` (без `--hub`), `down`, `stop`, `ui`, `app`, `projects`,
`forget`, `tick`.

Тесты: `test_actions.py`, `test_app.py`, `test_open_link.py`, `test_panel_sessions.py`,
`test_panel_wait.py`, `test_toast_sync.py`, `test_lang_panel.py`, `test_lang_service.py`,
`test_panel_server_mode.py` (часть локальной панели), `TrayAndApp`, `InstallableApp`, `AppAddress`,
`ToastLink`, `Notify`, `SessionTab` из `test_dispatcher.py`. Плюс сравнение ответов `/api/state` и
`/api/action` с Python на фикстурах.

Приёмка: тесты зелёные; служба .NET поднимается, держит проект и делает проходы на подделках; панель
открывается и работает с тем же `ui.html` без правок в нём.

### dotnet-hooks — хуки, MCP, трей, Agentation · после dotnet-cli

Перенести `search_guard.py`, `write_fence.py`, `prompt_hook.py`, `inbox_hook.py`, `aiflow_mcp.py`,
`aiflow_tray.py`, `aiflow_agentation.py` в `Aiflow` и `Aiflow.Service` (подкоманды того же
исполняемого файла). Быстрый выход обёрток `bin/aiflow-guard`, `bin/aiflow-inbox` без сессий задач
(проверка папки в `sh`) сохранить.

Тесты: `test_search_guard.py`, `test_write_fence.py`, `test_agentation.py`, `McpServer` (часть MCP).

Приёмка: тесты зелёные; вход и выход хуков (JSON stdin/stdout, коды выхода) совпадают с Python на
таблице случаев.

### dotnet-node — клиент ноды · после dotnet-service

Перенести `aiflow_node.py` в `Aiflow.Service`: `aiflow node join|status|leave`, потоки службы
(токен, снимок, долгий опрос команд, исполнение через `LocalActions` и общий реестр действий с
`origin=remote:<user>`, повторы). Снимок — то же состояние, что `LocalProjects` отдаёт панели, после
очистки (как `remote_state()` в Python).
Ключ и подпись — `ECDsa` без `openssl` (раздел 3); вектор `protocol/examples/signature/` должен
проверяться.

Тесты: `test_node.py`, `test_protocol.py` (с поддельным сервером, как `tests/node_server_stub.py`).
Плюс: нода, вошедшая из Python (её `key.pem`, `node.json`, `seen.json`), после переключения движка
работает без нового `join`.

Приёмка: тесты зелёные; e2e hub проходит с .NET-нодой; второй прогон e2e — со старой Python-нодой
(обе должны работать с одним hub).

### dotnet-dist — бинарники и обёртки · после dotnet-skeleton

- Workflow релиза: на каждый пуш в `master` — архивы четырёх платформ и `SHA256SUMS` в релиз
  `build-<sha>` (раннеры GitHub; старые релизы `build-*` старше 30 дней удалять, кроме последнего).
- Обёртки `bin/aiflow`, `bin/aiflow.cmd`, `bin/aiflow-guard`, `bin/aiflow-prompt`, `bin/aiflow-inbox`:
  движок по `AIFLOW_ENGINE` или `engine` в `~/.aiflow/config.json` (раздел 3). Для `dotnet` —
  бинарник из `~/.aiflow/bin/<sha>/`, при его отсутствии — скачать (`curl`, на Windows ещё
  PowerShell), проверить SHA-256, распаковать. Не скачалось или не сошлась сумма — сообщение и
  Python, если он есть. `<sha>` — версия установленного плагина (папка в кэше плагинов); в рабочей
  копии репозитория — сборка из `dotnet/` (`dotnet run` не годится: долго; брать опубликованную
  сборку из `dotnet/artifacts/`).
- Правило «самая новая установленная версия», которое сейчас есть в обёртках, — сохранить для обоих
  движков.
- `aiflow doctor` показывает движок, путь к бинарнику и его версию.

macOS не собирать: человек сказал, что она не нужна (раннеры macOS arm64 на GitHub часто не выдаются).

Приёмка: тест обёрток (sh и cmd) на подделанном релизе — выбор движка, скачивание, проверка суммы,
отказ при чужой сумме, переход на Python. Релиз `build-<sha>` появляется после мержа.

### switch — .NET по умолчанию · после dotnet-node, dotnet-hooks, dotnet-dist

- Неделя «в тени» — человеку: на своей машине включить `engine: dotnet`, работать как обычно,
  расхождения ставить задачами.
- Задача: по умолчанию `engine = dotnet`; Python остаётся откатом (`engine: python`). README плагина:
  требования (Python больше не нужен для движка `dotnet`, `openssl` для ноды не нужен), установка,
  откат. CHANGELOG — что сделать при переходе.
- `PORTED.md`: все строки «перенесено» или с причиной.
- `BUGS.md`: ни одной записи «C#: not ported yet» или «C#: open».

Приёмка: CI зелёный; e2e с .NET-нодой; в `PORTED.md` нет неперенесённых модулей и тестов; в `BUGS.md` все
ошибки закрыты в C#.

### python-removal — удалить Python-движок · после switch, только с подтверждения человека

Ставить, когда человек подтвердил, что .NET-движок проработал неделю без отката. Удалить
`plugins/aiflow/scripts/*.py` (кроме того, что ещё нужно обёрткам или e2e старых нод), Python-тесты,
Python-CI и ветку `python` в обёртках. Ноды на старом Python-плагине продолжают работать с hub
(протокол v1 не меняется). README и CHANGELOG — без Python. `ui.html` переезжает в `dotnet/`, если так
проще, и сборка берёт его оттуда.

Приёмка: CI зелёный без Python; плагин ставится из маркетплейса и работает на чистой машине без
Python.

### local-db — локальное состояние в SQLite · после python-removal

Перенести состояние очереди из файлов `.aiflow/` в SQLite (EF Core, миграции при старте, как в hub).
Что остаётся файлами — решить в плане по коду. Файлы, которые пишут и читают сессии Claude (отчёты,
заметки, вложения), остаются файлами, пока агенты работают с ними напрямую. Миграция существующих
`.aiflow/` при первом запуске, без потери истории; откат — резервная копия папки.

Приёмка: тесты на миграцию реальной (обезличенной) папки `.aiflow/`; статистика и панель после
миграции те же, что до.

## Открытые вопросы для планировщиков

Решить самим и записать в план, если человек не ответил:

1. Точная граница между `dotnet-dispatch-sessions` и `dotnet-dispatch-flow` — по коду
   `aiflow_dispatcher.py`. Главное — чтобы первая задача была проверяемой сама по себе.
2. Если тест Python проверяет одновременно модули двух задач, переносит его та задача, что идёт
   раньше. Недостающие части она подделывает и записывает это в `PORTED.md`.
3. Если повторить поведение Python в C# дословно нельзя (разница в библиотеках), — повторить
   наблюдаемое поведение (файлы, вывод, вызовы программ) и описать разницу в `PORTED.md`.
