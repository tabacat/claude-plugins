<script lang="ts">
  import { onMount, tick } from "svelte";
  import Button from "../../kit/Button.svelte";
  import Choices from "../../kit/Choices.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { lastPart, preview, problem, roleName, ROLES } from "./folders.ts";
  import type { Folder, FolderRole } from "./types.ts";

  /** A new folder, or a change of the folder `name`. The values of the window get it only in `onaccept`. */
  interface Props {
    name: string;
    /** The draft: this form changes it. */
    folder: Folder;
    others: Folder[];
    onaccept: () => void;
    oncancel: () => void;
  }
  let { name, folder = $bindable(), others, onaccept, oncancel }: Props = $props();
  const { desktop } = getPanel();
  const reason = $derived(problem(folder, others));
  let path: HTMLInputElement;
  let label: HTMLInputElement;
  onMount(() => path.focus());

  async function browse(): Promise<void> {
    const picked = await desktop!.pickFolder!().catch(() => null); // the path can still be typed
    if (!picked) return;
    folder.path = picked;
    if (!folder.label.trim()) folder.label = lastPart(picked);
    await tick();
    label?.focus();
  }

  function toggle(role: FolderRole): void {
    const on = folder.roles.includes(role);
    folder.roles = ROLES.filter((other) => (other === role ? !on : folder.roles.includes(other)));
  }

  function keydown(event: KeyboardEvent): void {
    if (event.key === "Escape") {
      event.stopPropagation(); // the window stays
      oncancel();
    } else if (event.key === "Enter" && event.target instanceof HTMLInputElement) {
      if (!reason) onaccept();
    } else return;
    event.preventDefault();
  }
</script>

<!-- svelte-ignore a11y_no_noninteractive_element_interactions -->
<div class="form" role="group" aria-label={name ? T(`Изменить папку ${name}`, `Edit the folder ${name}`) : T("Новая папка", "New folder")} onkeydown={keydown}>
  <div class="title">{name ? T(`Папка «${name}»`, `Folder “${name}”`) : T("Подключить папку", "Attach a folder")}</div>
  <div class="line">
    <span class="key">{T("Путь", "Path")}</span>
    <input class="path" type="text" placeholder={T("C:\\папка или ~/папка", "C:\\folder or ~/folder")} aria-label={T("Путь к папке", "Folder path")} spellcheck="false" autocomplete="off"
      bind:value={folder.path} bind:this={path} />
    {#if desktop?.pickFolder}<Button onclick={browse}>{T("Выбрать…", "Choose…")}</Button>{/if}
  </div>
  <div class="line">
    <span class="key">{T("Метка", "Label")}</span>
    <input class="label" type="text" placeholder={T("например: UI", "for example: UI")} aria-label={T("Метка папки", "Folder label")} spellcheck="false" autocomplete="off"
      bind:value={folder.label} bind:this={label} />
    <span class="hint">{T("Коротко: так папка подписана на странице проекта и в задачах.", "Short: this is how the folder is named on the project page and in tasks.")}</span>
  </div>
  <div class="line top">
    <span class="key">{T("Описание", "Description")}</span>
    <textarea rows="2" placeholder={T("Что в папке и когда сессии к ней обращаться", "What is in the folder and when sessions should look at it")} aria-label={T("Описание папки", "Folder description")}
      bind:value={folder.description}></textarea>
  </div>
  <div class="line">
    <span class="key">{T("Доступ", "Access")}</span>
    <Choices label={T("Доступ сессий к папке", "Session access to the folder")} value={folder.access} onchange={(access) => (folder.access = access)}
      options={[{ value: "read", label: T("Только чтение", "Read-only") }, { value: "write", label: T("Чтение и запись", "Read and write") }]} />
  </div>
  <div class="line">
    <span class="key">{T("Кто получает", "Receives")}</span>
    <div class="roles" role="group" aria-label={T("Какие сессии получают папку", "Which sessions receive the folder")}>
      {#each ROLES as role (role)}<button type="button" aria-pressed={folder.roles.includes(role)} onclick={() => toggle(role)}>{roleName(role)}</button>{/each}
    </div>
  </div>
  <div class="preview"><div>{T("Так сессия увидит папку в задании", "This is how the session sees the folder in its task")}</div><code>{preview(folder)}</code></div>
  <div class="line">
    <Button variant="primary" disabled={reason !== ""} onclick={onaccept}>{name ? T("Сохранить", "Save") : T("Подключить", "Attach")}</Button>
    <Button onclick={oncancel}>{T("Отмена", "Cancel")}</Button>
    <span class="reason">{reason}</span>
  </div>
</div>

<style>
  .form { background: var(--surface); border-radius: 10px; box-shadow: 0 0 0 1.5px var(--link); padding: 14px 16px; display: flex; flex-direction: column; gap: 12px; }
  .title { font-size: 13.5px; font-weight: 600; }
  .line { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
  .top { align-items: flex-start; }
  .key { flex: none; width: 100px; font-size: 12.5px; color: var(--muted); }
  .top .key { padding-top: 8px; }
  input { height: 32px; padding: 0 10px; min-width: 0; }
  .path { flex: 1 1 360px; font-family: var(--mono); font-size: 12.5px; }
  .label { width: 220px; }
  .hint { font-size: 12.5px; color: var(--faint); }
  textarea { flex: 1 1 360px; min-width: 0; resize: vertical; padding: 7px 10px; line-height: 1.4; }
  .roles { display: flex; flex-wrap: wrap; gap: 4px; }
  .roles button {
    font: inherit; font-size: 12.5px; line-height: 1; height: 30px; padding: 0 10px; border-radius: 6px; background: var(--surface); border: 1px solid var(--line-strong);
    color: var(--ink-2); font-weight: 500; cursor: pointer;
  }
  .roles button:hover { background: var(--row-hover); }
  .roles button[aria-pressed="true"] { background: var(--st-badge); border-color: var(--run); color: var(--seg-on-ink); font-weight: 600; }
  .preview { background: var(--row-soft); border-radius: 8px; padding: 8px 12px; font-size: 12px; color: var(--faint); }
  code { display: block; margin-top: 3px; font-size: 12px; line-height: 1.5; color: var(--ink); overflow-wrap: anywhere; white-space: pre-wrap; }
  .reason { font-size: 12.5px; color: var(--st-warn); }
</style>
