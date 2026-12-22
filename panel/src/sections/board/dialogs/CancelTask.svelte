<script lang="ts">
  import { onMount, untrack } from "svelte";
  import Dialog from "../../../kit/Dialog.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findTask } from "../../../lib/tasks.ts";
  import type { ActionResult } from "../../../lib/types.ts";
  import TaskRows from "./TaskRows.svelte";

  /** Cancels a task, together with the tasks that depend on it: the queue names them first. */
  let { project, task: id, onclose }: { project: string; task: string; onclose: () => void } = $props();
  const { store, actions, api } = getPanel();
  const task = untrack(() => findTask(store.state, project, id));

  interface Dependent {
    project?: string | null;
    id: string;
    title?: string;
    label?: string;
  }
  /** Null until the queue answers: the user must not confirm what is not shown. */
  let dependents = $state.raw<Dependent[] | null>(null);
  const full = (one: Dependent) => (one.project ? `${one.project}/${one.id}` : one.id);
  const rows = $derived(
    (dependents ?? []).map((one) => ({ key: full(one), id: one.id, title: one.title ?? "", note: [one.project, one.label].filter(Boolean).join(" · ") })),
  );

  onMount(async () => {
    try {
      dependents = (await api.action<ActionResult & { dependents?: Dependent[] }>({ action: "cancel_preview", project, id })).dependents ?? [];
    } catch {
      dependents = []; // the plain question: the cancel itself names what is wrong
    }
  });

  function submit() {
    const value = dependents?.length ? JSON.stringify({ with_dependents: true, confirmed: dependents.map(full) }) : undefined;
    void actions.act({ action: "cancel", project, id, ...(value ? { value } : {}) });
  }

  const label = $derived.by(() => {
    if (!dependents) return T("проверяю зависимые…", "checking dependents…");
    return rows.length ? T(`Снять все (${rows.length + 1})`, `Cancel all (${rows.length + 1})`) : T("Снять задачу", "Cancel the task");
  });
</script>

<Dialog title={rows.length ? T(`Снять задачу ${id} и зависимые?`, `Cancel task ${id} and its dependents?`) : T(`Снять задачу ${id}?`, `Cancel task ${id}?`)} submit={label}
  ready={!!dependents} danger cancel={T("Не снимать", "Keep it")} {onclose} onsubmit={submit}>
  {#if task?.title}<p><b>{task.title}</b></p>{/if}
  <p>
    {#if task?.session?.id}{T("Её сессии будут остановлены.", "Its sessions will be stopped.")}{/if}
    {#if task?.pr}{T(`PR #${task.pr} будет закрыт, ветка останется.`, `PR #${task.pr} will be closed, the branch stays.`)}{/if}
    {T("Вернуть задачу можно только поставив её заново.", "To bring the task back, give it again.")}
  </p>
  {#if rows.length}
    <p>{T("Вместе с ней будут сняты задачи, которые от неё зависят:", "The tasks that depend on it will be cancelled with it:")}</p>
    <TaskRows {rows} />
    <p>{T("Подтверждаете?", "Confirm?")}</p>
  {/if}
</Dialog>
