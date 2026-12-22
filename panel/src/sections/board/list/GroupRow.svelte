<script lang="ts">
  import type { Attachment } from "svelte/attachments";
  import Icon from "../../../kit/Icon.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { projectName } from "../../../lib/tasks.ts";
  import type { Project, ProjectGroup } from "../../../lib/types.ts";
  import CheckChip from "../ci/CheckChip.svelte";
  import { groupChip } from "../model/ci.ts";
  import { countTasks, depsOf, groupSummary, liveTasks } from "../model/live.ts";
  import { boardOf } from "../state.svelte.ts";
  import TaskBar from "./TaskBar.svelte";

  /** A group of projects. Open, it is a title over its projects; collapsed, one row that sums them up. */
  interface Props {
    group: ProjectGroup;
    projects: Project[];
    /** The name is being changed. */
    renaming: boolean;
    onrename: () => void;
    /** Null: the name stays. */
    onrenamed: (name: string | null) => void;
    drop: { text: string; tip: string } | null;
  }
  let { group, projects, renaming, onrename, onrenamed, drop }: Props = $props();
  const { store, ui } = getPanel();
  const board = boardOf(getPanel());

  const open = $derived(!group.collapsed);
  const counts = $derived(countTasks(projects.flatMap((project) => liveTasks(depsOf(store.state), project))));
  const summary = $derived(drop ? { tone: "drop", text: drop.text } : groupSummary(projects, counts));
  const checks = $derived(groupChip(projects));
  const members = $derived(projects.map(projectName).join(" · "));
  const selected = $derived(ui.group === group.id || (!open && projects.some((project) => project.key === ui.project)));
  const toggleText = $derived(open ? T(`Свернуть группу ${group.name}`, `Collapse group ${group.name}`) : T(`Развернуть группу ${group.name}`, `Expand group ${group.name}`));

  const select: Attachment<HTMLInputElement> = (input) => {
    input.focus();
    input.select();
  };

  function keydown(event: KeyboardEvent & { currentTarget: HTMLInputElement }): void {
    if (event.key !== "Enter" && event.key !== "Escape") return;
    event.preventDefault();
    event.stopPropagation();
    onrenamed(event.key === "Enter" ? event.currentTarget.value : null);
  }
</script>

<div class={["group", open ? "open" : "shut", { selected, drop }]} data-drop-group={board.canGroup ? group.id : undefined} title={drop?.tip}>
  <button type="button" class="pick" aria-pressed={selected} aria-expanded={open} title={T("Показать задачи всех проектов группы", "Show the tasks of all projects of the group")}
    onclick={() => ui.select({ group: group.id })}>
    <span class="head">
      <Icon name="folder" size={15} />
      <!-- svelte-ignore a11y_no_static_element_interactions -->
      <span class="name" title={T(`${group.name} — двойной щелчок, чтобы переименовать`, `${group.name} — double click to rename`)} ondblclick={onrename}>{group.name}</span>
      <span class="count">{group.keys.length}</span>
    </span>
    {#if !open || drop}
      <span class="line"><span class={["summary", summary.tone]} title={summary.text}>{summary.text}</span>{#if !open && checks}<CheckChip view={checks} />{/if}</span>
    {/if}
    {#if !open}
      <span class="members" title={members}>{members}</span>
      <span class="bar"><TaskBar {counts} /></span>
    {/if}
  </button>
  <button type="button" class="toggle" disabled={!board.canGroup} aria-expanded={open} aria-label={toggleText} title={toggleText} onclick={() => board.changeGroups({ op: "collapse", id: group.id, value: open })}><Icon name="chevron" size={10} /></button>
  {#if renaming}
    <input type="text" value={group.name} maxlength="60" aria-label={T("Название группы", "Group name")} onkeydown={keydown} onblur={(event) => onrenamed(event.currentTarget.value)} {@attach select} />
  {/if}
</div>

<style>
  .group { position: relative; flex: none; margin-top: 4px; background: var(--grp-bg); color: var(--ink); }
  .open { border-radius: 10px 10px 0 0; }
  .shut { border-radius: 10px; margin-bottom: 6px; }
  .selected { background: var(--step); }
  .group.drop { background: var(--live-bg); box-shadow: inset 0 0 0 1.5px var(--link); }
  .pick {
    display: flex; flex-direction: column; align-items: stretch; gap: 2px; width: 100%; padding: 8px 10px 9px 12px; border: 0; border-radius: inherit;
    background: transparent; color: inherit; font: inherit; line-height: normal; text-align: left; cursor: pointer;
  }
  .head { display: flex; align-items: center; gap: 6px; min-width: 0; min-height: 24px; padding-left: 22px; }
  .head > :global(svg) { color: var(--muted); }
  .name { min-width: 0; flex: 1; font-size: 13.5px; font-weight: 650; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .count { flex: none; font-size: 11.5px; font-weight: 600; color: var(--muted); background: var(--step); border-radius: 9px; padding: 1px 7px; }
  .selected .count { background: var(--surface); }
  .line { display: flex; align-items: center; gap: 6px; min-width: 0; min-height: 22px; padding-left: 20px; }
  .line > :global(.ci) { margin-top: 2px; }
  .summary { min-width: 0; flex: 1; font-size: 12px; color: var(--muted); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .summary.wait { color: var(--w-wait); }
  .summary.fail { color: var(--w-fail); }
  .summary.none { color: var(--ahead); }
  .summary.drop { color: var(--link); }
  .members { font-size: 11.5px; color: var(--faint); padding-left: 20px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .bar { padding-left: 20px; }
  .toggle {
    position: absolute; z-index: 1; top: 10px; left: 8px; width: 20px; height: 20px; padding: 0; border: 0; border-radius: 4px; background: transparent;
    color: var(--ink-2); display: flex; align-items: center; justify-content: center; cursor: pointer;
  }
  .toggle:hover { background: var(--surface); }
  .toggle > :global(svg) { transition: transform .15s; }
  .open .toggle > :global(svg) { transform: rotate(90deg); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  input { position: absolute; z-index: 2; top: 7px; left: 53px; right: 10px; height: 26px; padding: 2px 6px; font-weight: 650; border-radius: 6px; }
</style>
