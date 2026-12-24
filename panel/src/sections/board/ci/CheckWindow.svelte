<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findProject, findTask } from "../../../lib/tasks.ts";
  import { baseView, bucketWord, type CiTarget, prView, scriptsView } from "../model/ci.ts";
  import { boardOf } from "../state.svelte.ts";
  import CheckIcon from "./CheckIcon.svelte";

  /** The checks behind a chip. Not modal: it stands at the chip, and the page behind it works. */
  let { target, anchor }: { target: CiTarget; anchor: HTMLElement } = $props();
  const panel = getPanel();
  const { store } = panel;
  const board = boardOf(panel);
  const EDGE = 8;
  const GAP = 6;

  const view = $derived.by(() => {
    if (target.kind === "base") {
      const project = findProject(store.state, target.project);
      return project ? baseView(project) : null;
    }
    const task = findTask(store.state, target.project, target.task);
    if (!task) return null;
    return target.kind === "pr" ? prView(task) : scriptsView(task, board.isRerunning("scripts", target.project, target.task));
  });
  const empty = $derived(!view?.groups.length);
  const busy = $derived(target.kind === "pr" && board.isRerunning("pr", target.project, target.task));

  let box = $state<HTMLElement>();
  let left = $state(EDGE);
  let top = $state(EDGE);

  function place(): void {
    if (!box) return;
    const at = anchor.getBoundingClientRect();
    const { offsetWidth: width, offsetHeight: height } = box;
    const last = innerWidth - width - EDGE;
    // In a list the chips stand one under another: the window goes to the right of them, else it covers the ones below. A list at the right
    // edge has its room on the left.
    const column = anchor.closest("[data-ci-beside]")?.getBoundingClientRect();
    const beside = column && (column.right > last && column.left - width >= EDGE ? column.left - width : column.right);
    left = Math.max(EDGE, Math.min(last, beside ?? at.left));
    const below = at.bottom + GAP;
    const above = at.top - GAP - height;
    top = below + height > innerHeight - EDGE && above >= EDGE ? above : Math.max(EDGE, below);
  }
  $effect(() => {
    void view; // new rows change the height
    place();
  });
  // The chip moves also without an event: its panel is moved or resized. When it is not on screen any more, the window goes.
  $effect(() => {
    let frame = requestAnimationFrame(function follow() {
      place();
      frame = requestAnimationFrame(follow);
    });
    const seen = new IntersectionObserver((entries) => {
      if (!entries.at(-1)!.isIntersecting) board.closeCi();
    });
    seen.observe(anchor);
    return () => {
      cancelAnimationFrame(frame);
      seen.disconnect();
    };
  });

  function outside({ target: pressed }: MouseEvent): void {
    if (!board.ci) return; // the chip has just closed it, and `anchor` is gone
    if (!box?.contains(pressed as Node) && !anchor.contains(pressed as Node)) board.closeCi();
  }
</script>

<svelte:window onclick={outside} />

