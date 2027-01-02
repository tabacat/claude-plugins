<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import { tip } from "../../../kit/tip.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { isClosed, isEnded, shownStep } from "../../../lib/tasks.ts";
  import type { Project, Task } from "../../../lib/types.ts";
  import { openedSession, openSession } from "../../console/index.ts";
  import CheckChip from "../ci/CheckChip.svelte";
  import { prChip, scriptsChip } from "../model/ci.ts";
  import { refOf } from "../model/deps.ts";
  import { describe, type TaskLook } from "../model/look.ts";
  import { AWAITING_REVIEW, headSession, type Mark, REVIEW, stepCard } from "../model/steps.ts";
  import { waitActions } from "../model/tasks.ts";
  import { boardOf } from "../state.svelte.ts";
  import BlockerChip from "./BlockerChip.svelte";
  import WaitButtons from "./WaitButtons.svelte";

  /** The current step of a task: what happens, what it waits for and what the user can do. A click opens its session. */
  let { project, task, look }: { project: Project; task: Task; look: TaskLook } = $props();
  const panel = getPanel();
  const { actions } = panel;
  const board = boardOf(panel);

  const card = $derived(stepCard(task, board.accessOf(project)));
  const ref = $derived(refOf(project.key, task.id));
  const text = $derived(describe(task, look));
  const spent = $derived([card.openTip, card.spent].filter(Boolean).join("\n"));
  const checks = $derived(!isEnded(task) && [AWAITING_REVIEW, REVIEW].includes(shownStep(task)) ? prChip(task) : null);
  const scripts = $derived(scriptsChip(task));
  const buttons = $derived(task.needs ? waitActions(task, board.accessOf(project)) : []);
  const paused = $derived(!!task.hold && !isClosed(task));
  const opened = $derived(openedSession(panel, project.key, task.id));
  const ring = $derived(opened && card.own.some((one) => one.key === opened) ? "opened" : card.session && headSession(task, board.accessOf(project))?.key !== opened ? "preview" : "");
  const wide = $derived(!["merged", "ok"].includes(look.kind));

  const open = (session: string) => openSession(panel, project.key, task.id, session);

  /** The buttons and links inside do their own work, and a round that has no session does nothing. */
  function pressed(event: MouseEvent): void {
    if (card.session && !(event.target as Element).closest("button, a, [aria-disabled]")) open(card.session.key);
  }
</script>

