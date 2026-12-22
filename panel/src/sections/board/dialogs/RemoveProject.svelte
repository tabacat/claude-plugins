<script lang="ts">
  import { untrack } from "svelte";
  import Dialog from "../../../kit/Dialog.svelte";
  import { pl, plRu, T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findProject } from "../../../lib/tasks.ts";
  import { workingSessions } from "../model/tasks.ts";

  /** Takes a project out of the service; its tasks and folder stay. */
  let { project: key, onclose }: { project: string; onclose: () => void } = $props();
  const { store, actions } = getPanel();
  const project = untrack(() => findProject(store.state, key));
  const working = project ? workingSessions(project) : 0;
</script>

<Dialog title={T(`Убрать проект ${project?.name ?? key} из службы?`, `Remove project ${project?.name ?? key} from the service?`)} submit={T("Убрать проект", "Remove project")} danger {onclose}
  onsubmit={() => void actions.act({ action: "forget", project: key })}>
  <p class="lead">
    {T("Очередь проекта перестанет обрабатываться, задачи и PR не трогаются.", "Its queue will no longer be processed; tasks and PRs are not touched.")}
    {#if working}
      {T(
        `Сейчас в работе ${working} ${plRu(working, "сессия", "сессии", "сессий")} — ${working === 1 ? "она доделает ход и остановится" : "они доделают ход и остановятся"}.`,
        `${working} ${pl(working, "session is", "sessions are")} working now — ${working === 1 ? "it finishes its turn and stops" : "they finish their turn and stop"}.`,
      )}
    {/if}
  </p>
  <div>{T("Вернуть проект:", "To bring the project back:")} <code>aiflow up</code> {T("в его каталоге.", "in its folder.")}</div>
</Dialog>

<style>
  div { background: var(--surface-2); border-radius: 8px; padding: 10px 12px; font-size: 13px; line-height: 1.5; color: var(--muted); }
  .lead { line-height: 1.55; }
  code { font-size: 12px; }
</style>
