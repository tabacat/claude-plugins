# Архитектура

Карта репозитория для планировщика aiflow. Держите её короткой и актуальной:
после заметных мержей обновляйте задачей `simple` «обнови ARCHITECTURE.md».

## Модули
- `.claude-plugin/` — маркетплейс репозитория; единственный плагин — `plugins/aiflow`.
- `plugins/aiflow/.claude-plugin/plugin.json` — манифест плагина. Версии в нём нет: версия — SHA коммита, каждый смерженный коммит ставится как новая версия.
- `dotnet/` — вся логика: решение .NET `Aiflow.slnx` (CLI `aiflow`, очередь, ревью, служба, панель, MCP-сервер,
  нода, hub). Карта проектов — `dotnet/README.md` и `dotnet/ARCHITECTURE.md`.
- `plugins/aiflow/bin/` — обёртки запуска (`aiflow`, `aiflow.cmd`, хуки `aiflow-guard`, `aiflow-prompt`,
  `aiflow-inbox`); `lib/engine.sh`, `lib/engine.cmd` — найти, скачать и запустить .NET-сборку `aiflow`.
- `plugins/aiflow/web/` — файлы панели: значки, шрифты, манифесты PWA (встраиваются в сборку).
- `plugins/aiflow/agents/` — агенты: orchestrator, planner, worker, session, explorer, researcher.
- `plugins/aiflow/skills/` — скиллы intake, discuss, resume, ui.
- `plugins/aiflow/prompts/` — промпты планировщика; `templates/` — файлы, которые раскладывает `aiflow init`, и промпты ревьюера.
- `plugins/aiflow/hooks/hooks.json`, `monitors/monitors.json` — регистрация хуков и мониторов плагина.
- `plugins/aiflow/protocol/` — контракт протокола нода ↔ сервер v1: JSON Schema, примеры, вектор подписи (проверяют тесты hub в `dotnet/tests`).
- `docs/` — документация и скриншоты для README.

## Соглашения
- Тесты: из `dotnet/` — `dotnet test`. `tests/Aiflow.Testing` даёт подделки `claude` и `gh`, временный проект и
  часы; тест падает, если запустил бы настоящий `claude`, `gh` или `opencode`.
- Проверки: `dotnet format --verify-no-changes`, `dotnet build -warnaserror`. CI (`.github/workflows/dotnet.yml`)
  гоняет их и тесты на Windows и Linux, собирает бинарники и сквозной тест `dotnet/e2e`.
- Интерфейс двуязычный (ru/en, `AIFLOW_LANG`): новые строки — через `L(ru, en)`.
- Публичный репозиторий: никаких личных путей, логинов и почт в файлах и коммитах.

## Внешние зависимости
- `claude` (Claude Code CLI) — фоновые сессии задач. Без него и без `gh` проход очереди выполняет только
  команды очереди и падает с причиной (нода aiflow-server без Claude Code).
- `gh` — PR, метки, CI.
- `opencode` — модель ревьюера (`reviewer_model`).
