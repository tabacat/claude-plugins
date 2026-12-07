# Архитектура

Карта репозитория для планировщика aiflow. Держите её короткой и актуальной:
после заметных мержей обновляйте задачей `simple` «обнови ARCHITECTURE.md».

## Модули
- `src/Aiflow.Server/` — приложение ASP.NET Core minimal API (.NET 10). Входная точка `Program.cs`: настройки, forwarded headers, DataProtection, миграции при старте, `GET /healthz`.
- `src/Aiflow.Server/Options/` — классы настроек (`AiflowOptions`, `OidcOptions`) и разбор `Aiflow:KnownProxies` (`ProxyList`).
- `src/Aiflow.Server/Data/` — `AiflowDbContext` (SQLite), сущности `Entities.cs` (`Nodes`, `Tokens`, `Snapshots`, `Commands`, `Audit`), миграции в `Data/Migrations/`.
- `tests/Aiflow.Server.Tests/` — xUnit; `AiflowFactory` поднимает приложение на временной SQLite-базе.
- `Dockerfile`, `docker-compose.yml` — образ (multi-stage, chiseled, не root, том `/data`) и пример запуска.
- `.github/workflows/ci.yml` — формат, сборка, тесты, `docker build`.

## Соглашения
- Сборка: `dotnet build -warnaserror`; формат: `dotnet format --verify-no-changes`; тесты: `dotnet test` из корня.
- Версии пакетов — только в `Directory.Packages.props`; SDK закреплён в `global.json`.
- Время в базе — UTC `DateTime` (не `DateTimeOffset`: SQLite не умеет сравнивать его в запросах EF). Статусы — строки в нижнем регистре.
- Новая миграция: `dotnet tool restore`, затем `dotnet ef migrations add <Имя> --project src/Aiflow.Server --output-dir Data/Migrations`. Тест проверяет, что модель не расходится с последней миграцией.
- Тесты не используют EF InMemory: нужна настоящая SQLite (миграции применяются при старте).
- Настройки — переменные окружения (`Aiflow__DataDir`, `Oidc__Authority` и т. д.), описаны в README.

## Внешние зависимости
- EF Core + SQLite — хранилище и миграции.
- `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` — проверка базы в `/healthz`.
- `Microsoft.AspNetCore.Mvc.Testing`, xUnit — тесты.
