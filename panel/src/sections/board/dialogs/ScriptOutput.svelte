<script lang="ts">
  import { onMount, tick, untrack } from "svelte";
  import Dialog from "../../../kit/Dialog.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findTask } from "../../../lib/tasks.ts";
  import { afterMerge } from "../model/ci.ts";

  /** What a script after the merge printed. While the script runs, the text grows. */
  let { project, task: id, index, onclose }: { project: string; task: string; index: number; onclose: () => void } = $props();
  const { store, api } = getPanel();
  const POLL_MS = 3000;
  /** So close to the end, the reader follows it. */
  const NEAR_END = 40;

  const script = () => {
    const task = findTask(store.state, project, id);
    return task && afterMerge(task)?.scripts[index];
  };
  const title = untrack(() => `${id}: ${script()?.cmd ?? "after_merge"}`);

  let output = $state.raw<{ text: string; truncated: boolean; missing?: boolean } | null>(null);
  let failure = $state("");
  let box: HTMLElement;

  onMount(() => {
    let closed = false;
    let timer: ReturnType<typeof setTimeout>;
    const read = async () => {
      const status = script()?.status;
      const last = !status || ["ok", "fail", "skip"].includes(status);
      const query = new URLSearchParams({ project, id, hook: "after_merge", index: String(index) });
      let answer = output;
      let problem = "";
      try {
        answer = await api.get(`/api/script_log?${query}`);
      } catch (error) {
        problem = (error as Error).message;
      }
      if (closed) return;
      const follow = box.scrollHeight - box.scrollTop - box.clientHeight < NEAR_END;
      output = answer;
      failure = problem;
      if (!last) timer = setTimeout(read, POLL_MS);
      await tick();
      if (follow && !closed) box.scrollTop = box.scrollHeight;
    };
    void read();
    return () => {
      closed = true;
      clearTimeout(timer);
    };
  });
</script>

<Dialog {title} width={980} tall {onclose}>
  <div class="output" bind:this={box}>
    {#if failure}
      <p>{T("Не удалось прочитать вывод: ", "Could not read the output: ")}{failure}</p>
    {:else if !output}
      <p>{T("Загрузка…", "Loading…")}</p>
    {:else}
      {#if output.truncated}<p>{T("показан конец вывода", "showing the end of the output")}</p>{/if}
      {#if output.missing}
        <p>{T("Вывод не сохранён", "No output saved")}</p>
      {:else if output.text}
        <pre>{output.text}</pre>
      {:else}
        <p>{T("Скрипт ничего не вывел", "The script printed nothing")}</p>
      {/if}
    {/if}
  </div>
</Dialog>

<style>
  .output { flex: 1; min-height: 0; overflow-y: auto; overscroll-behavior: contain; padding: 14px 20px 24px; display: flex; flex-direction: column; gap: 10px; background: var(--bg); }
  .output p { padding: 18px 0 10px; color: var(--muted); font-size: inherit; }
  pre { margin: 0; white-space: pre-wrap; word-break: break-word; font-family: var(--mono); }
</style>
