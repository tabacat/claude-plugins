# Архитектура hub (`dotnet/`)

Карта сервера aiflow (hub) для планировщика aiflow. Держите её короткой и актуальной:
после заметных мержей обновляйте задачей `simple` «обнови dotnet/ARCHITECTURE.md». Пути ниже — от `dotnet/`.
Пространства имён C# пока `Aiflow.Server.*`, проекты — `Aiflow.Web` и `Aiflow.Web.Tests`, решение — `Aiflow.slnx`.

## Модули
- `src/Aiflow.Web/` — приложение ASP.NET Core minimal API (.NET 10). Входная точка `Program.cs`: настройки, forwarded headers, DataProtection, миграции при старте, `GET /healthz`.
- `src/Aiflow.Web/Options/` — классы настроек (`AiflowOptions`, `OidcOptions`) и разбор `Aiflow:KnownProxies` (`ProxyList`).
- `src/Aiflow.Web/Data/` — `AiflowDbContext` (SQLite), сущности `Entities.cs` (`Nodes`, `Tokens`, `Snapshots`, `Commands`, `Audit`), миграции в `Data/Migrations/`.
- `src/Aiflow.Web/Nodes/` — аутентификация нод (протокол v1, разделы 4.1–4.4): `NodeKey` (ключ P-256, `node_id`, подпись), `ChallengeStore` (одноразовые вызовы в памяти, 60 с), `NodeRegistry` (заявки, токены, одобрение и отзыв, аудит), `NodeEndpoints` (`/node/v1/challenge|enroll|token|ping`), `NodeBearerHandler` (схема `NodeBearer` и политика `Node`, не схема по умолчанию), `NodeRateLimits` (по IP и по `node_id`), `NodeCleanupService` (раз в 5 минут; также истекает команды и удаляет финальные старше 7 дней), `NodeProtocol` (заголовок `X-Aiflow-Protocol`, ответ 426, JSON), `NodeServices.AddNodeAuth`.
- `src/Aiflow.Web/State/` — снимки нод (раздел 4.5): `SnapshotReader` (gzip, лимит 10 МБ до и после распаковки, проверка `seq` и `projects[].key`), `SnapshotStore` (одна строка на ноду, замена только при большем `seq` одним upsert; сборка `GET /api/state`), `StateEndpoints` (`PUT /node/v1/state`).
- `src/Aiflow.Web/Commands/` — команды (разделы 4.6–4.7): `RemoteActions` (список разрешённых действий), `CommandStore` (создание, выдача, результат, истечение — условные обновления, аудит в той же транзакции; истечение только через `ExpireOverdueAsync`), `CommandSignals` (сигналы в памяти: нода и результат команды; один процесс), `CommandTimings` (время жизни 10 мин, повторная выдача 2 мин, ожидание действия 15 с, long-poll до 30 с; тесты подменяют), `CommandEndpoints` (`GET /node/v1/commands`, `POST /node/v1/commands/{id}/result`), `BodyReader` (тела с лимитом).
- `src/Aiflow.Web/Api/RemoteEndpoints.cs` — `GET /api/state`, `POST /api/action`, `GET /api/commands/{id}`, `GET /api/settings`; `Issuer` создаёт команду, будит ноду и ждёт результат.
- `src/Aiflow.Web/Panel/` — панель: `PanelAssets` (встроенные `ui.html` и PWA-файлы, проверка четырёх плейсхолдеров `__AIFLOW_*__` при старте), `PanelEndpoints` (`GET /` с nonce и CSP для вошедшего пользователя; `/manifest.webmanifest`, `/icon-192.png`, `/icon-512.png`, `/fonts/{file}` (папка шрифтов плагина, точное имя из встроенных файлов, иначе 404) без сессии), `SecurityHeaders` (`nosniff`, `no-referrer`, `X-Frame-Options: DENY` на каждый ответ, первым в конвейере). Язык — `Aiflow:Lang` (`ru` или `en`, иначе старт падает).
- `src/Aiflow.Web/Auth/` — вход пользователя: `AuthSetup` (cookie, OIDC, политика `user`, antiforgery), `AntiforgeryFilter`, `AllowedGroupRequirement`, `TestAuth` (тестовый вход `POST /e2e/login` для сквозного теста: только `Aiflow:TestAuth=true` и окружение `E2E`, иначе старт падает; OIDC тогда не регистрируется, страница без сессии — 401).
- `src/Aiflow.Web/Api/NodeAdminEndpoints.cs` — `GET /api/nodes`, `POST /api/nodes/{id}/approve|revoke|rename`; аудит `node.approve|revoke|rename` с пользователем и IP в той же транзакции, что и изменение (`NodeRegistry`).
- Файлы плагина того же коммита: `Aiflow.Web.csproj` встраивает `plugins/aiflow/scripts/ui.html`, `plugins/aiflow/web/*` и `plugins/aiflow/web/fonts/*` из корня репозитория (в csproj — `../../../plugins/aiflow/...`; логические имена `panel/...`), тесты копируют к себе `plugins/aiflow/protocol/**` (в `protocol/`) и файлы панели (в `plugin/`). Правка панели или протокола в плагине запускает тесты hub.
- `tests/Aiflow.Web.Tests/` — xUnit; `AiflowFactory` поднимает приложение на временной SQLite-базе. `Nodes/NodeTestHost` — приложение с `PublicOrigin` и ручными часами (`ManualTime`), короткими `CommandTimings`, помощниками для снимков, команд и вошедшего пользователя (`UserAsync`); `Commands/`, `State/` — тесты S4; `Nodes/ProtocolSchemas` — проверка по схемам плагина; `Panel/PanelTests` — панель (в том числе что `/` отдаёт текущий `ui.html` плагина); `Fixtures/openssl/` — ключ и подписи от `openssl` (`make-fixture.sh`).
- `Dockerfile`, `Dockerfile.dockerignore`, `docker-compose.yml` — образ (multi-stage, chiseled, не root, том `/data`; контекст сборки — корень репозитория, dockerignore пропускает только входы сборки) и пример запуска с образом `ghcr.io/tabacat/aiflow:edge`.
- `e2e/` — сквозной тест: `docker-compose.yml` (`certs`, `server`, `proxy` nginx с TLS, `node`), `nginx.conf`, `make-certs.sh`, `node/` (образ ноды из `plugins/aiflow/` рабочего дерева, проект-заглушка; контекст — корень репозитория), `run.py` (сценарий, только stdlib Python; `python3 dotnet/e2e/run.py`).
- CI в корне репозитория: `.github/workflows/dotnet.yml` — формат, сборка, тесты (Ubuntu и Windows), `docker build`, сквозной тест; `.github/workflows/hub-image.yml` — публикация образа в `ghcr.io` на push в `master` и теги `v*`.

