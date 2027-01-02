<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import Chip from "../../../kit/Chip.svelte";
  import { tip } from "../../../kit/tip.ts";
  import { number, rowMoney, tokens } from "../../../lib/format.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { isClosed } from "../../../lib/tasks.ts";
  import type { Project, Task } from "../../../lib/types.ts";
  import { openedSession, openSession } from "../../console/index.ts";
  import { refOf } from "../model/deps.ts";
  import { depsOf } from "../model/live.ts";
  import { lookOf } from "../model/look.ts";
  import { cyclesTip, cyclesTotal, headSession, stepNames, stepNumber } from "../model/steps.ts";
  import { autoApproveTip } from "../model/tasks.ts";
  import { boardOf } from "../state.svelte.ts";
  import AllSteps from "./AllSteps.svelte";
  import PrChip from "./PrChip.svelte";
  import ServeChips from "./ServeChips.svelte";
  import StepBrick from "./StepBrick.svelte";
  import TaskDates from "./TaskDates.svelte";
  import TaskHead from "./TaskHead.svelte";
  import TaskMenu from "./TaskMenu.svelte";

  /** One task of the board. `round`: it stands in the row of its goal, so the chip names the round and not the goal. */
  let { project, task, round = "" }: { project: Project; task: Task; round?: string } = $props();
  const panel = getPanel();
  const { store } = panel;
  const board = boardOf(panel);

  const deps = $derived(depsOf(store.state));
  const ref = $derived(refOf(project.key, task.id));
  const look = $derived(lookOf(deps, project, task));
  const working = $derived(look.kind === "run" && task.session?.state === "working");
  const session = $derived(headSession(task, board.accessOf(project)));
  /** An open task without a session opens the console too: the session appears there when it starts. */
  const opens = $derived(board.accessOf(project).sessions && (!!session || !!task.session?.id || (!isClosed(task) && task.state !== "answered")));
  const step = $derived(stepNumber(task));
  const held = $derived(deps.held(ref));
  const goal = $derived(round || (task.goal ? T(`цель ${task.goal} · круг ${task.goal_round || 1}`, `goal ${task.goal} · round ${task.goal_round || 1}`) : ""));
  /** The server has no names of plugins, and a removed plugin has none either: its id then. */
  const plugin = $derived(task.queued_by && (store.state?.app_plugins?.find(({ id }) => id === task.queued_by)?.name ?? task.queued_by));
  const cycles = $derived(cyclesTotal(task));
  const headTip = $derived((task.session_now ? T(`Открыть консоль: ${task.session_now.label}`, `Open the console: ${task.session_now.label}`) : T("Открыть консоль сессии", "Open the session console")) + " (Enter)");
</script>

