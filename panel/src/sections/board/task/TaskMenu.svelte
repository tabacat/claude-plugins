<script lang="ts">
  import Menu, { type MenuItem } from "../../../kit/Menu.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project, Task } from "../../../lib/types.ts";
  import { terminalSession } from "../model/steps.ts";
  import { type MenuAction, menuActions } from "../model/tasks.ts";
  import { boardOf } from "../state.svelte.ts";

  let { project, task }: { project: Project; task: Task } = $props();
  const panel = getPanel();
  const { actions } = panel;
  const board = boardOf(panel);

  const target = $derived({ project: project.key, id: task.id });
  const terminal = $derived(terminalSession(task, board.access));

  /** The browser asks for the files first; without a choice there is no window. */
  function pickFiles(): void {
    const { project: key, id } = target;
    const input = document.createElement("input");
    input.type = "file";
    input.multiple = true;
    input.onchange = () => {
      const files = [...(input.files ?? [])];
      if (files.length) board.dialog = { kind: "files", project: key, task: id, files };
    };
    input.click();
  }

  function item(action: MenuAction): MenuItem {
    const { project: key, id } = target;
    const busy = actions.isBusy(key, id);
    const ask = (kind: "paths" | "after" | "amend" | "cancel") => () => void (board.dialog = { kind, project: key, task: id });
    switch (action) {
      case "reviewer":
        return { label: T("Ревьюер", "Reviewer"), title: T("Открыть сессию ревьюера opencode в терминале", "Open the opencode reviewer session in a terminal"), run: () => void actions.act({ action: "open_reviewer", ...target }) };
      case "terminal":
        return {
          label: T("Во внешнем терминале", "In an external terminal"),
          title: T("Открыть текущую сессию в Windows Terminal", "Open the current session in Windows Terminal"),
          run: () => void actions.act({ action: "open_session", ...target, sid: terminal, external: true }),
        };
      case "paths":
        return {
          label: T("Разрешить пути…", "Allow paths…"),
          title: [T("Задаче нужен защищённый путь", "The task needs a protected path"), task.wants_paths?.join(", ")].filter(Boolean).join(": "),
          run: ask("paths"),
        };
      case "after":
        return {
          label: T("После…", "After…"),
          title: T("Начать задачу после другой", "Start the task after another one") + (task.depends_on?.length ? T(". Сейчас ждёт: ", ". Now waits for: ") + task.depends_on.join(", ") : ""),
          run: ask("after"),
        };
      case "files":
        return {
          label: T("Добавить файлы…", "Add files…"),
          title: T("Приложить файлы с этого компьютера: они лягут в папку задачи, а её сессия получит их пути", "Attach files from this computer: they go to the task folder, and its session gets their paths"),
          run: pickFiles,
        };
      case "amend":
        return {
          label: T("Дополнить…", "Amend…"),
          title: T("Добавить правку к идущей задаче", "Add a change to the running task"),
          ...(task.amend_pending ? { meta: T(`${task.amend_pending} ждёт`, `${task.amend_pending} pending`) } : {}),
          run: ask("amend"),
        };
      case "pause":
        return {
          label: T("Пауза", "Pause"),
          title: T("Поставить задачу на паузу: очередь не запускает и не будит её сессии, идущий ход доработает", "Pause the task: the queue does not start or wake its sessions, a running turn finishes"),
          disabled: busy,
          run: () => void actions.act({ action: "hold", ...target }),
        };
      case "resume":
        return {
          label: T("Продолжить", "Resume"),
          title: T("Снять задачу с паузы: очередь продолжит её с того же места", "Resume the task: the queue continues it from where it stopped"),
          disabled: busy,
          run: () => void actions.act({ action: "unhold", ...target }),
        };
      case "cancel":
        return { label: T("Снять", "Cancel"), title: T("Остановить сессии задачи и закрыть её PR", "Stop the task's sessions and close its PR"), danger: true, disabled: busy, run: ask("cancel") };
    }
  }

  const items = $derived(menuActions(task, board.access, terminal).flatMap((group, index): MenuItem[] => [...(index ? ["separator" as const] : []), ...group.map(item)]));
</script>

{#if items.length}<Menu {items} label={T(`Действия задачи ${task.id}`, `Task actions ${task.id}`)} />{/if}