## Соглашения
- Сборка: `dotnet build -warnaserror`; формат: `dotnet format --verify-no-changes`; тесты: `dotnet test` из `dotnet/`.
- Версии пакетов — только в `Directory.Packages.props`; SDK закреплён в `global.json`.
- Время в базе — UTC `DateTime` (не `DateTimeOffset`: SQLite не умеет сравнивать его в запросах EF). Статусы — строки в нижнем регистре.
- Новая миграция: `dotnet tool restore`, затем `dotnet ef migrations add <Имя> --project src/Aiflow.Web --output-dir Data/Migrations`. Тест проверяет, что модель не расходится с последней миграцией.
- Тесты не используют EF InMemory: нужна настоящая SQLite (миграции применяются при старте).
- Время — через внедрённый `TimeProvider` (в тестах `ManualTime`). Ожидания (long-poll, ожидание результата) — в реальном времени из `CommandTimings`, не через `TimeProvider`: `ManualTime` сам не идёт.
- Новые схемы аутентификации не делать схемой по умолчанию для `/node/v1/*`: там только `NodeBearer`.
- Настройки — переменные окружения (`Aiflow__DataDir`, `Oidc__Authority` и т. д.), описаны в README.

## Внешние зависимости
- EF Core + SQLite — хранилище и миграции.
- `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` — проверка базы в `/healthz`.
- `Microsoft.AspNetCore.Mvc.Testing`, xUnit — тесты.
- `plugins/aiflow/` этого репозитория — JSON-схемы протокола нод, панель и нода сквозного теста.
