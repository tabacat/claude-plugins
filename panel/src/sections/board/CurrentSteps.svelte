<script lang="ts">
  import Skeleton from "../../kit/Skeleton.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import type { Ref } from "./model/deps.ts";
  import { isGoal } from "./model/goals.ts";
  import { currentSteps, LIVE_GROUPS, type LiveGroup } from "./model/live.ts";
  import { boardOf } from "./state.svelte.ts";
  import GoalStep from "./steps/GoalStep.svelte";
  import ScopeSwitch from "./steps/ScopeSwitch.svelte";
  import TaskStep from "./steps/TaskStep.svelte";

  /** "Current steps" of the right column: what happens now in the selected projects and what waits for the user. */
  const panel = getPanel();
  const { store, ui } = panel;
  const board = boardOf(panel);

  const steps = $derived(currentSteps(store.state, ui));
  const groups = $derived(LIVE_GROUPS.map((group) => ({ group, items: steps.filter((one) => one.group === group) })).filter(({ items }) => items.length));
  const showProject = $derived(!(ui.scoped && ui.project));
  const titles = $derived<Record<LiveGroup, string>>({
    goal: T("Цели", "Goals"),
    wait: T("Ждут вас", "Waiting for you"),
    run: T("Идут", "Running"),
    rest: T("В очереди, на паузе, ждут другие задачи", "Queued, paused, waiting for other tasks"),
  });

  /** The row of the card under the pointer stands out on the board. */
  function onmouseover(event: MouseEvent): void {
    board.hovered = ((event.target as Element).closest<HTMLElement>("[data-step]")?.dataset.step as Ref) ?? null;
  }
</script>

<div class="scope"><ScopeSwitch /></div>
{#if !store.state}
  <div class="skeleton"><Skeleton kind="cards" rows={4} /></div>
{:else if !steps.length}
  <p>{store.state.projects.length ? T("Задач в работе нет.", "No tasks in progress.") : T("Проектов нет — задач тоже.", "No projects — no tasks either.")}</p>
{:else}
  <!-- svelte-ignore a11y_mouse_events_have_key_events, a11y_no_static_element_interactions -->
  <div class="list" {onmouseover} onmouseleave={() => (board.hovered = null)}>
    {#each groups as { group, items } (group)}
      <section>
        <h3 class={group}>{titles[group]}<span>{items.length}</span></h3>
        {#each items as live (live.ref)}
          {#if isGoal(live.task)}<GoalStep {live} goal={live.task} {showProject} />{:else}<TaskStep {live} {showProject} />{/if}
        {/each}
      </section>
    {/each}
  </div>
{/if}

<style>
  .scope { position: sticky; top: 0; z-index: 2; background: var(--surface); padding: 12px 14px 10px; border-bottom: 1px solid var(--line); }
  .skeleton { padding: 10px 14px 24px; }
  p { margin: 0; padding: 28px 14px; color: var(--muted); }
  .list { padding: 10px 14px 24px; display: flex; flex-direction: column; gap: 14px; }
  section { display: flex; flex-direction: column; gap: 6px; }
  /* Docked below the board the panel is wide and low. */
  @container dock (min-width: 800px) {
    section { display: grid; grid-template-columns: repeat(auto-fill, minmax(340px, 1fr)); align-items: start; }
    h3 { grid-column: 1 / -1; }
  }
  h3 { font-size: 12.5px; font-weight: 600; margin: 0; color: var(--w-idle); }
  h3.wait { color: var(--w-wait); }
  h3.run { color: var(--w-run); }
  h3.goal { color: var(--goal-text); }
  h3 span { color: var(--faint); font-weight: 500; margin-left: 6px; }
</style>