{#if view}
  <div class="window" role="dialog" aria-label={view.title} tabindex="-1" style:left="{left}px" style:top="{top}px" bind:this={box}
    onmouseenter={() => board.stayCi()} onmouseleave={() => board.leaveCi()} onfocusin={() => board.stayCi()} onfocusout={() => board.leaveCi()}>
    <div class="head">
      <div class="title"><b>{view.title}</b>{#if view.sha}<code>{view.sha}</code>{/if}{#if view.when}<span class="when">{view.when}</span>{/if}</div>
      {#if view.counts.length}
        <div class="bar" aria-hidden="true">{#each view.counts as [bucket, count] (bucket)}<span class="b-{bucket}" style:flex={count}></span>{/each}</div>
        <div class="counts">
          {#each view.counts as [bucket, count] (bucket)}<span><i class="b-{bucket}"></i>{count} {bucketWord(bucket)}</span>{/each}
        </div>
      {/if}
    </div>
    {#if empty}
      <div class="none">{T("проверок нет", "no checks")}</div>
    {:else}
      <div class="list">
        {#each view.groups as group, at (at)}
          {#if group.name}<div class="group"><b>{group.name}</b>{#if group.event}<span>· {group.event}</span>{/if}</div>{/if}
          {#each group.rows as row, index (index)}
            <div class={["job", row.bucket]}>
              <CheckIcon bucket={row.bucket} />
              <span>
                <span class="name" title={row.name}>
                  {#if row.url}<a href={row.url} target="_blank" rel="noopener">{row.name}</a>{:else if row.code}<code>{row.name}</code>{:else}{row.name}{/if}
                </span>
                {#if row.note}<span class="note">{row.note}</span>{/if}
              </span>
              <span class="status">
                {row.status}
                {#if row.script && target.kind === "scripts" && board.access.runs}
                  {const { index: script, output, busy: running } = $derived(row.script)}
                  {const { project, task } = $derived(target)}
                  {#if output}<Button size="s" onclick={() => (board.dialog = { kind: "script", project, task, index: script })}>{T("Вывод", "Output")}</Button>{/if}
                  <Button size="s" disabled={running} onclick={() => board.rerunScript(project, task, script)}>{T("Запустить", "Rerun")}</Button>
                {/if}
              </span>
            </div>
          {/each}
        {/each}
      </div>
    {/if}
    {#if view.url || (view.failedRuns && board.access.runs)}
      <div class="foot">
        {#if view.url}<a href={view.url} target="_blank" rel="noopener">{T("Открыть на GitHub", "Open on GitHub")}</a>{/if}
        {#if view.failedRuns && target.kind === "pr" && board.access.runs}
          {const { project, task } = $derived(target)}
          <Button size="s" class="rerun" disabled={busy} onclick={() => board.rerunChecks(project, task)}>
            {busy ? T("Перезапуск…", "Rerunning…") : T("Перезапустить упавшие", "Rerun failed")}
          </Button>
        {/if}
      </div>
    {/if}
  </div>
{/if}

<style>
  .window {
    position: fixed; z-index: 60; width: 400px; max-width: calc(100vw - 16px); display: flex; flex-direction: column; border-radius: 10px;
    background: var(--surface); color: var(--ink); box-shadow: var(--sh-ci); font-size: 12.5px; outline: none;
  }
  .head { padding: 12px 14px 10px; border-bottom: 1px solid var(--line); display: flex; flex-direction: column; gap: 6px; }
  .title { display: flex; align-items: baseline; gap: 8px; }
  .title b { font-size: 13.5px; font-weight: 600; }
  .title code { font-size: 11.5px; color: var(--muted); }
  .when { margin-left: auto; font-size: 11.5px; color: var(--muted); }
  .bar { display: flex; height: 6px; border-radius: 3px; overflow: hidden; gap: 2px; }
  .counts { display: flex; gap: 4px 10px; flex-wrap: wrap; color: var(--ink-2); font-size: 12px; }
  .counts span { display: inline-flex; align-items: center; gap: 4px; }
  .counts i { width: 8px; height: 8px; border-radius: 4px; }
  .b-fail { background: var(--hook-fail); }
  .b-action { background: var(--hook-wait); }
  .b-run { background: var(--run); }
  .b-queue { background: var(--ci-bar-queue); }
  .b-ok { background: var(--hook-ok); }
  .b-cancel { background: var(--ci-cancel); }
  .b-skip { background: var(--track); }
  .list { padding: 4px 0; max-height: 360px; overflow-y: auto; }
  .group { display: flex; align-items: center; gap: 6px; padding: 8px 14px 4px; font-size: 11.5px; color: var(--muted); }
  .group b { font-weight: 600; color: var(--ink-2); }
  .job { display: grid; grid-template-columns: 16px minmax(0, 1fr) auto; gap: 8px; align-items: start; padding: 5px 14px; }
  .job > :global(svg) { margin-top: 1px; }
  .name { display: block; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .note { display: block; font-size: 11.5px; color: var(--muted); line-height: 1.4; overflow-wrap: anywhere; }
  .fail .note { color: var(--fail-text); }
  .skip .name, .cancel .name { color: var(--muted); }
  .status { font-size: 11.5px; color: var(--muted); white-space: nowrap; text-align: right; }
  .none { padding: 14px; color: var(--muted); }
  .foot { display: flex; align-items: center; gap: 8px; padding: 10px 14px; border-top: 1px solid var(--line); }
  .foot a { color: var(--run); }
  .foot :global(.rerun) { margin-left: auto; }
</style>
