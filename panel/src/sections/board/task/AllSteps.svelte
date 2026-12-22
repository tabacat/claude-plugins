<script lang="ts">
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project, Task } from "../../../lib/types.ts";
  import { isEnded } from "../../../lib/tasks.ts";
  import { openedSession, openSession } from "../../console/index.ts";
  import { prState } from "../model/ci.ts";
  import { refOf } from "../model/deps.ts";
  import type { TaskLook } from "../model/look.ts";
  import { opensOtherStep, REVIEW, stepNumber, stepRows } from "../model/steps.ts";
  import Popup from "../Popup.svelte";
  import PopupButton from "../PopupButton.svelte";
  import { boardOf } from "../state.svelte.ts";

  /** "All steps" and its window: each step of the task with its time and sessions. */
  let { project, task, look, small = false }: { project: Project; task: Task; look: TaskLook; small?: boolean } = $props();
  const panel = getPanel();
  const board = boardOf(panel);

  const ref = $derived(refOf(project.key, task.id));
  const rows = $derived(stepRows(task, look, board.access));
  const opened = $derived(openedSession(panel, project.key, task.id));
  const elsewhere = $derived(opensOtherStep(task, opened, board.access));
  const number = $derived(isEnded(task) ? null : stepNumber(task));

  function open(session: string): void {
    board.closePopup();
    openSession(panel, project.key, task.id, session);
  }
</script>

{#if rows.length}
  <PopupButton kind="steps" of={ref} {elsewhere} {small} label={T("Все шаги", "All steps")}
    title={(elsewhere ? T("В консоли открыта сессия другого шага. ", "A session of another step is open in the console. ") : "") + T("Все шаги задачи и их сессии", "All steps of the task and their sessions")} />
  {#if board.isPopupOpen("steps", ref)}
    <Popup label={T(`Шаги задачи ${task.id}`, `Task steps ${task.id}`)} title={T("Шаги задачи", "Task steps") + (number ? ` · ${number.n}/${number.total}` : "")} focus="[data-session]:not(:disabled)">
      {#each rows as row (row.step)}
        <div class={["row", row.when, row.tone]}>
          <span class="mark" aria-hidden="true">{row.when === "past" ? "✓" : ""}</span>
          <span class="body">
            <span class="name" title={row.spent || undefined}>
              {row.name}{#if row.step === REVIEW && row.when === "past" && task.ci_checks}
                {const ci = $derived(prState(task))}
                <i class={ci.state} role="img" aria-label="CI: {ci.text}" title="CI: {ci.text}"></i>
              {/if}
            </span>
            {#if row.text}<span class="text">{row.text}</span>{/if}
          </span>
          {#if row.links.length}
            <span class="links">
              {#each row.links as link, index (index)}
                {const on = $derived(!!link.key && link.key === opened)}
                <button type="button" data-session class={{ on, live: link.live && !on }} disabled={!link.key} title={link.tip} onclick={() => open(link.key!)}>
                  {link.label}{on ? T(" · в консоли", " · in the console") : ""}
                </button>
              {/each}
            </span>
          {/if}
        </div>
      {/each}
    </Popup>
  {/if}
{/if}

<style>
  .row { display: flex; align-items: flex-start; gap: 10px; padding: 8px; border-radius: 8px; }
  /* The colours of the current step: the mark, and the fill, text and edge of the name with its description. */
  .current { align-items: center; padding-top: 4px; padding-bottom: 4px; --c: var(--ink); --f: var(--merged-fill); --t: var(--on-run); --s: color-mix(in srgb, var(--on-run) 82%, transparent); --e: inset 0 0 0 1px var(--merged-fill); }
  .run { --c: var(--run); --f: var(--run); --e: none; }
  .wait { --c: var(--wait-ring); --f: var(--wait-fill); --t: var(--wait-text); --s: var(--wait-text); --e: inset 0 0 0 1.5px var(--wait-ring); }
  .fail { --c: var(--fail-ring); --f: var(--fail-fill); --t: var(--fail-text); --s: var(--fail-text); --e: inset 0 0 0 1.5px var(--fail-ring); }
  .idle { --c: var(--faint); --f: var(--surface-2); --t: var(--ink-2); --s: var(--ink-2); --e: inset 0 0 0 1px var(--track); }
  .mark {
    flex: none; width: 18px; height: 18px; margin-top: 1px; border-radius: 50%; display: flex; align-items: center; justify-content: center;
    font-size: 11px; font-weight: 700; border: 1.5px solid var(--track);
  }
  .past .mark { border: 0; background: var(--step); color: var(--ink-2); }
  .current .mark { border: 0; background: var(--c); }
  .run .mark { animation: pulse 1.6s ease-out infinite; }
  @keyframes pulse { 0% { box-shadow: 0 0 0 0 color-mix(in srgb, var(--pulse) 45%, transparent); } 70% { box-shadow: 0 0 0 7px transparent; } 100% { box-shadow: 0 0 0 0 transparent; } }
  @media (prefers-reduced-motion: reduce) { .run .mark { animation: none; box-shadow: 0 0 0 5px color-mix(in srgb, var(--pulse) 18%, transparent); } }
  .body { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 1px; padding: 0 10px; }
  .current .body { padding: 8px 10px; border-radius: 8px; background: var(--f); box-shadow: var(--e); }
  .name { font-size: 13px; font-weight: 500; color: var(--ahead); }
  .past .name { color: var(--ink-2); }
  .current .name { font-weight: 650; color: var(--t); }
  .text { font-size: 11.5px; color: var(--faint); overflow-wrap: anywhere; }
  .current .text { color: var(--s); }
  .links { display: flex; gap: 4px; flex-wrap: wrap; justify-content: flex-end; max-width: 220px; }
  button {
    display: inline-flex; align-items: center; height: 24px; padding: 0 8px; border-radius: 6px; border: 1px solid var(--line-strong); background: var(--surface);
    color: var(--ink); font: inherit; font-size: 11.5px; font-weight: 500; line-height: 1; white-space: nowrap; cursor: pointer;
  }
  button:hover:not(:disabled) { background: var(--surface-2); border-color: var(--ctl-hover); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  .live { background: var(--live-bg); color: var(--run); border-color: var(--live-line); }
  .on, .on:hover:not(:disabled) { background: var(--run); color: var(--on-run); border-color: var(--run); }
  button:disabled { cursor: default; }
  i { display: inline-block; vertical-align: middle; margin-left: 6px; width: 7px; height: 7px; border-radius: 50%; background: var(--hook-wait); }
  i.ok { background: var(--hook-ok); }
  i.fail { background: var(--hook-fail); }
  i.run { background: var(--hook-run); }
</style>
