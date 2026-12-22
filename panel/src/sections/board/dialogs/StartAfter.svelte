<script lang="ts">
  import { untrack } from "svelte";
  import { SvelteSet } from "svelte/reactivity";
  import Dialog from "../../../kit/Dialog.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { depsOf } from "../model/live.ts";
  import { refOf } from "../model/deps.ts";
  import { afterChanges, afterOptions, commaList } from "../model/tasks.ts";
  import Labelled from "./Labelled.svelte";
  import TaskRows from "./TaskRows.svelte";

  /** After which tasks this one starts. */
  let { project, task: id, onclose }: { project: string; task: string; onclose: () => void } = $props();
  const { store, actions } = getPanel();
  const { options, before } = untrack(() => {
    const deps = depsOf(store.state);
    const place = deps.find(refOf(project, id));
    return { options: place ? afterOptions(deps, place.project, place.task) : [], before: place?.task.depends_on ?? [] };
  });
  const rows = $derived(options.map((one) => ({ key: one.id, id: one.id, title: one.title, note: one.label ?? T("не найдена", "not found") })));
  const chosen = new SvelteSet(before);
  let others = $state("");

  function submit(): string | void {
    const changes = afterChanges(before, [...chosen, ...commaList(others)]);
    if (!changes.length) return T("Ничего не изменилось.", "Nothing changed.");
    const target = { project, id }; // the window closes before the last request, and its props go with it
    void (async () => {
      for (const value of changes) await actions.act({ action: "after", ...target, value });
    })();
  }
</script>

<Dialog title={T(`Начать ${id} после…`, `Start ${id} after…`)} submit={T("Сохранить", "Save")} {onclose} onsubmit={submit}>
  <p class="hint">
    {T("Задача начнётся, когда все отмеченные будут смержены; задача другого проекта — ещё и опубликована.", "The task starts when all the ticked ones are merged; a task of another project must also be published.")}
  </p>
  {#if rows.length}<TaskRows {rows} {chosen} />{/if}
  <Labelled label={T("Задача другого проекта", "A task of another project")}>
    <input bind:value={others} spellcheck="false" placeholder={T("проект/id, через запятую", "project/id, comma-separated")} />
  </Labelled>
</Dialog>

<style>
  .hint { color: var(--muted); font-size: 13px; }
</style>
