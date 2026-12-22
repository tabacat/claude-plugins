<script lang="ts">
  import { moveChoice } from "../../../kit/radio.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findProject, projectName } from "../../../lib/tasks.ts";
  import { selectedGroup } from "../model/live.ts";

  /** Whose steps the column shows: of all projects, or of the project or group that is selected on the left. */
  const { store, ui } = getPanel();
  const project = $derived(findProject(store.state, ui.project));
  const group = $derived(selectedGroup(store.state, ui));
  const selected = $derived(
    project ? T(`Только ${projectName(project)}`, `Only ${projectName(project)}`) : group ? T(`Группа «${group.name}»`, `Group “${group.name}”`) : T("Выбранный проект", "Selected project"),
  );
  const scoped = $derived(ui.scoped && !!(project || group));
</script>

<div role="radiogroup" tabindex="-1" aria-label={T("Какие задачи показывать", "Which tasks to show")} onkeydown={(event) => moveChoice(event, "[role=radio]")}>
  <button type="button" role="radio" aria-checked={!scoped} tabindex={scoped ? -1 : 0} onclick={() => (ui.scoped = false)}>{T("Все проекты", "All projects")}</button>
  <button type="button" role="radio" aria-checked={scoped} tabindex={scoped ? 0 : -1} disabled={!project && !group} title={selected} onclick={() => (ui.scoped = true)}>{selected}</button>
</div>

<style>
  div { display: flex; border: 1px solid var(--line-strong); border-radius: 8px; overflow: hidden; outline: none; }
  button {
    flex: 1; min-width: 0; min-height: 30px; padding: 1px 6px; border: 0; background: transparent; color: var(--ink); font: inherit; font-size: 13.3333px; line-height: 1;
    overflow: hidden; text-overflow: ellipsis; white-space: nowrap; cursor: pointer;
  }
  button + button { border-left: 1px solid var(--line-strong); }
  button:hover:not(:disabled, [aria-checked="true"]) { background: var(--surface-2); }
  button[aria-checked="true"] { background: var(--ink); color: var(--surface); }
  button:focus-visible { outline: none; box-shadow: inset var(--ring); }
  button:disabled { opacity: .45; cursor: not-allowed; }
</style>
