<script lang="ts">
  import { onMount } from "svelte";
  import Button from "../../kit/Button.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { tools, type NewTool } from "./tools.svelte.ts";

  /** A CLI that aiflow does not know: the commands that run it. */
  let { onclose }: { onclose: () => void } = $props();
  const list = tools(getPanel());

  const tool = $state<NewTool>({ name: "", run: "", models: "", resume: "", session_re: "" });
  let refused = $state.raw<{ message: string; field: string | undefined } | null>(null);
  let busy = $state(false);
  let first: HTMLInputElement;
  onMount(() => first.focus());

  async function add(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    if (busy || !tool.name.trim() || !tool.run.trim()) return;
    busy = true;
    refused = await list.add($state.snapshot(tool));
    busy = false;
    if (!refused) onclose();
  }

  const invalid = (field: keyof NewTool) => refused?.field === field;
</script>

{#snippet command(field: Exclude<keyof NewTool, "name">, label: string, placeholder: string)}
  <label for="new-tool-{field}">{label}</label>
  <input id="new-tool-{field}" class="command" spellcheck="false" autocomplete="off" {placeholder} aria-invalid={invalid(field)} bind:value={tool[field]} />
{/snippet}

<form autocomplete="off" onsubmit={add} oninput={() => (refused = null)}>
  <span class="title">{T("Другой CLI", "Another CLI")}</span>
  <div class="grid">
    <label for="new-tool-name">{T("Название", "Name")}</label>
    <input id="new-tool-name" class="name" maxlength="40" placeholder={T("Например: Aider", "For example: Aider")} aria-invalid={invalid("name")} bind:value={tool.name} bind:this={first} />
    {@render command("run", T("Команда запуска", "Run command"), "aider --model {model} --message-file {prompt}")}
    {@render command("models", T("Список моделей", "Model list"), T("необязательно: команда, которая выводит модели", "optional: a command that prints the models"))}
    {@render command("resume", T("Команда продолжения", "Continuation command"),
      T("необязательно: mycli --resume {session} --message-file {prompt}", "optional: mycli --resume {session} --message-file {prompt}"))}
    {@render command("session_re", T("id сессии в выводе (регулярное выражение)", "Session id in the output (regular expression)"), "session: ([0-9a-f-]+)")}
  </div>
  <span class="hint">{T("{model} и {prompt} aiflow подставит сам. Без команды списка модель в настройках проекта вводится вручную.",
    "aiflow fills in {model} and {prompt} itself. Without a list command the model is typed in the project settings.")}</span>
  <span class="hint">{T("С командой продолжения и выражением, группа которого находит id сессии в выводе, CLI может вести роли с сессией: id aiflow подставит в {session}.",
    "With a continuation command and the expression whose group finds the session id in the output, the CLI can run the session roles: aiflow puts the id into {session}.")}</span>
  {#if refused?.message}<span class="error" role="alert">{refused.message}</span>{/if}
  <div class="buttons">
    <Button type="submit" variant="primary" disabled={busy || !tool.name.trim() || !tool.run.trim()}>{busy ? T("Проверяю…", "Checking…") : T("Добавить и проверить", "Add and check")}</Button>
    <Button onclick={onclose}>{T("Отмена", "Cancel")}</Button>
  </div>
</form>

<style>
  form { margin-top: 12px; border: 1px dashed var(--line-strong); border-radius: 10px; padding: 14px 16px; display: flex; flex-direction: column; gap: 10px; }
  .title { font-size: 14px; font-weight: 650; }
  .grid { display: grid; grid-template-columns: 200px minmax(0, 1fr); gap: 8px 16px; align-items: center; }
  label { font-size: 13.5px; }
  input { height: 34px; padding: 0 10px; min-width: 0; }
  .name { max-width: 280px; }
  .command { font-size: 12.5px; }
  input[aria-invalid="true"] { border-color: var(--w-fail); }
  .hint { font-size: 12.5px; color: var(--muted); }
  .error { font-size: 12.5px; color: var(--w-fail); }
  .buttons { display: flex; gap: 8px; }
</style>
