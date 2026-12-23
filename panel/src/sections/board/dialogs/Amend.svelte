<script lang="ts">
  import { untrack } from "svelte";
  import Dialog from "../../../kit/Dialog.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findTask } from "../../../lib/tasks.ts";
  import Labelled from "./Labelled.svelte";

  let { project, task: id, onclose }: { project: string; task: string; onclose: () => void } = $props();
  const { store, actions } = getPanel();
  const stage = untrack(() => findTask(store.state, project, id)?.state ?? "");
  const planned = ["new", "planning", "plan_check", "plan_review"].includes(stage);
  let text = $state("");

  function submit(): string | void {
    if (!text.trim()) return T("Напишите текст правки.", "Write the amendment text.");
    void actions.act({ action: "amend", project, id, value: text.trim() });
  }
</script>

<Dialog title={T(`Дополнить ${id}`, `Amend ${id}`)} submit={T("Отправить правку", "Send the amendment")} {onclose} onsubmit={submit}>
  <p class="hint">
    {stage === "designing"
      ? T("Правка уйдёт дизайнеру: он учтёт её в интерфейсе.", "The amendment goes to the designer: it takes it into the interface.")
      : planned
      ? T("Правка уйдёт планировщику: он учтёт её в плане.", "The amendment goes to the planner: it takes it into the plan.")
      : T("Правка уйдёт в сессию задачи: исполнитель получит её сразу после текущего шага.", "The amendment goes to the task session: the worker gets it right after the current step.")}
  </p>
  <Labelled label={T("Что дополнить", "What to add")}><textarea bind:value={text} rows="4"></textarea></Labelled>
</Dialog>

<style>
  .hint { color: var(--muted); font-size: 13px; }
</style>
