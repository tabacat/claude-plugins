<script lang="ts">
  import Dialog from "../../../kit/Dialog.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import Labelled from "./Labelled.svelte";

  let { project, task: id, files, onclose }: { project: string; task: string; files: File[]; onclose: () => void } = $props();
  const { actions } = getPanel();
  let note = $state("");

  /** The content in base64, as the action takes it. */
  const read = (file: File) =>
    new Promise<string>((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve(String(reader.result).replace(/^data:[^,]*,/, ""));
      reader.onerror = () => reject(reader.error);
      reader.readAsDataURL(file);
    });

  async function submit(): Promise<string | void> {
    const target = { project, id }; // the window can close while the files are read, and its props go with it
    let data;
    try {
      data = await Promise.all(files.map(async (file) => ({ name: file.name, data: await read(file) })));
    } catch (error) {
      return T("Не удалось прочитать файл: ", "Could not read a file: ") + error;
    }
    void actions.act({ action: "add_files", ...target, value: { files: data, note } });
  }
</script>

<Dialog title={T(`Файлы для ${id}`, `Files for ${id}`)} submit={T("Приложить", "Attach")} {onclose} onsubmit={submit}>
  <ul>{#each files as file, index (index)}<li>{file.name}</li>{/each}</ul>
  <p class="hint">{T("Файлы лягут в папку задачи, а её сессия получит их пути.", "The files go to the task folder, and its session gets their paths.")}</p>
  <Labelled label={T("Что с ними сделать (можно оставить пустым)", "What to do with them (may be empty)")}><textarea bind:value={note} rows="3"></textarea></Labelled>
</Dialog>

<style>
  ul { margin: 0; padding: 10px 12px; list-style: none; background: var(--surface-2); border-radius: 8px; font-size: 13px; line-height: 1.5; color: var(--muted); overflow-wrap: anywhere; }
  .hint { color: var(--muted); font-size: 13px; }
</style>
