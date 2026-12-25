<script lang="ts">
  import type { Attachment } from "svelte/attachments";
  import Button from "../../../kit/Button.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { isClosed } from "../../../lib/tasks.ts";
  import { openSession } from "../../console/index.ts";
  import CheckChip from "../ci/CheckChip.svelte";
  import Markdown from "../Markdown.svelte";
  import { prChip, scriptsChip } from "../model/ci.ts";
  import type { LiveTask } from "../model/live.ts";
  import { describe, limitLine, sessionErrorLine } from "../model/look.ts";
  import { AWAITING_REVIEW, REVIEW, stepNames, stepNumber, stepSince } from "../model/steps.ts";
  import { questionsOf, waitActions } from "../model/tasks.ts";
  import { boardOf } from "../state.svelte.ts";
  import BlockerChip from "../task/BlockerChip.svelte";
  import PrChip from "../task/PrChip.svelte";
  import ServeChips from "../task/ServeChips.svelte";
  import WaitButtons from "../task/WaitButtons.svelte";
  import StepCard from "./StepCard.svelte";
  import StepNote from "./StepNote.svelte";

  /** The current step of a task. When the task waits for the user, the card has the whole question and every button. */
  let { live, showProject }: { live: LiveTask; showProject: boolean } = $props();
  const panel = getPanel();
  const { actions } = panel;
  const board = boardOf(panel);

  const task = $derived(live.task);
  const project = $derived(live.project);
  const target = $derived({ project: project.key, id: task.id });
  const waits = $derived(live.group === "wait");
  const step = $derived(stepNumber(task));
  const checks = $derived([AWAITING_REVIEW, REVIEW].includes(task.stage) ? prChip(task) : null);
  const scripts = $derived(scriptsChip(task));
  const text = $derived(describe(task, live.look));
  const buttons = $derived(waits ? waitActions(task, board.access) : []);
  const main = $derived(buttons.filter((one) => one !== "open"));
  const questions = $derived(questionsOf(task));
  const limit = $derived(limitLine(task));
  const paused = $derived(!!task.hold && !isClosed(task));
  const busy = $derived(actions.isBusy(project.key, task.id));
  const expanded = $derived(board.expanded.has(live.ref));

  let clipped = $state(false);
  /** "Show in full" is there only when something is cut off. The content is watched, not the box: the box does not grow. */
  const measure: Attachment<HTMLElement> = (content) => {
    const observer = new ResizeObserver(() => {
      const box = content.parentElement!;
      if (!expanded) clipped = box.scrollHeight > box.clientHeight + 1;
    });
    observer.observe(content);
    return () => observer.disconnect();
  };
</script>

<StepCard {live} {showProject} name={stepNames()[task.stage] ?? ""} when={stepSince(task)} tip={T("Показать задачу на доске", "Show the task on the board")}
  onopen={board.access.sessions && task.session?.id ? () => openSession(panel, project.key, task.id) : undefined}
  openTip={T("Открыть сессию задачи в консоли", "Open the session of the task in the console")}>
  {#snippet aside()}
    {#if checks}<CheckChip view={checks} target={{ kind: "pr", project: project.key, task: task.id }} />{/if}
    {#if step}<span title={T(`Шаг ${step.n} из ${step.total}`, `Step ${step.n} of ${step.total}`)}>{step.n}/{step.total}</span>{/if}
  {/snippet}
  {#if waits}
    <div class="text">
      <div class={["box", { expanded, clipped }]}>
        <div {@attach measure}>
          {#if task.needs && task.session_error}<div>{sessionErrorLine(task)}</div>{/if}
          <Markdown text={task.needs || text} />
          <div class="faint">· {task.title}</div>
          {#if questions.length}<ol>{#each questions as question, index (index)}<li><Markdown text={question} /></li>{/each}</ol>{/if}
          {#if task.action}<div class="todo"><b>{T("Что сделать:", "What to do:")}</b><Markdown text={task.action} /></div>{/if}
          {#if limit}<div>{limit}</div>{/if}
        </div>
      </div>
      {#if clipped || expanded}
        <Button variant="quiet" size="s" class="more" aria-expanded={expanded} onclick={() => board.toggleCard(live.ref)}>
          {expanded ? T("Свернуть", "Collapse") : T("Показать полностью", "Show in full")}
        </Button>
      {/if}
      {#if busy}<div class="faint">{T("Принято, ждёт прохода очереди…", "Accepted, waiting for the queue pass…")}</div>{/if}
    </div>
  {:else}
    <StepNote {text} />
  {/if}
  {#snippet foot()}
    {#if scripts}<CheckChip view={scripts} target={{ kind: "scripts", project: project.key, task: task.id }} />{/if}
    {#if waits}
      <WaitButtons {project} {task} show={main} />
      {#if task.pr_url}<PrChip {task} />{/if}
      <ServeChips {task} />
      {#if main.length < buttons.length}<WaitButtons {project} {task} show={["open"]} />{/if}
    {:else}
      {#each live.look.blockers as blocker, index (index)}<BlockerChip {blocker} from={live.ref} />{/each}
    {/if}
    {#if paused}
      <Button size="s" variant={main.some((one) => one !== "paths") ? "secondary" : "primary"} disabled={busy} onclick={() => actions.act({ action: "unhold", ...target })}>{T("Продолжить", "Resume")}</Button>
    {/if}
    {#if waits}
      <Button size="s" variant="danger" disabled={busy} onclick={() => (board.dialog = { kind: "cancel", project: project.key, task: task.id })}>{T("Снять", "Cancel")}</Button>
    {/if}
  {/snippet}
</StepCard>

<style>
  .text { padding-left: 18px; font-size: 12.5px; color: var(--ink-2); min-width: 0; overflow-wrap: anywhere; }
  .text :global(.more) { padding: 1px 6px; min-height: 0; font-size: 12px; margin-top: 2px; }
  .box { max-height: 6.8em; overflow: hidden; line-height: 1.4; }
  .clipped:not(.expanded) { -webkit-mask-image: linear-gradient(#000 65%, transparent); mask-image: linear-gradient(#000 65%, transparent); }
  .expanded { max-height: none; }
  .faint { color: var(--faint); }
  .todo { margin-top: 2px; }
  ol { margin: 4px 0 2px; padding-left: 20px; }
  li { margin: 2px 0; }
</style>
