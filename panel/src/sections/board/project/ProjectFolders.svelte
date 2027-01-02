<script lang="ts">
  import { onDestroy } from "svelte";
  import Icon from "../../../kit/Icon.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Project, ProjectFolder } from "../../../lib/types.ts";
  import { boardOf } from "../state.svelte.ts";

  /** The folders attached to a project. The server does not know their paths and cannot open them. */
  let { project }: { project: Project } = $props();
  const board = boardOf(getPanel());

  let note = $state("");
  let timer: ReturnType<typeof setTimeout> | undefined;
  onDestroy(() => clearTimeout(timer));

  function say(text: string, ms: number): void {
    clearTimeout(timer);
    note = text;
    timer = setTimeout(() => (note = ""), ms);
  }

  async function open(folder: ProjectFolder): Promise<void> {
    const { label, path } = folder;
    if (folder.status === "missing")
      say(T(`Папки «${label}» нет по пути ${path} — задачи идут без неё. Путь меняется в настройках проекта → «Папки».`,
        `The folder “${label}” is not at ${path} — tasks go without it. Change the path in the project settings → “Folders”.`), 6000);
    else if (await board.openFolder(project.key, path ?? "")) say(T("Открыта в проводнике: ", "Opened in the file explorer: ") + path, 2500);
  }

  function hint({ status, path, description }: ProjectFolder): string {
    const missing = status === "missing";
    if (!board.access.folders) return missing ? T("Папки нет на диске ноды — задачи идут без неё", "The folder is missing on the node's disk — tasks go without it") : (description ?? "");
    const what = missing ? T("Папки нет по этому пути — сессии задач её не получат: ", "No folder at this path — task sessions will not get it: ") : T("Открыть в проводнике: ", "Open in the file explorer: ");
    return what + path + (description ? "\n" + description : "");
  }
</script>

{#snippet chip(folder: ProjectFolder, missing: boolean)}
  <Icon name={missing ? "warn" : "folder"} size={14} /><b>{folder.label}</b>
  {#if missing}<small>{T("нет на диске", "missing")}</small>{:else if folder.access === "write"}<small>{T("чтение и запись", "read and write")}</small>{/if}
{/snippet}

{#if project.folders?.length}
  <div role="group" aria-label={T("Папки проекта", "Project folders")}>
    <span class="label">{T("Папки", "Folders")}</span>
    {#each project.folders as folder, index (index)}
      {const missing = $derived(folder.status === "missing")}
      {#if board.access.folders}
        <button type="button" class={["folder", { missing }]} title={hint(folder)} onclick={() => open(folder)}
          aria-label={(missing ? T("Папка не найдена: ", "Folder not found: ") : T("Открыть папку ", "Open the folder ")) + folder.label}>{@render chip(folder, missing)}</button>
      {:else}
        <span class={["folder", { missing }]} title={hint(folder) || undefined}>{@render chip(folder, missing)}</span>
      {/if}
    {/each}
    <span class="note" role="status">{note}</span>
  </div>
{/if}

<style>
  div { flex-basis: 100%; display: flex; align-items: center; gap: 6px; flex-wrap: wrap; padding: 0 0 2px 30px; }
  .label { font-size: 12px; color: var(--faint); margin-right: 2px; }
  .folder {
    display: inline-flex; align-items: center; gap: 6px; height: 26px; padding: 0 10px; border-radius: 13px; font: inherit; font-size: 12.5px; line-height: 1;
    background: var(--surface); border: 1px solid var(--rule); color: var(--ink);
  }
  button { cursor: pointer; }
  button:hover { background: var(--row-hover); }
  button:focus-visible { outline: none; box-shadow: var(--ring); }
  b { font-weight: 600; }
  small { font-size: 11.5px; color: var(--st-warn); }
  .missing, .missing:hover { background: var(--fail-soft); border-color: var(--fail-line); color: var(--fail-text); }
  .missing small { color: var(--fail-text); }
  .note { font-size: 12px; color: var(--muted); margin-left: 4px; }
  @container board (max-width: 640px) {
    div { padding-left: 0; }
    .folder { height: auto; min-height: 24px; max-width: 100%; padding: 2px 8px; font-size: 11.5px; line-height: 1.3; }
    b { min-width: 0; overflow-wrap: anywhere; }
  }
  :global([data-phone]) div { padding-left: 0; }
  :global([data-phone]) .folder { height: auto; min-height: 26px; max-width: 100%; line-height: 1.3; }
  :global([data-phone]) button.folder { min-height: var(--tap); border-radius: 18px; }
  :global([data-phone]) b { min-width: 0; overflow-wrap: anywhere; }
</style>