{#snippet mark(one: Mark, lead: boolean)}
  {#if one.key}
    <button type="button" class={["mark", one.tone, { lead, opened: one.key === opened }]} title={one.tip} onclick={() => open(one.key!)}>{one.text}</button>
  {:else}
    <span class={["mark", one.tone]} title={one.tip} aria-disabled={one.tone === "ok" ? undefined : "true"}>{one.text}</span>
  {/if}
{/snippet}

{#snippet name()}
  <span class="name">{card.name}</span>
  {#if card.when}<span class="when">{card.when}</span>{/if}
  {#if card.model}<span class="model">{card.model}</span>{/if}
  {#if card.own.length > 1}
    <span class="count" title={T(`Сессий: ${card.own.length} — щелчок по названию открывает текущую, остальные в окне «Все шаги»`, `Sessions: ${card.own.length} — a click on the name opens the current one, the others are in the “All steps” window`)}>×{card.own.length}</span>
  {/if}
{/snippet}

<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_static_element_interactions -->
<div class={["brick", look.kind, look.kind === "blocked" && look.worst && `by-${look.worst}`, ring, { wide, opens: !!card.session }]} data-brick onclick={pressed}>
  {#if card.session}
    {const key = $derived(card.session.key)}
    <button type="button" class="head" aria-label={[card.name, card.model, card.openTip].filter(Boolean).join(". ")} onclick={() => open(key)} {@attach tip(() => spent, "[data-brick]")}>{@render name()}</button>
  {:else}
    <span class="head" {@attach tip(() => spent, "[data-brick]")}>{@render name()}</span>
  {/if}
  {#if card.rounds.length || card.leads.length}
    <div class="rounds" role="group" aria-label={card.rounds.length ? T("Раунды ревью", "Review rounds") : T("Сессии прежних шагов", "Sessions of earlier steps")}>
      {#each card.leads as one, index (index)}{@render mark(one, true)}{/each}
      {#each card.rounds as round (round.n)}
        <span class="round"><span class="number">{T("р", "r")}{round.n}</span>{#each round.halves as half, index (index)}{@render mark(half, false)}{/each}</span>
      {/each}
    </div>
  {/if}
  {#if text}<div class="note" {@attach tip(() => text, "[data-brick]")}>{text}</div>{/if}
  {#if look.blockers.length || checks || scripts}
    <div class="chips">
      {#each look.blockers as blocker, index (index)}<BlockerChip {blocker} from={ref} />{/each}
      {#if checks}<CheckChip view={checks} target={{ kind: "pr", project: project.key, task: task.id }} />{/if}
      {#if scripts}<CheckChip view={scripts} target={{ kind: "scripts", project: project.key, task: task.id }} />{/if}
    </div>
  {/if}
  {#if buttons.length || paused}
    <div class="buttons">
      <WaitButtons {project} {task} show={buttons} />
      {#if paused}
        <Button size="s" variant="primary" disabled={actions.isBusy(project.key, task.id)} onclick={() => actions.act({ action: "unhold", project: project.key, id: task.id })}>{T("Снять с паузы", "Resume")}</Button>
      {/if}
    </div>
  {/if}
</div>

<style>
  .brick {
    display: flex; flex-direction: column; justify-content: flex-start; gap: 3px; flex: 0 0 auto; min-width: 88px; min-height: 46px; padding: 7px 10px;
    border-radius: 8px; font-size: 12.5px; line-height: 1.3; text-align: left; background: var(--step); color: var(--ink-2);
  }
  .wide { flex: 1 1 380px; min-width: 0; }
  .opens { cursor: pointer; }
  .opens [aria-disabled] { cursor: default; }
  .opened { outline: 2px solid var(--run); outline-offset: 2px; }
  .run { background: var(--run); color: var(--on-run); }
  .wait { background: var(--wait-fill); color: var(--wait-text); box-shadow: inset 0 0 0 1.5px var(--wait-ring); }
  .fail { background: var(--fail-fill); color: var(--fail-text); box-shadow: inset 0 0 0 1.5px var(--fail-ring); }
  .hold { background: repeating-linear-gradient(135deg, var(--hold-a) 0 8px, var(--hold-b) 8px 16px); box-shadow: inset 0 0 0 1px var(--track); }
  .queue { background: var(--surface-2); box-shadow: inset 0 0 0 1px var(--track); }
  .blocked { background: var(--blocked-bg); border: 1.5px dashed var(--faint); }
  .by-fail { border-color: var(--fail-ring); }
  .by-wait { border-color: var(--wait-ring); }
  .by-run { border-color: var(--run); }
  .merged { background: var(--merged-fill); color: var(--on-run); }
  .brick.ok { background: var(--ok-fill); color: var(--ok-text); }
  .cancelled { background: var(--surface); color: var(--fail-text); box-shadow: inset 0 0 0 1px var(--fail-line); }

  .head { display: flex; align-items: baseline; gap: 8px; min-width: 0; padding: 0; border: 0; border-radius: 4px; background: transparent; color: inherit; font: inherit; text-align: left; white-space: nowrap; }
  button.head { cursor: pointer; }
  button.head:hover .name { text-decoration: underline; text-underline-offset: 3px; }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  .name { font-size: 12.5px; font-weight: 600; overflow: hidden; text-overflow: ellipsis; }
  .when { font-size: 11.5px; line-height: normal; opacity: .85; }
  .model { min-width: 0; font-size: 11.5px; line-height: normal; font-weight: 600; opacity: .85; overflow: hidden; text-overflow: ellipsis; }
  .count { margin-left: auto; align-self: center; font-size: 11px; font-weight: 600; opacity: .8; }
  .note {
    font-size: 12.5px; line-height: 1.4; white-space: pre-line; overflow-wrap: anywhere; overflow: hidden;
    display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 4; line-clamp: 4;
  }
  .chips { display: flex; align-items: center; gap: 4px; flex-wrap: wrap; margin-top: 2px; }
  .run .chips :global(.chip.pill) { background: color-mix(in srgb, var(--on-run) 16%, transparent); color: var(--on-run); box-shadow: none; }
  .buttons { display: flex; gap: 6px; flex-wrap: wrap; margin-top: 4px; }

  .rounds { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 3px; }
  .round { display: inline-flex; align-items: stretch; border-radius: 6px; overflow: hidden; box-shadow: inset 0 0 0 1px var(--track); }
  .number { display: inline-flex; align-items: center; padding: 0 6px; font-size: 11px; font-weight: 600; opacity: .85; }
  .mark { display: inline-flex; align-items: center; padding: 3px 7px; border: 0; font: inherit; font-size: 11.5px; font-weight: 500; line-height: 1.3; box-shadow: none; }
  button.mark { cursor: pointer; }
  button.mark:hover { filter: brightness(.94); }
  .lead { border-radius: 6px; }
  .mark.opened { outline-offset: -2px; }
  .mark.done, .mark.idle { background: var(--stack-2); color: var(--ink-2); }
  .mark.run { background: var(--run); color: var(--on-run); font-weight: 650; }
  .mark.wait { background: var(--wait-fill); color: var(--wait-text); }
  .mark.fail { background: var(--fail-fill); color: var(--fail-text); }
  .mark.next { background: transparent; color: var(--faint); box-shadow: inset 0 0 0 1px var(--track); }
  .mark.ok { background: var(--ok-fill); color: var(--ok-text); }
  .run .round { box-shadow: inset 0 0 0 1px color-mix(in srgb, var(--on-run) 30%, transparent); }
  .run .mark.done, .run .mark.idle { background: color-mix(in srgb, var(--on-run) 20%, transparent); color: var(--on-run); }
  .run .mark.run { background: var(--on-run); color: var(--run); }
  .run .mark.next { color: color-mix(in srgb, var(--on-run) 72%, transparent); box-shadow: inset 0 0 0 1px color-mix(in srgb, var(--on-run) 38%, transparent); }
  .run .mark.opened, .merged .mark.opened { outline-color: var(--on-run); }
  @container board (max-width: 640px) {
    .brick { flex: 1 1 auto; min-width: 0; width: 100%; }
    .wide { flex: 1 1 auto; }
    .head { flex-wrap: wrap; column-gap: 6px; row-gap: 0; white-space: normal; }
    .note { font-size: 12px; -webkit-line-clamp: 3; line-clamp: 3; }
  }
  :global([data-phone]) .head { flex-wrap: wrap; column-gap: 8px; row-gap: 0; white-space: normal; }
  :global([data-phone]) button.head { min-height: var(--tap); align-content: center; }
  :global([data-phone]) button.mark { min-width: var(--tap); min-height: var(--tap); justify-content: center; }
  /* No tooltip there that would show the rest. */
  :global([data-phone]) .note { display: block; }
</style>
