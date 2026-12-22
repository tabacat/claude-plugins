<script lang="ts">
  import { tick } from "svelte";
  import Button from "../../kit/Button.svelte";
  import { toastError } from "../../kit/toast.svelte.ts";
  import { isSilent } from "../../lib/api.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { findProject } from "../../lib/tasks.ts";
  import type { Config } from "./config.svelte.ts";
  import FolderCard from "./FolderCard.svelte";
  import FolderForm from "./FolderForm.svelte";
  import { samePath } from "./folders.ts";
  import type { Folder } from "./types.ts";

  let { config }: { config: Config } = $props();
  const { api, store } = getPanel();
  const OPENED_MS = 2500;

  const list = $derived(config.folders);
  const form = $derived(config.folderForm);
  /** The place in the list whose card is the form; none for a new folder. */
  const edited = $derived(form && form.at !== null && form.at < list.length ? form.at : null);
  const onDisk = $derived(findProject(store.state, config.project ?? "")?.folders ?? []);

  let box: HTMLElement;
  let opened = $state("");
  let timer: ReturnType<typeof setTimeout> | undefined;

  async function open(folder: Folder): Promise<void> {
    try {
      await api.action({ action: "open_attached_folder", project: config.project, value: folder.path });
    } catch (error) {
      if (!isSilent(error)) toastError((error as Error).message);
      return;
    }
    opened = folder.path;
    clearTimeout(timer);
    timer = setTimeout(() => (opened = ""), OPENED_MS);
  }

  /** The pressed button goes away with its card or form. */
  async function backToList(): Promise<void> {
    await tick();
    box.querySelector<HTMLElement>("[data-add]")?.focus();
  }
  function detach(index: number): void {
    config.detachFolder(index);
    void backToList();
  }
  function accept(): void {
    config.acceptFolder();
    void backToList();
  }
  function cancel(): void {
    config.folderForm = null;
    void backToList();
  }
</script>

{#snippet editor(name: string, others: Folder[])}
  <FolderForm {name} {others} folder={form!.folder} onaccept={accept} oncancel={cancel} />
{/snippet}

<div class="folders" bind:this={box}>
  {#each list as folder, index (folder)}
    {#if index === edited}
      {@render editor(folder.label, list.filter((other) => other !== folder))}
    {:else}
      <FolderCard {folder} disk={onDisk.find((disk) => samePath(disk.path, folder.path))} opened={opened !== "" && samePath(opened, folder.path)}
        onopen={() => open(folder)} onedit={() => config.editFolder(index)} ondetach={() => detach(index)} />
    {/if}
  {:else}
    {#if !form}<p>{T("Папок нет: сессии задач видят только репозиторий.", "No folders: task sessions see only the repository.")}</p>{/if}
  {/each}
  {#if form && edited === null}{@render editor("", list)}{/if}
  {#if !form}<div><Button onclick={() => config.editFolder(null)} data-add>{T("+ Подключить папку", "+ Attach a folder")}</Button></div>{/if}
</div>

<style>
  .folders { margin-top: 8px; display: flex; flex-direction: column; gap: 8px; max-width: 820px; }
  p { margin: 0; font-size: 13px; color: var(--faint); padding: 4px 0; }
</style>
