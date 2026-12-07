# Архитектура

Карта репозитория для планировщика aiflow. Держите её короткой и актуальной:
после заметных мержей обновляйте задачей `simple` «обнови ARCHITECTURE.md».

## Модули
- `src/Aiflow.Server/` — приложение ASP.NET Core minimal API (.NET 10). Входная точка `Program.cs`: настройки, forwarded headers, DataProtection, миграции при старте, `GET /healthz`.
- `src/Aiflow.Server/Options/` — классы настроек (`AiflowOptions`, `OidcOptions`) и разбор `Aiflow:KnownProxies` (`ProxyList`).
- `src/Aiflow.Server/Data/` — `AiflowDbContext` (SQLite), сущности `Entities.cs` (`Nodes`, `Tokens`, `Snapshots`, `Commands`, `Audit`), миграции в `Data/Migrations/`.
- `src/Aiflow.Server/Nodes/` — аутентификация нод (протокол v1, разделы 4.1–4.4): `NodeKey` (ключ P-256, `node_id`, подпись), `ChallengeStore` (одноразовые вызовы в памяти, 60 с), `NodeRegistry` (заявки, токены, одобрение и отзыв, аудит), `NodeEndpoints` (`/node/v1/challenge|enroll|token|ping`), `NodeBearerHandler` (схема `NodeBearer` и политика `Node`, не схема по умолчанию), `NodeRateLimits` (по IP и по `node_id`), `NodeCleanupService` (раз в 5 минут), `NodeProtocol` (заголовок `X-Aiflow-Protocol`, ответ 426, JSON), `NodeServices.AddNodeAuth`.
- `vendor/aiflow-plugin/` — контракт протокола из тега плагина (`scripts/fetch-plugin.sh <tag>`), `VERSION` — тег и коммит. Руками не править.
- `tests/Aiflow.Server.Tests/` — xUnit; `AiflowFactory` поднимает приложение на временной SQLite-базе. `Nodes/NodeTestHost` — приложение с `PublicOrigin` и ручными часами (`ManualTime`), `Nodes/ProtocolSchemas` — проверка по вендоренным схемам; `Fixtures/openssl/` — ключ и подписи от `openssl` (`make-fixture.sh`).
- `Dockerfile`, `docker-compose.yml` — образ (multi-stage, chiseled, не root, том `/data`) и пример запуска.
- `.github/workflows/ci.yml` — формат, сборка, тесты, `docker build`.

## Соглашения
- Сборка: `dotnet build -warnaserror`; формат: `dotnet format --verify-no-changes`; тесты: `dotnet test` из корня.
- Версии пакетов — только в `Directory.Packages.props`; SDK закреплён в `global.json`.
- Время в базе — UTC `DateTime` (не `DateTimeOffset`: SQLite не умеет сравнивать его в запросах EF). Статусы — строки в нижнем регистре.
- Новая миграция: `dotnet tool restore`, затем `dotnet ef migrations add <Имя> --project src/Aiflow.Server --output-dir Data/Migrations`. Тест проверяет, что модель не расходится с последней миграцией.
- Тесты не используют EF InMemory: нужна настоящая SQLite (миграции применяются при старте).
- Время — через внедрённый `TimeProvider` (в тестах `ManualTime`).
- Новые схемы аутентификации не делать схемой по умолчанию для `/node/v1/*`: там только `NodeBearer`.
- Настройки — переменные окружения (`Aiflow__DataDir`, `Oidc__Authority` и т. д.), описаны в README.

## Внешние зависимости
- EF Core + SQLite — хранилище и миграции.
- `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` — проверка базы в `/healthz`.
- `Microsoft.AspNetCore.Mvc.Testing`, xUnit — тесты.
- `claude-plugins` (`plugins/aiflow/protocol/`) — JSON-схемы протокола нод, вендорятся скриптом.
