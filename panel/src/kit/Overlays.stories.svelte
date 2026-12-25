<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { T } from "../lib/lang.svelte.ts";
  import Button from "./Button.svelte";
  import Dialog from "./Dialog.svelte";
  import ListBox from "./ListBox.svelte";
  import Menu, { type MenuItem } from "./Menu.svelte";
  import { tip } from "./tip.ts";
  import { toast, toastError } from "./toast.svelte.ts";

  const { Story } = defineMeta({ title: "Kit/Overlays" });
  const wait = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
</script>

<script lang="ts">
  let open = $state(false);
  let failing = $state(false);
  const items: MenuItem[] = $derived([
    { label: T("Открыть PR", "Open the PR"), meta: "#12", run: () => toast(T("PR открыт", "The PR is open")) },
    { label: T("Повторить", "Retry"), disabled: true, title: T("Задача ещё идёт", "The task still runs"), run: () => undefined },
    "separator",
    { label: T("Снять", "Cancel"), danger: true, run: () => toastError(T("Не получилось", "It did not work")) },
  ]);
</script>

<Story name="Menu" asChild>
  <div class="menu"><Menu {items} label={T("Действия", "Actions")} /></div>
</Story>

<!-- A scrolling box at the bottom of the window: the menu and the list open over their buttons and are not cut. -->
<Story name="Menu and list, at the bottom" asChild>
  <div class="bottom">
    <ListBox label={T("Модель", "Model")} value="1" onchange={() => undefined} options={Array.from({ length: 12 }, (_, i) => ({ value: `${i}`, label: `Model ${i}` }))} />
    <Menu {items} label={T("Действия", "Actions")} />
  </div>
</Story>

<Story name="Tooltip" asChild>
  <div class="center"><span {@attach tip(T("Подсказка появляется сразу\nи умеет две строки", "The text appears at once\nand can have two lines"))}><Button>{T("Наведите", "Hover")}</Button></span></div>
</Story>

<Story name="Toast" asChild>
  <div class="row">
    <Button onclick={() => toast(T("Задача поставлена", "The task is queued"))}>{T("Обычное", "Plain")}</Button>
    <Button onclick={() => toast(T("Очередь на паузе", "The queue is paused"), { label: T("Отменить", "Undo"), run: () => toast(T("Отменено", "Undone")) })}>{T("С отменой", "With undo")}</Button>
    <Button onclick={() => toastError(T("Служба не отвечает", "The service does not respond"))}>{T("Ошибка", "Error")}</Button>
  </div>
</Story>

<Story name="Dialog" asChild>
  <div class="row">
    <Button onclick={() => (open = true)}>{T("Открыть", "Open")}</Button>
    <Button onclick={() => (failing = true)}>{T("Открыть с ошибкой", "Open with an error")}</Button>
  </div>
  {#if open}
    <Dialog title={T("Снять задачу add-search?", "Cancel the task add-search?")} submit={T("Снять", "Cancel the task")} danger cancel={T("Не снимать", "Keep it")}
      onclose={() => (open = false)} onsubmit={() => wait(400).then(() => undefined)}>
      <p>{T("Ветка и PR останутся.", "The branch and the PR stay.")}</p>
    </Dialog>
  {/if}
  {#if failing}
    <Dialog title={T("Ответить", "Answer")} submit={T("Отправить", "Send")} onclose={() => (failing = false)}
      onsubmit={() => wait(400).then(() => T("Сессия уже закончилась", "The session has already ended"))}>
      <textarea rows="4" aria-label={T("Ответ", "Answer")}></textarea>
    </Dialog>
  {/if}
</Story>

<Story name="Dialog, open" asChild>
  <Dialog title={T("Добавить проект", "Add a project")} submit={T("Добавить", "Add")} ready={false} onclose={() => undefined}>
    <p>{T("Кнопка ждёт выбора папки.", "The button waits for a folder.")}</p>
  </Dialog>
</Story>

<style>
  .menu { width: 260px; display: flex; justify-content: flex-end; min-height: 220px; }
  .bottom { position: fixed; inset: auto 0 0; padding: 8px; overflow: auto; display: flex; justify-content: space-between; border-top: 1px solid var(--line); }
  .center { padding: 60px 120px; }
  .row { display: flex; gap: 10px; }
</style>
