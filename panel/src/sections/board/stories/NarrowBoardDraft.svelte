<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import Chip from "../../../kit/Chip.svelte";
  import Icon from "../../../kit/Icon.svelte";
  import { T } from "../../../lib/lang.svelte.ts";

  interface Props {
    mode?: "board" | "steps" | "empty" | "loading" | "error";
    width?: number;
  }

  let { mode = "board", width = 384 }: Props = $props();
  let lastAction = $state("");
</script>

<div class="frame" style:width="{width}px">
  {#if mode === "steps"}
    <div class="steps">
      <div class="group-title">{T("Ждут вас · 2", "Waiting for you · 2")}</div>

      <!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
      <div class="scard wait opens" onclick={(e) => { if (!(e.target as Element).closest("button, a")) lastAction = T("Открыт чат: narrow-task-panel-ui", "Opened chat: narrow-task-panel-ui"); }}>
        <div class="sline">
          <i class="sdot"></i>
          <button type="button" class="sid" title={T("Открыть чат задачи", "Open task chat")} onclick={() => (lastAction = T("Открыт чат: narrow-task-panel-ui", "Opened chat: narrow-task-panel-ui"))}>narrow-task-panel-ui</button>
          <span class="sproject">· claude-plugins</span>
          <span class="saside">
            <a class="pr-link" href="#pr" onclick={(e) => { e.preventDefault(); lastAction = "PR #415"; }}>PR #415</a>
            <span>2/5</span>
            <button type="button" class="goto" title={T("Показать задачу на доске", "Show the task on the board")} aria-label={T("Показать задачу на доске", "Show the task on the board")} onclick={() => (lastAction = T("Переход на доску: narrow-task-panel-ui", "Jump to board: narrow-task-panel-ui"))}>
              <Icon name="board" size={13} />
            </button>
          </span>
        </div>
        <div class="stitle">{T("Открытие чата по клику на шаг и вёрстка узкой панели задач", "Open chat on step click and narrow task panel layout")}</div>
        <div class="sstep">
          <span class="sname">{T("План готов", "Plan ready")}</span>
          <span class="swhen">{T("3 мин", "3m")}</span>
        </div>
        <div class="snote">{T("План готов к одобрению в PR #415. Проверьте черновик в Storybook.", "Plan is ready for approval in PR #415. Review the Storybook draft.")}</div>
        <div class="sfoot">
          <Button size="s" variant="primary" onclick={() => (lastAction = T("Одобрено", "Approved"))}>{T("Одобрить план", "Approve plan")}</Button>
          <Button size="s" variant="danger" onclick={() => (lastAction = T("Снято", "Cancelled"))}>{T("Снять", "Cancel")}</Button>
        </div>
      </div>

      <!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
      <div class="scard goal opens" onclick={(e) => { if (!(e.target as Element).closest("button, a")) lastAction = T("Открыт чат цели: ui-refresh", "Opened goal chat: ui-refresh"); }}>
        <div class="sline">
          <i class="sdot"></i>
          <button type="button" class="sid" title={T("Открыть чат цели", "Open goal chat")} onclick={() => (lastAction = T("Открыт чат цели: ui-refresh", "Opened goal chat: ui-refresh"))}>ui-refresh</button>
          <span class="saside">
            <span>{T("сделано", "done")} 2/4</span>
            <button type="button" class="goto" title={T("Показать цель на доске", "Show the goal on the board")} aria-label={T("Показать цель на доске", "Show the goal on the board")} onclick={() => (lastAction = T("Переход к цели на доске: ui-refresh", "Jump to goal on board: ui-refresh"))}>
              <Icon name="board" size={13} />
            </button>
          </span>
        </div>
        <div class="stitle">{T("Обновить компактный интерфейс панели", "Refresh compact panel UI")}</div>
        <div class="sstep">
          <span class="sname">{T("Цель ждёт ответа", "Goal waiting for answer")}</span>
          <span class="swhen">{T("12 мин", "12m")}</span>
        </div>
        <div class="sfoot">
          <Button size="s" variant="primary" onclick={() => (lastAction = T("Ответ в чате цели", "Answer in goal chat"))}>{T("Ответить", "Answer")}</Button>
        </div>
      </div>

      <div class="group-title">{T("В работе · 1", "In progress · 1")}</div>
      <!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
      <div class="scard run opens" onclick={(e) => { if (!(e.target as Element).closest("button, a")) lastAction = T("Открыт чат: fix-dock-resize", "Opened chat: fix-dock-resize"); }}>
        <div class="sline">
          <i class="sdot"></i>
          <button type="button" class="sid" onclick={() => (lastAction = T("Открыт чат: fix-dock-resize", "Opened chat: fix-dock-resize"))}>fix-dock-resize</button>
          <span class="saside">
            <span>3/5</span>
            <button type="button" class="goto" title={T("Показать задачу на доске", "Show the task on the board")} aria-label={T("Показать задачу на доске", "Show the task on the board")} onclick={() => (lastAction = T("Переход на доску: fix-dock-resize", "Jump to board: fix-dock-resize"))}>
              <Icon name="board" size={13} />
            </button>
          </span>
        </div>
        <div class="stitle">{T("Сохранять ширину панелей при переключении вкладок", "Persist panel widths when switching tabs")}</div>
        <div class="sstep">
          <span class="sname">{T("Исполнение", "Working")}</span>
          <span class="swhen">{T("5 мин", "5m")}</span>
        </div>
      </div>

      {#if lastAction}
        <div class="toast-note">{lastAction}</div>
      {/if}
    </div>
  {:else}
    <div class="board">
      {#if mode === "loading"}
        <div class="project">
          <div class="header">
            <div class="h-top"><span class="skel skel-h"></span></div>
            <div class="h-meta"><span class="skel skel-s"></span></div>
          </div>
          <div class="rows">
            {#each [1, 2, 3] as i (i)}
              <div class="row">
                <div class="skel skel-id"></div>
                <div class="skel skel-title"></div>
                <div class="skel skel-brick"></div>
              </div>
            {/each}
          </div>
        </div>
      {:else if mode === "error"}
        <section class="project">
          <div class="header">
            <div class="h-top">
              <h2>claude-plugins</h2>
            </div>
            <span class="alert fail"><Icon name="warn" size={14} />{T("Не удалось прочитать статус репозитория: git fetch завершился с ошибкой", "Failed to read repository status: git fetch exited with error")}</span>
            <div class="buttons">
              <Button size="s" variant="danger">{T("Убрать", "Remove")}</Button>
            </div>
          </div>
        </section>

        <section class="project">
          <div class="header">
            <div class="h-top">
              <h2>
                <Button variant="icon" class="fold" aria-expanded={true}><Icon name="chevron" size={12} /></Button>
                <span>panel-app</span>
              </h2>
              <Chip kind="dep-fail">{T("ошибка сборки", "build failed")}</Chip>
            </div>
          </div>
          <div class="rows">
            <div class="row">
              <div class="line">
                <div class="lead">
                  <span class="dot fail"></span>
                  <button type="button" class="head-btn">
                    <span class="id">broken-build-fix</span>
                    <span class="title">{T("Исправить падение проверки типов в узком макете", "Fix type check failure in narrow layout")}</span>
                  </button>
                </div>
                <div class="right">
                  <span class="menu-btn"><Icon name="more" size={16} /></span>
                </div>
              </div>
              <div class="info">
                <span class="word fail">{T("Ошибка", "Failed")}</span>
                <span class="step">3/5</span>
                <span class="pr-pill">PR #412</span>
                <span class="dates" title={T("Создана 10:15; обновлена 10:42", "Created 10:15; updated 10:42")}>
                  <span class="created">{T("создана 10:15 · ", "created 10:15 · ")}</span>{T("обновлена 10:42", "updated 10:42")}
                </span>
                <span class="spent">18k · $0.09</span>
              </div>
              <div class="work">
                <div class="bricks">
                  <div class="brick wide fail">
                    <div class="bhead"><span class="bname">{T("Исполнение", "Working")}</span><span class="bwhen">10:42</span><span class="bmodel">sonnet</span></div>
                    <div class="bnote">{T("Команда npm run check завершилась с 2 ошибками типов.", "npm run check exited with 2 type errors.")}</div>
                    <div class="bbuttons"><Button size="s" variant="primary">{T("Повторить", "Retry")}</Button></div>
                  </div>
                  <button type="button" class="all-steps"><span>{T("Все шаги", "All steps")}</span><Icon name="chevron" size={11} /></button>
                </div>
              </div>
            </div>
          </div>
        </section>
      {:else if mode === "empty"}
        <section class="project">
          <div class="header">
            <div class="h-top">
              <h2>
                <Button variant="icon" class="fold" disabled><Icon name="chevron" size={12} /></Button>
                <span>claude-plugins</span>
                <Button variant="icon"><Icon name="folder" /></Button>
                <Button variant="icon"><Icon name="gear" /></Button>
              </h2>
              <Chip>{T("очередь готова", "queue ready")}</Chip>
            </div>
            <div class="h-meta">
              <span class="base">{T("база", "base")} <b>master</b> · {T("до 3 сессий", "up to 3 sessions")}</span>
            </div>
            <div class="buttons">
              <Button size="s" variant="primary">{T("Дать задачу", "Give a task")}</Button>
              <Button size="s">{T("Пауза очереди", "Pause queue")}</Button>
            </div>
          </div>
          <div class="rows">
            <div class="empty">{T("Задач нет. Нажмите «Дать задачу» и напишите в открывшемся чате, что сделать.", "No tasks. Press “Give a task” and write in the chat that opens what to do.")}</div>
          </div>
        </section>
      {:else}
        <section class="project">
          <div class="header">
            <div class="h-top">
              <h2>
                <Button variant="icon" class="fold" aria-expanded={true}><Icon name="chevron" size={12} /></Button>
                <span>claude-plugins</span>
                <Button variant="icon"><Icon name="folder" /></Button>
                <Button variant="icon"><Icon name="gear" /></Button>
              </h2>
              <Chip kind="queue-on">{T("идёт работа", "running")}</Chip>
            </div>
            <div class="h-meta">
              <span class="base">{T("база", "base")} <b>master</b> <Chip kind="pill">CI ✓</Chip> · {T("до 3 сессий", "up to 3 sessions")}</span>
            </div>
            <div class="buttons">
              <Button size="s" variant="primary">{T("Дать задачу", "Give a task")}</Button>
              <Button size="s">{T("Пауза очереди", "Pause queue")}</Button>
              <Button size="s" variant="danger">{T("Убрать", "Remove")}</Button>
            </div>
            <div class="folders">
              <span class="folder"><b>panel</b><span>{T("чтение и запись", "read & write")}</span></span>
            </div>
          </div>

          <div class="rows">
            <!-- Working task -->
            <div class="row">
              <div class="line">
                <div class="lead">
                  <span class="dot moving working"></span>
                  <button type="button" class="head-btn">
                    <span class="id">narrow-task-panel-ui</span>
                    <span class="title">{T("Открытие чата по клику на шаг и вёрстка узкой панели задач", "Open chat on step click and optimize narrow task panel UI")}</span>
                  </button>
                </div>
                <div class="right">
                  <span class="pr-pill">PR #415</span>
                  <span class="menu-btn"><Icon name="more" size={16} /></span>
                </div>
              </div>
              <div class="info">
                <span class="word moving">{T("В работе", "Working")}</span>
                <span class="step">2/5</span>
                <Chip kind="pill">{T("автоодобрение", "auto-approval")}</Chip>
                <span class="dates" title={T("Создана 12:10; обновлена 12:45; работа в 12:46", "Created 12:10; updated 12:45; active at 12:46")}>
                  <span class="created">{T("создана 12:10 · ", "created 12:10 · ")}</span>{T("обновлена 12:45", "updated 12:45")}
                </span>
                <span class="spent">42k · $0.18</span>
              </div>
              <div class="work">
                <div class="bricks">
                  <div class="brick wide run">
                    <div class="bhead"><span class="bname">{T("Исполнение", "Working")}</span><span class="bwhen">5m</span><span class="bmodel">gemini-neon</span></div>
                    <div class="bnote">{T("Обновляет вёрстку карточек задач с @container board и тесты.", "Updating task card layout with @container board and tests.")}</div>
                  </div>
                  <button type="button" class="all-steps"><span>{T("Все шаги", "All steps")}</span><Icon name="chevron" size={11} /></button>
                </div>
              </div>
            </div>

            <!-- Waiting task -->
            <div class="row">
              <div class="line">
                <div class="lead">
                  <span class="dot waiting"></span>
                  <button type="button" class="head-btn">
                    <span class="id">hub-push-retries</span>
                    <span class="title">{T("Повторная отправка Web Push уведомлений при временных сбоях сети", "Retry Web Push notifications on transient network failures")}</span>
                  </button>
                </div>
                <div class="right">
                  <span class="pr-pill">PR #410</span>
                  <span class="menu-btn"><Icon name="more" size={16} /></span>
                </div>
              </div>
              <div class="info">
                <span class="word waiting">{T("Ждёт вас", "Waiting")}</span>
                <span class="step">1/5</span>
                <Chip kind="holds">{T("держит 2", "holds 2")}</Chip>
                <span class="dates" title={T("Создана 11:05; обновлена 12:30", "Created 11:05; updated 12:30")}>
                  <span class="created">{T("создана 11:05 · ", "created 11:05 · ")}</span>{T("обновлена 12:30", "updated 12:30")}
                </span>
                <span class="spent">19k · $0.08</span>
              </div>
              <div class="work">
                <div class="bricks">
                  <div class="brick wide wait">
                    <div class="bhead"><span class="bname">{T("План готов", "Plan ready")}</span><span class="bwhen">15m</span><span class="bmodel">opus</span></div>
                    <div class="bnote">{T("План ждёт одобрения в PR #410. Предложена экспоненциальная задержка до 3 попыток.", "Plan awaits approval in PR #410. Proposes exponential backoff up to 3 attempts.")}</div>
                    <div class="bbuttons">
                      <Button size="s" variant="primary">{T("Одобрить план", "Approve plan")}</Button>
                      <Button size="s">{T("Открыть чат", "Open chat")}</Button>
                    </div>
                  </div>
                  <button type="button" class="all-steps"><span>{T("Все шаги", "All steps")}</span><Icon name="chevron" size={11} /></button>
                </div>
              </div>
            </div>

            <!-- Goal row with nested round -->
            <div class="row goal-row">
              <div class="line">
                <div class="lead">
                  <button type="button" class="gtoggle" aria-expanded={true}><Icon name="chevron" size={12} /></button>
                  <button type="button" class="head-btn">
                    <span class="id strong">ui-refresh</span>
                    <span class="title">{T("Обновить компактный интерфейс панели", "Refresh compact panel UI")}</span>
                  </button>
                </div>
                <div class="right">
                  <span class="menu-btn"><Icon name="more" size={16} /></span>
                </div>
              </div>
              <div class="info">
                <span class="word goal-w">{T("Цель в работе", "Goal running")}</span>
                <Chip kind="goal">{T("круг 2 · 2/4", "round 2 · 2/4")}</Chip>
                <span class="dates">{T("обновлена 12:40", "updated 12:40")}</span>
              </div>
              <div class="work">
                <div class="bricks">
                  <div class="brick wide goal-brick">
                    <div class="bhead"><span class="bname">{T("Координация круга 2", "Coordinating round 2")}</span><span class="bwhen">8m</span></div>
                    <div class="bnote">{T("Ждёт завершения двух задач вёрстки перед финальной проверкой.", "Waiting for two layout tasks to finish before final check.")}</div>
                  </div>
                  <button type="button" class="all-steps"><span>{T("Журнал кругов", "Round log")}</span><Icon name="chevron" size={11} /></button>
                </div>
              </div>
              <div class="rounds">
                <div class="round-head">
                  <Icon name="chevron" size={10} />
                  <b>{T("Круг 1", "Round 1")}</b>
                  <span class="rsummary">{T("Базовые токены и отступы доков", "Base tokens and dock spacing")}</span>
                  <span class="rresult">{T("2 готово", "2 done")}</span>
                </div>
                <div class="round-body">
                  <div class="past">
                    <span class="dot merged"></span>
                    <span class="pid">dock-container-tokens</span>
                    <span class="ptitle">{T("Добавить контейнерные единицы для боковых панелей", "Add container query tokens for side panels")}</span>
                    <span class="pend">
                      <span class="pwhen">11:20</span>
                      <span class="pr-pill">PR #404</span>
                    </span>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </section>
      {/if}
    </div>
  {/if}
</div>

<style>
  .frame {
    max-width: 100%;
    background: var(--bg);
    border: 1px solid var(--line);
    border-radius: 10px;
    overflow: hidden;
  }

  /* ---- Board container ---- */
  .board {
    container: board / inline-size;
    min-width: 0;
    padding: 12px 16px 24px;
  }
  .project { display: flex; flex-direction: column; gap: 8px; margin-bottom: 16px; }
  .project:last-child { margin-bottom: 0; }
  .header { display: flex; align-items: center; gap: 6px 10px; flex-wrap: wrap; padding: 2px 0; }
  .h-top { display: flex; align-items: center; gap: 6px 8px; flex-wrap: wrap; min-width: 0; }
  .h-meta { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
  h2 { font-size: 18px; font-weight: 700; margin: 0; display: flex; align-items: center; gap: 4px; min-width: 0; }
  h2 :global(.fold[aria-expanded="true"] svg) { transform: rotate(90deg); }
  .base { font-size: 12.5px; color: var(--muted); display: inline-flex; align-items: center; gap: 5px; flex-wrap: wrap; }
  b { color: var(--ink); font-weight: 600; }
  .buttons { margin-left: auto; display: flex; gap: 6px; flex-wrap: wrap; }
  .alert { display: inline-flex; align-items: center; gap: 6px; font-size: 12.5px; color: var(--fail-text); }
  .folders { flex-basis: 100%; display: flex; gap: 6px; flex-wrap: wrap; padding-left: 30px; }
  .folder { display: inline-flex; align-items: center; gap: 6px; min-height: 24px; padding: 2px 10px; border-radius: 12px; background: var(--surface); border: 1px solid var(--line); font-size: 11.5px; color: var(--muted); }

  .rows { background: var(--surface); border-radius: 12px; display: flex; flex-direction: column; box-shadow: inset 0 0 0 1px var(--line); }
  .empty { padding: 24px 16px; text-align: center; font-size: 13px; color: var(--muted); }
  .row { display: flex; flex-direction: column; gap: 8px; padding: 12px 16px 14px; border-top: 1px solid var(--line); }
  .row:first-child { border-top: 0; border-radius: 12px 12px 0 0; }
  .row:last-child { border-radius: 0 0 12px 12px; }
  .goal-row { background: var(--goal-wrap); box-shadow: inset 0 0 0 1.5px var(--goal-line); }

  .line { display: flex; align-items: center; gap: 6px 10px; flex-wrap: wrap; min-height: 28px; }
  .lead { display: flex; align-items: center; gap: 10px; flex: 1 1 220px; min-width: 0; }
  .dot { width: 10px; height: 10px; border-radius: 50%; flex: none; background: var(--w-idle); }
  .dot.moving { background: var(--run); }
  .dot.waiting { background: var(--w-wait); }
  .dot.fail { background: var(--fail-ring); }
  .dot.merged { background: var(--w-merged); }
  .working { box-shadow: 0 0 0 4px color-mix(in srgb, var(--run) 18%, transparent); }

  .head-btn {
    display: inline-flex; align-items: center; gap: 8px; min-width: 0; max-width: 100%; padding: 2px 4px; margin: -2px -4px;
    border: 0; border-radius: 6px; background: transparent; color: inherit; font: inherit; text-align: left; cursor: pointer;
  }
  .head-btn:hover { background: var(--soft-hover); }
  .id { flex: none; font-size: 14px; font-weight: 600; color: var(--ink); white-space: nowrap; }
  .id.strong { font-weight: 650; }
  .title { font-size: 13px; color: var(--ink-2); min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }

  .right { margin-left: auto; display: flex; align-items: center; gap: 6px 10px; flex-wrap: wrap; }
  .pr-pill { font-size: 11.5px; font-weight: 500; color: var(--ink-2); background: var(--surface-2); padding: 2px 7px; border-radius: 6px; border: 1px solid var(--line); white-space: nowrap; }
  .menu-btn { display: inline-flex; align-items: center; justify-content: center; width: 26px; height: 26px; border-radius: 6px; color: var(--muted); cursor: pointer; }
  .menu-btn:hover { background: var(--soft-hover); color: var(--ink); }

  .info { display: flex; align-items: center; gap: 4px 8px; flex-wrap: wrap; margin-top: -4px; padding-left: 20px; }
  .word { font-size: 12px; font-weight: 600; white-space: nowrap; }
  .word.moving { color: var(--w-run); }
  .word.waiting { color: var(--w-wait); }
  .word.fail { color: var(--w-fail); }
  .word.goal-w { color: var(--goal-text); }
  .step { font-size: 11.5px; color: var(--faint); font-variant-numeric: tabular-nums; margin-left: -4px; }
  .dates { font-size: 11.5px; color: var(--faint); }
  .spent { font-size: 11.5px; color: var(--muted); font-variant-numeric: tabular-nums; }

  .work { padding-left: 20px; }
  .bricks { display: flex; align-items: stretch; gap: 6px; flex-wrap: wrap; min-width: 0; }
  .brick {
    display: flex; flex-direction: column; gap: 3px; flex: 1 1 380px; min-width: 0; padding: 8px 10px;
    border-radius: 8px; font-size: 12.5px; line-height: 1.35; background: var(--step); color: var(--ink-2);
  }
  .brick.run { background: var(--run); color: var(--on-run); }
  .brick.wait { background: var(--wait-fill); color: var(--wait-text); box-shadow: inset 0 0 0 1.5px var(--wait-ring); }
  .brick.fail { background: var(--fail-fill); color: var(--fail-text); box-shadow: inset 0 0 0 1.5px var(--fail-ring); }
  .brick.goal-brick { background: var(--goal-strong); color: var(--on-goal); }
  .bhead { display: flex; align-items: baseline; gap: 8px; flex-wrap: wrap; }
  .bname { font-weight: 600; }
  .bwhen, .bmodel { font-size: 11.5px; opacity: .85; }
  .bmodel { font-weight: 600; }
  .bnote { font-size: 12px; line-height: 1.4; display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 3; line-clamp: 3; overflow: hidden; }
  .bbuttons { display: flex; gap: 6px; flex-wrap: wrap; margin-top: 4px; }
  .all-steps {
    display: inline-flex; align-items: center; justify-content: center; gap: 6px; padding: 0 12px; min-height: 46px;
    border-radius: 8px; border: 1px solid var(--rule); background: var(--surface); color: var(--ink-2);
    font: inherit; font-size: 12px; font-weight: 500; cursor: pointer; white-space: nowrap;
  }
  .all-steps:hover { background: var(--surface-2); color: var(--ink); }

  .gtoggle { display: inline-flex; align-items: center; justify-content: center; width: 20px; height: 20px; border: 0; background: transparent; color: var(--goal-text); cursor: pointer; flex: none; }
  .gtoggle[aria-expanded="true"] :global(svg) { transform: rotate(90deg); }
  .rounds { display: flex; flex-direction: column; gap: 4px; margin-left: 26px; }
  .round-head { display: flex; align-items: center; gap: 6px; font-size: 12px; color: var(--ink-2); padding: 4px 6px; border-radius: 6px; background: var(--surface-2); }
  .rsummary { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: var(--muted); }
  .rresult { margin-left: auto; font-size: 11.5px; color: var(--faint); white-space: nowrap; }
  .round-body { padding: 4px 0 4px 20px; }
  .past { display: flex; align-items: center; gap: 8px; padding: 7px 10px; border-radius: 8px; background: var(--surface); border: 1px solid var(--line); font-size: 12.5px; }
  .pid { font-weight: 600; color: var(--ink); white-space: nowrap; }
  .ptitle { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; color: var(--muted); }
  .pend { margin-left: auto; display: inline-flex; align-items: center; gap: 6px; flex: none; }
  .pwhen { font-size: 11.5px; color: var(--faint); }

  /* ---- Narrow board (@container board max-width: 640px) ---- */
  @container board (max-width: 640px) {
    .board { padding: 10px 10px 20px; }
    .header { flex-direction: column; align-items: stretch; gap: 6px; }
    .h-top { justify-content: space-between; }
    h2 { font-size: 16px; }
    .buttons { margin-left: 0; }
    .folders { padding-left: 0; }

    .row { padding: 10px 12px 12px; gap: 6px; }
    .line { position: relative; flex-wrap: nowrap; align-items: flex-start; gap: 6px; min-height: 0; }
    .lead { flex: 1 1 auto; align-items: flex-start; gap: 8px; }
    .dot { margin-top: 5px; }
    .gtoggle { margin-top: 1px; }
    .head-btn { flex-direction: column; align-items: flex-start; gap: 2px; padding: 0; margin: 0; }
    .id { font-size: 13.5px; max-width: 100%; overflow: hidden; text-overflow: ellipsis; }
    .title {
      font-size: 12.5px; line-height: 1.35; white-space: normal; overflow-wrap: anywhere;
      display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; line-clamp: 2;
    }
    .right { flex: none; margin-left: 0; gap: 4px; align-items: flex-start; }

    .info { margin-top: 0; padding-left: 0; gap: 4px 8px; }
    .created { display: none; }

    .work { padding-left: 0; }
    .bricks { flex-direction: column; gap: 5px; }
    .brick { flex: 1 1 auto; }
    .all-steps { min-height: 28px; width: 100%; justify-content: space-between; padding: 0 10px; font-size: 11.5px; }

    .rounds { margin-left: 0; }
    .round-head { flex-wrap: wrap; row-gap: 2px; }
    .rsummary { order: 1; flex-basis: 100%; white-space: normal; }
    .round-body { padding: 4px 0 2px 8px; border-left: 2px solid var(--goal-line); }
    .past { flex-wrap: wrap; gap: 4px 8px; padding: 7px 9px; }
    .ptitle { flex-basis: 100%; white-space: normal; font-size: 12px; }
    .pend { margin-left: auto; }
  }

  /* ---- Loading skeletons ---- */
  .skel { display: block; border-radius: 6px; background: var(--surface-2); }
  .skel-h { width: 140px; height: 20px; }
  .skel-s { width: 210px; height: 14px; }
  .skel-id { width: 130px; height: 15px; }
  .skel-title { width: 88%; height: 14px; }
  .skel-brick { width: 100%; height: 52px; border-radius: 8px; }

  /* ---- Current steps card draft ---- */
  .steps { display: flex; flex-direction: column; gap: 8px; padding: 10px 12px 16px; }
  .group-title { font-size: 11.5px; font-weight: 600; color: var(--muted); text-transform: uppercase; letter-spacing: .03em; margin-top: 4px; }
  .scard {
    display: flex; flex-direction: column; gap: 4px; padding: 8px 10px 9px; border-radius: 8px;
    background: var(--surface); box-shadow: inset 0 0 0 1px var(--line); font-size: 13px; transition: box-shadow .12s, background .12s;
  }
  .scard.opens { cursor: pointer; }
  .scard.wait { background: var(--wait-soft); box-shadow: none; --name: var(--w-wait); --sdot: var(--wait-ring); }
  .scard.goal { background: var(--goal-soft); box-shadow: none; --name: var(--goal-text); --sdot: var(--goal-strong); }
  .scard.run { --name: var(--w-run); --sdot: var(--run); }
  .scard:hover { box-shadow: inset 0 0 0 1.5px var(--track); }
  .sline { display: flex; align-items: center; gap: 7px; min-width: 0; }
  .sdot { width: 9px; height: 9px; border-radius: 50%; flex: none; background: var(--sdot, var(--w-idle)); }
  .scard.run .sdot { box-shadow: 0 0 0 4px color-mix(in srgb, var(--run) 18%, transparent); }
  .sid { padding: 0; border: 0; background: transparent; font: inherit; font-weight: 600; color: var(--ink); cursor: pointer; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .scard:hover .sid { text-decoration: underline; text-underline-offset: 3px; }
  .sproject { font-size: 12px; color: var(--muted); min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .saside { margin-left: auto; display: inline-flex; align-items: center; gap: 6px; font-size: 11.5px; color: var(--faint); font-variant-numeric: tabular-nums; white-space: nowrap; flex: none; }
  .pr-link { color: var(--muted); text-decoration: none; }
  .pr-link:hover { color: var(--ink); text-decoration: underline; }
  .goto {
    display: inline-flex; align-items: center; justify-content: center; width: 22px; height: 22px; padding: 0; border: 0; border-radius: 5px;
    background: transparent; color: var(--muted); cursor: pointer; opacity: .5; transition: opacity .12s, background .12s, color .12s;
  }
  .scard:hover .goto, .goto:focus-visible { opacity: 1; }
  .goto:hover { background: var(--soft-hover); color: var(--ink); }
  .stitle { padding-left: 16px; font-size: 12.5px; line-height: 1.35; color: var(--ink-2); }
  .sstep { display: flex; align-items: baseline; gap: 8px; padding-left: 16px; }
  .sname { font-size: 12.5px; font-weight: 600; color: var(--name, var(--ink-2)); }
  .swhen { font-size: 11.5px; color: var(--faint); }
  .snote { padding-left: 16px; font-size: 12px; line-height: 1.4; color: var(--ink-2); }
  .sfoot { display: flex; gap: 6px; flex-wrap: wrap; padding-left: 16px; margin-top: 2px; }
  .toast-note { font-size: 12px; color: var(--run); background: var(--surface); border: 1px solid var(--line); border-radius: 6px; padding: 6px 10px; }
</style>
