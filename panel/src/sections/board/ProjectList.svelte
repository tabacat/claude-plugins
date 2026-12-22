<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { findProject } from "../../lib/tasks.ts";
  import { sortProjects } from "../../lib/ui.svelte.ts";
  import GroupRow from "./list/GroupRow.svelte";
  import ListRow from "./list/ListRow.svelte";
  import ProjectRow from "./list/ProjectRow.svelte";
  import { type DropTarget, dropOf, type ListRow as Row, listRows } from "./model/groups.ts";
  import { allSummary, countTasks, depsOf, liveTasks } from "./model/live.ts";
  import { boardOf } from "./state.svelte.ts";

  /** The rows of the left column: all projects, the projects and their groups. A project joins a group by drag and drop. */
  const panel = getPanel();
  const { store, ui } = panel;
  const board = boardOf(panel);

  const projects = $derived(store.state?.projects ?? []);
  const groups = $derived(store.state?.project_groups ?? []);
  const live = $derived(listRows(sortProjects(projects, ui.projectSort), groups));
  const counts = $derived(countTasks(projects.flatMap((project) => liveTasks(depsOf(store.state), project))));

  let dragged = $state("");
  let over = $state.raw<DropTarget | null>(null);
  let renaming = $state("");
  /** The rows while a drag or a rename goes on: a row that moves in the document would end it. */
  let held = $state.raw<Row[] | null>(null);
  const rows = $derived(held ?? live);
  const drop = $derived(dragged && over ? dropOf(groups, dragged, over, (key) => !!findProject(store.state, key)) : null);
  const inGroup = $derived(groups.some((group) => group.keys.includes(dragged)));

  const dropOn = (kind: "project" | "group", id: string) =>
    drop && over?.kind === kind && ("key" in over ? over.key : "id" in over && over.id) === id ? drop : null;
  const leaving = $derived(drop && over?.kind === "leave" ? drop : null);

  /** The places are marked with data-drop-*; the head of the column is one of them. */
  function targetOf(element: Element): DropTarget | null {
    const place = element.closest<HTMLElement>("[data-drop-project], [data-drop-group], [data-drop-leave]");
    if (!place) return null;
    const { dropProject, dropGroup } = place.dataset;
    return dropProject ? { kind: "project", key: dropProject } : dropGroup ? { kind: "group", id: dropGroup } : { kind: "leave" };
  }

  function start(event: DragEvent, key: string): void {
    if (!board.canGroup || renaming) return event.preventDefault();
    event.dataTransfer!.effectAllowed = "move";
    event.dataTransfer!.setData("text/plain", key);
    held = live;
    dragged = key;
  }

  function ondragover(event: DragEvent): void {
    if (!dragged) return;
    over = targetOf(event.target as Element);
    if (!drop) return;
    event.preventDefault();
    event.dataTransfer!.dropEffect = "move";
  }

  function ondrop(event: DragEvent): void {
    if (!dragged) return;
    event.preventDefault();
    over = targetOf(event.target as Element);
    const request = board.canGroup ? drop?.request : undefined;
    end();
    if (request) void board.changeGroups(request);
  }

  function end(): void {
    dragged = "";
    over = null;
    held = null;
  }

  function rename(id: string): void {
    if (!board.canGroup || dragged) return;
    held = live;
    renaming = id;
  }

  /** Also when the field leaves the page: then the name is already decided. */
  function renamed(id: string, before: string, name: string | null): void {
    if (renaming !== id) return;
    renaming = "";
    held = null;
    const value = name?.trim();
    if (value && value !== before) void board.changeGroups({ op: "rename", id, value });
  }
</script>

<svelte:document {ondragover} {ondrop} ondragend={end} />

<ListRow name={T("Все проекты", "All projects")} selected={!ui.project && !ui.group} {counts} drop={leaving} onpick={() => ui.select(null)} data-drop-leave={board.canGroup ? "" : undefined}
  summary={projects.length ? allSummary(counts) : { tone: "none", text: T("проектов нет", "no projects") }} />
{#each rows as row (row.kind === "group" ? `group ${row.group.id}` : row.project.key)}
  {#if row.kind === "group"}
    {const { group } = $derived(row)}
    <GroupRow {group} projects={row.projects} drop={dropOn("group", group.id)} renaming={renaming === group.id} onrename={() => rename(group.id)} onrenamed={(name) => renamed(group.id, group.name, name)} />
  {:else}
    {const { key } = $derived(row.project)}
    <ProjectRow project={row.project} place={row.place} dragged={dragged === key} drop={dropOn("project", key)} ondrag={board.canGroup ? (event) => start(event, key) : null} />
  {/if}
{/each}
{#if dragged && inGroup}
  <div class={{ drop: leaving }} data-drop-leave title={leaving?.tip}>{T(`Перетащите сюда, чтобы убрать ${dragged} из группы`, `Drag here to take ${dragged} out of the group`)}</div>
{/if}

<style>
  div { flex: none; margin-top: 6px; padding: 14px 10px; border-radius: 10px; font-size: 12px; text-align: center; color: var(--faint); box-shadow: inset 0 0 0 1.5px var(--line-strong); }
  .drop { background: var(--live-bg); color: var(--link); box-shadow: inset 0 0 0 1.5px var(--link); }
</style>
