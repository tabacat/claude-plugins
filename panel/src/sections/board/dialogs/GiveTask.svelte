<script lang="ts">
  import { untrack } from "svelte";
  import Checkbox from "../../../kit/Checkbox.svelte";
  import Choices from "../../../kit/Choices.svelte";
  import Dialog from "../../../kit/Dialog.svelte";
  import { toast } from "../../../kit/toast.svelte.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findProject, projectName } from "../../../lib/tasks.ts";
  import Labelled from "./Labelled.svelte";

  /** The server: a new task or goal for the node of a project. */
  let { project, onclose }: { project: string; onclose: () => void } = $props();
  const { store, api } = getPanel();
  const RELOAD_MS = 600;

  const projects = untrack(() => (store.state?.projects ?? []).filter((one) => !one.error));
  const first = untrack(() => findProject(store.state, project)) ?? projects[0];
  let key = $state(first?.key ?? "");
  let title = $state("");
  let text = $state("");
  let kind = $state<"task" | "goal">("task");
  let rounds = $state(10);
  let design = $state(false);
  /** The design stage needs a preview of the interface in the settings of the project. */
  const canDesign = $derived(!!projects.find((one) => one.key === key)?.can_design);

  async function submit(): Promise<string | void> {
    const task = { title: title.trim(), text: text.trim() };
    if (!task.title || !task.text) return T("Нужны название и текст задачи.", "A title and the task text are needed.");
    await api.action({ action: "enqueue", project: key, value: kind === "goal" ? { ...task, kind, goal_rounds: rounds } : design && canDesign ? { ...task, design } : task });
    toast(kind === "goal" ? T("Цель поставлена", "Goal given") : T("Задача поставлена", "Task given"));
    setTimeout(store.load, RELOAD_MS);
  }
</script>

<Dialog title={T(`Новая задача в ${first?.name}`, `New task in ${first?.name}`)} submit={T("Дать задачу", "Give the task")} ready={!!key} {onclose} onsubmit={submit}>
  {#if projects.length > 1}
    <Labelled label={T("Проект", "Project")}>
      <select bind:value={key}>{#each projects as one (one.key)}<option value={one.key}>{projectName(one)}</option>{/each}</select>
    </Labelled>
  {/if}
  <Labelled label={T("Название", "Title")}><input bind:value={title} maxlength="200" autocomplete="off" data-autofocus /></Labelled>
  <Labelled label={T("Что сделать", "What to do")}><textarea bind:value={text} rows="6"></textarea></Labelled>
  <div class="kind">
    {T("Тип", "Type")}
    <Choices label={T("Тип", "Type")} value={kind} onchange={(value) => (kind = value)} options={[{ value: "task", label: T("Задача", "Task") }, { value: "goal", label: T("Цель", "Goal") }]} />
  </div>
  {#if kind === "task"}
    <div class="design">
      <Checkbox bind:checked={() => design && canDesign, (on) => (design = on)} disabled={!canDesign} aria-describedby="design-hint">{T("Сначала дизайн интерфейса", "Interface design first")}</Checkbox>
      <p class="hint" id="design-hint">
        {canDesign
          ? T("Дизайнер сделает интерфейс в предпросмотре проекта; планировщик начнёт, когда вы его примете.", "The designer makes the interface in the project's preview; the planner starts when you accept it.")
          : T("В настройках проекта не задан предпросмотр интерфейса", "The project has no UI preview setting")}
      </p>
    </div>
  {:else}
    <label class="rounds">
      {T("Кругов не больше", "Rounds at most")}
      <select bind:value={rounds}>{#each [5, 10, 20] as option (option)}<option value={option}>{option}</option>{/each}</select>
    </label>
    <p class="goal">
      {T("Сессия цели будет ставить задачи кругами и сама одобрять их планы — без вас, хоть ночью. После каждого круга она решает: следующий круг, цель достигнута или нужен человек. Вас позовут только в последнем случае.",
        "The goal session queues tasks in rounds and approves their plans itself — without you, even at night. After each round it decides: the next round, the goal is reached, or a human is needed. You are called only in the last case.")}
    </p>
  {/if}
  <p class="hint">{T("Задача уйдёт планировщику ноды. Ctrl+Enter — отправить.", "The task goes to the node's planner. Ctrl+Enter sends it.")}</p>
</Dialog>

<style>
  .kind { display: flex; flex-direction: column; gap: 6px; font-size: 12.5px; font-weight: 600; }
  .design { display: flex; flex-direction: column; gap: 2px; }
  .design .hint { margin: 0 0 0 33px; font-size: 12.5px; }
  .rounds { display: flex; align-items: center; gap: 10px; font-size: 12.5px; font-weight: 600; }
  .rounds select { font-size: 13.5px; font-weight: 400; padding: 6px 10px; }
  .goal { padding: 10px 12px; border-radius: 8px; background: var(--goal-soft); color: var(--goal-ink); font-size: 12.5px; }
  .hint { color: var(--muted); font-size: 13px; }
</style>
