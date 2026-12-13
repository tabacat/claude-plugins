# Архитектура

Карта репозитория для планировщика aiflow. Держите её короткой и актуальной:
после заметных мержей обновляйте задачей `simple` «обнови ARCHITECTURE.md».

## Модули
- `.claude-plugin/` — маркетплейс репозитория; единственный плагин — `plugins/aiflow`.
- `plugins/aiflow/.claude-plugin/plugin.json` — манифест плагина. Версии в нём нет: версия — SHA коммита, каждый смерженный коммит ставится как новая версия.
- `plugins/aiflow/scripts/` — вся логика, Python без внешних зависимостей:
  - `aiflow.py` — CLI `aiflow` (init, doctor, enqueue, status, review, up, ui …), входная точка.
  - `aiflow_core.py` — версия и пути, состояния задачи, настройки по умолчанию (`DEFAULT_CONFIG`), выбор моделей, запуск процессов.
  - `aiflow_store.py`, `aiflow_task.py` — состояние на диске: `.aiflow/` проекта, `task.json`, отчёты сессий, lock.
  - `aiflow_dispatcher.py` — проход очереди (tick): ведёт задачу по стадиям, будит сессии, ставит PR на ревью, зовёт человека.
  - `aiflow_service.py` — фоновая служба на пользователя: очереди всех проектов (`~/.aiflow/projects.json`) и общая панель.
  - `aiflow_prompts.py` — тексты запуска и пробуждения сессий.
  - `aiflow_tools.py` — обёртки над `claude` и `gh` (в тестах подменяются).
  - `review.py` — один раунд AI-ревью PR через opencode (`aiflow review --pr N`).
  - `aiflow_ui.py` + `ui.html` — локальная панель на 127.0.0.1; `aiflow_view.py` — данные для панели и `aiflow status`.
  - `aiflow_actions.py` — реестр действий над очередью (панель и команды сервера, origin `panel` / `remote:<user>`),
    очищенный снимок проектов для сервера.
  - `aiflow_node.py` — нода aiflow-server: ключ и подпись через `openssl`, `aiflow node join|status|leave`,
    потоки в службе (токен, снимки `PUT /node/v1/state`, команды долгим опросом); файлы в `~/.aiflow/node/`.
  - `aiflow_mcp.py` + `mcp_app.html` — MCP-сервер для чата Claude (только чтение); `aiflow_usage.py` — расход токенов.
  - `aiflow_serve.py` — долгие процессы задачи (dev-сервер и т. п.); `aiflow_events.py`, `aiflow_agentation.py` — внешние события в сессию.
  - `aiflow_tray.py`, `aiflow_pwa.py` — значок в трее Windows, панель как PWA.
  - Хуки: `prompt_hook.py`, `inbox_hook.py`, `search_guard.py`.
- `plugins/aiflow/bin/` — обёртки запуска (`aiflow`, `aiflow.cmd`, хуки).
- `plugins/aiflow/agents/` — агенты: orchestrator, planner, worker, session, explorer, researcher.
- `plugins/aiflow/skills/` — скиллы intake, discuss, resume, ui.
- `plugins/aiflow/prompts/` — промпты планировщика; `templates/` — файлы, которые раскладывает `aiflow init`, и промпты ревьюера.
- `plugins/aiflow/hooks/hooks.json`, `monitors/monitors.json` — регистрация хуков и мониторов плагина.
- `plugins/aiflow/protocol/` — контракт протокола нода ↔ сервер v1: JSON Schema, примеры, вектор подписи (проверяет `tests/test_protocol.py`).
- `docs/` — документация и скриншоты для README.

## Соглашения
- Тесты: `python -X utf8 -m unittest discover -s plugins/aiflow/tests`. `tests/helpers.py` даёт подделки
  `claude` и `gh`, временный проект и сдвиг времени; реальные Claude и GitHub тесты не вызывают: для тестов `claude`,
  `gh` и `opencode` скрыты (`REAL_TOOLS`), как на машине CI, — тест, которому нужен инструмент, подменяет его сам.
- Линт: `python -m ruff check plugins` (настройки в `ruff.toml`). CI (`.github/workflows/ci.yml`) гоняет
  линт и тесты на Windows и Linux.
- Интерфейс двуязычный (ru/en, `AIFLOW_LANG`): новые строки — через `L(ru, en)`; тесты по умолчанию на русском.
- Python 3.9+: только стандартная библиотека.
- Публичный репозиторий: никаких личных путей, логинов и почт в файлах и коммитах.

## Внешние зависимости
- `claude` (Claude Code CLI) — фоновые сессии задач. Без него и без `gh` проход очереди выполняет только
  команды очереди и падает с причиной (нода aiflow-server без Claude Code).
- `openssl` — ключ и подпись ноды aiflow-server (на Windows — тот, что поставляется с Git).
- `gh` — PR, метки, CI.
- `opencode` — модель ревьюера (`reviewer_model`).