<div class={["row", board.emphasis(ref), { hover: board.hovered === ref, raised: board.isPopupOpen("steps", ref) }]} data-row={ref}>
  <div class="line">
    <div class="lead">
      <span class={["dot", look.dot, { working }]}></span>
      <TaskHead id={task.id} title={task.title} tip={headTip} opened={!!openedSession(panel, project.key, task.id)}
        onopen={opens ? () => openSession(panel, project.key, task.id, session?.key) : null} />
    </div>
    <div class="right">
      <ServeChips {task} />
      {#if task.kind === "agent" && board.accessOf(project).results}
        <Button size="s" aria-label={T(`Результат: ${task.title}`, `Result: ${task.title}`)} onclick={() => (board.dialog = { kind: "result", project: project.key, task: task.id })}>{T("Результат", "Result")}</Button>
      {:else}
        <PrChip {task} />
      {/if}
      <TaskMenu {project} {task} />
    </div>
  </div>
  <div class="info">
    <span class={["word", look.tone]} {@attach tip(() => task.label)}>{look.word}</span>
    {#if step}
      <span class="step" {@attach tip(() => T(`Шаг ${step?.n} из ${step?.total}: `, `Step ${step?.n} of ${step?.total}: `) + stepNames()[task.stage])}>{step.n}/{step.total}</span>
    {/if}
    {#if goal}<Chip kind="goal">{goal}</Chip>{/if}
    {#if plugin}<Chip>{T(`плагин: ${plugin}`, `plugin: ${plugin}`)}</Chip>{/if}
    {#if task.auto_approve}<Chip kind="pill" {@attach tip(autoApproveTip)}>{T("автоодобрение", "auto-approval")}</Chip>{/if}
    {#if held.length}
      <Chip kind="holds" on={board.highlight === ref} onclick={() => board.toggleHighlight(ref, ref)}
        {@attach tip(() => T("Ждут эту задачу: ", "Waiting for this task: ") + held.map((one) => one.task.id).join(", "))}>{T(`держит ${held.length}`, `holds ${held.length}`)}</Chip>
    {/if}
    <TaskDates {task} />
    {#if task.tokens}
      <span class="spent" {@attach tip(() => (cycles ? T(`Всего циклов: ${number(cycles)}. `, `Total cycles: ${number(cycles)}. `) + cyclesTip(task) : ""))}>
        {tokens(task.tokens)}{T(" токенов", " tokens")}{task.cost ? ` · ${rowMoney(task.cost)}` : ""}
      </span>
    {/if}
  </div>
  <div class="work">
    <div class="bricks"><StepBrick {project} {task} {look} /><AllSteps {project} {task} {look} /></div>
  </div>
  {#if task.answer}<div class="answer" title={task.answer}>{task.answer}</div>{/if}
</div>

<style>
  .row { display: flex; flex-direction: column; gap: 9px; padding: 12px 16px 14px; border-top: 1px solid var(--line); transition: opacity .15s, background .15s; }
  .row:first-child { border-top: 0; border-radius: 12px 12px 0 0; }
  .row:last-child { border-radius: 0 0 12px 12px; }
  .row:only-child { border-radius: 12px; }
  .dim { opacity: .32; }
  .focus, .hover { background: var(--focus-bg); }
  /* The open window of the row stands over the dots and cards of the next ones. */
  .raised { position: relative; z-index: 13; }
  /* A long title gets shorter, the PR and the menu keep their place; they go down only when less than the basis of the title is left. */
  .line { display: flex; align-items: center; gap: 6px 10px; flex-wrap: wrap; min-height: 28px; }
  .lead { display: flex; align-items: center; gap: 10px; flex: 1 1 220px; min-width: 0; }
  .info { display: flex; align-items: baseline; gap: 4px 10px; flex-wrap: wrap; margin-top: -7px; padding-left: 22px; }
  .dot { width: 10px; height: 10px; border-radius: 50%; flex: none; background: var(--w-idle); }
  .dot.moving { background: var(--run); }
  .dot.waiting { background: var(--w-wait); }
  .dot.fail { background: var(--fail-ring); }
  .dot.ok { background: var(--w-done); }
  .dot.merged { background: var(--w-merged); }
  .dot.cancelled { background: var(--surface); box-shadow: inset 0 0 0 2px var(--fail-ring); }
  .dot.blocked { background: var(--surface); box-shadow: inset 0 0 0 2px var(--w-idle); }
  .working { animation: pulse 1.6s ease-out infinite; }
  @keyframes pulse { 0% { box-shadow: 0 0 0 0 color-mix(in srgb, var(--pulse) 45%, transparent); } 70% { box-shadow: 0 0 0 7px transparent; } 100% { box-shadow: 0 0 0 0 transparent; } }
  @media (prefers-reduced-motion: reduce) { .working { animation: none; box-shadow: 0 0 0 5px color-mix(in srgb, var(--pulse) 18%, transparent); } }
  .word { font-size: 12.5px; font-weight: 500; color: var(--w-idle); white-space: nowrap; }
  .word.moving { color: var(--w-run); }
  .word.waiting { color: var(--w-wait); }
  .word.fail { color: var(--w-fail); }
  .word.ok { color: var(--w-done); }
  .word.merged { color: var(--w-merged); }
  .step { font-size: 11.5px; color: var(--faint); white-space: nowrap; font-variant-numeric: tabular-nums; margin-left: -6px; }
  .right { margin-left: auto; display: flex; align-items: center; gap: 6px 12px; flex-wrap: wrap; justify-content: flex-end; }
  .spent { font-size: 11.5px; color: var(--muted); white-space: nowrap; font-variant-numeric: tabular-nums; }
  .work { position: relative; padding-left: 20px; --popup-left: 20px; --popup-right: 0; }
  .bricks { display: flex; align-items: stretch; gap: 4px; flex-wrap: wrap; min-width: 0; }
  /* The card whose session a click on the head opens. */
  .row:has(:global(button[data-head]:hover), :global(button[data-head]:focus-visible)) :global(.brick.preview) { outline: 2px dashed var(--run); outline-offset: 2px; }
  .answer {
    padding-left: 20px; font-size: 12.5px; color: var(--muted); display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2; line-clamp: 2;
    overflow: hidden; overflow-wrap: anywhere;
  }
  @container board (max-width: 640px) {
    .row { padding: 10px 12px 12px; gap: 6px; }
    .line { position: relative; gap: 4px 8px; min-height: 0; }
    .lead { flex: 1 1 100%; align-items: flex-start; gap: 8px; }
    .dot { margin-top: 5px; }
    .right { margin-left: 0; justify-content: flex-start; gap: 4px 8px; }
    .right > :global(.wrap) { position: absolute; top: -4px; right: -4px; }
    .info { margin-top: 0; padding-left: 0; gap: 4px 8px; align-items: center; }
    .work { padding-left: 0; --popup-left: 0; --popup-right: 0; }
    .bricks { flex-direction: column; gap: 5px; }
    .answer { padding-left: 0; }
  }
  /* The menu stands in the line of the id, the links under the title. */
  :global([data-phone]) .row { padding: 12px; }
  :global([data-phone]) .line { position: relative; row-gap: 0; }
  :global([data-phone]) .lead { flex-basis: 100%; align-items: flex-start; }
  :global([data-phone]) .dot { margin-top: 5px; }
  :global([data-phone]) .right { margin-left: 20px; justify-content: flex-start; gap: 0 8px; }
  :global([data-phone]) .right :global(.chip) { margin: 6px 0; }
  :global([data-phone]) .right > :global(.wrap) { position: absolute; top: -7px; right: -8px; }
  :global([data-phone]) .info { margin-top: -5px; padding-left: 20px; }
  :global([data-phone]) .work { padding-left: 0; --popup-left: 0; }
</style>
