<script lang="ts">
  import { untrack } from "svelte";
  import { SvelteSet } from "svelte/reactivity";
  import Checkbox from "../../../kit/Checkbox.svelte";
  import Dialog from "../../../kit/Dialog.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findTask } from "../../../lib/tasks.ts";
  import { commaList, wantedPaths } from "../model/tasks.ts";
  import Labelled from "./Labelled.svelte";

  /** Protected paths for one task. */
  let { project, task: id, onclose }: { project: string; task: string; onclose: () => void } = $props();
  const { store, actions } = getPanel();
  const task = untrack(() => findTask(store.state, project, id));
  const suggested = task ? wantedPaths(task) : [];
  const chosen = new SvelteSet(suggested);
  let more = $state("");

  function submit(): string | void {
    const paths = [...suggested.filter((path) => chosen.has(path)), ...commaList(more)];
    if (!paths.length) return T("Отметьте или впишите хотя бы один путь.", "Tick or type at least one path.");
    void actions.act({ action: "allow_paths", project, id, value: paths.join(", ") });
  }
</script>

<Dialog title={T(`Разрешить пути для ${id}`, `Allow paths for ${id}`)} submit={T("Разрешить", "Allow")} {onclose} onsubmit={submit}>
  <p class="why">{T("Задаче нужны защищённые пути. Разрешение действует только для неё, и задача продолжит работу.", "The task needs protected paths. The permission applies to this task only, and the task then continues.")}</p>
  {#if suggested.length}
    <div class="paths">
      {#each suggested as path (path)}
        <Checkbox bind:checked={() => chosen.has(path), (on) => void (on ? chosen.add(path) : chosen.delete(path))}><code>{path}</code></Checkbox>
      {/each}
    </div>
  {/if}
  <Labelled label={suggested.length ? T("Другие пути", "Other paths") : T("Пути", "Paths")}>
    <input bind:value={more} spellcheck="false" placeholder={T("glob от корня репозитория, через запятую", "globs from the repository root, comma-separated")} />
  </Labelled>
  {#if task?.allowed_paths?.length}
    <p class="hint">{T("Уже разрешено: ", "Already allowed: ")}{#each task.allowed_paths as path, index (path)}{index ? ", " : ""}<code>{path}</code>{/each}</p>
  {/if}
</Dialog>

<style>
  .paths { display: flex; flex-direction: column; gap: 6px; max-height: 280px; overflow-y: auto; }
  .paths code { font-size: 12.5px; line-height: normal; }
  .why, .hint { font-size: 13px; }
  .hint { color: var(--muted); }
</style>
