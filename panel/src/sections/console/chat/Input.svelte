<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import Glyph from "../Glyph.svelte";
  import Attachment from "./Attachment.svelte";
  import type { Chat } from "./chat.svelte.ts";

  /** The message to the session. An ended session has a button that continues it instead; a read-only one, a line that says so. */
  let { chat }: { chat: Chat } = $props();
  let picker = $state<HTMLInputElement>();
  const none = $derived(chat.phase === "none");
  const placeholder = $derived(none ? T("Сессии ещё нет — писать можно, когда она начнётся", "No session yet — you can write once it starts")
    : chat.pending ? T("Свой ответ на вопрос сессии…", "Your own answer to the session's question…")
    : T("Сообщение в сессию…", "Message to the session…"));

  function keydown(event: KeyboardEvent) {
    if (event.key !== "Enter" || event.shiftKey || event.isComposing) return;
    event.preventDefault();
    void chat.send();
  }
  /** The field is as high as its text, up to the `max-height`; then it scrolls. */
  function grow(field: HTMLTextAreaElement) {
    const fit = () => {
      field.style.height = "auto";
      field.style.height = `${field.scrollHeight}px`;
    };
    $effect(() => {
      void chat.text;
      fit();
    });
    // Another width wraps the text in another way; a hidden chat has no width until it shows.
    let width = 0;
    let frame = 0;
    const observer = new ResizeObserver(() => {
      if (field.clientWidth === width) return;
      width = field.clientWidth;
      cancelAnimationFrame(frame);
      frame = requestAnimationFrame(fit);
    });
    observer.observe(field);
    return () => {
      observer.disconnect();
      cancelAnimationFrame(frame);
    };
  }
  function addFiles(event: Event & { currentTarget: HTMLInputElement }) {
    chat.files = [...chat.files, ...(event.currentTarget.files ?? [])];
    event.currentTarget.value = ""; // the same file can be picked again
  }
  function paste(event: ClipboardEvent) {
    const images = [...(event.clipboardData?.files ?? [])].filter((file) => file.type.startsWith("image/"));
    // office programs put a picture of the copied text next to the text: the user wants the text
    if (!images.length || event.clipboardData!.getData("text/plain")) return;
    event.preventDefault();
    chat.files = [...chat.files, ...images];
  }
</script>

{#if chat.readOnly}
  {#if chat.phase !== "gone"}
    <div class="box ended"><span>{T("Ревьюера ведёт очередь: здесь только просмотр", "The queue leads the reviewer: view only")}</span></div>
  {/if}
{:else if chat.ended}
  <div class="box ended">
    <span>{T("Сессия завершена", "The session has ended")}</span>
    <Button size="s" disabled={chat.sending} onclick={() => void chat.resume()}>{T("Продолжить сессию", "Continue the session")}</Button>
  </div>
{:else if chat.phase !== "gone"}
  <div class="box">
    {#if chat.files.length}
      <div class="files">
        {#each chat.files as file (file)}
          <Attachment {file} onremove={() => (chat.files = chat.files.filter((other) => other !== file))} />
        {/each}
      </div>
    {/if}
    <textarea rows="2" disabled={none} {placeholder} aria-label={T("Сообщение в сессию", "Message to the session")} bind:value={chat.text} onkeydown={keydown}
      onpaste={paste} {@attach grow}></textarea>
    <div class="row">
      <button type="button" class="square attach" disabled={none} onclick={() => picker?.click()} aria-label={T("Приложить файл", "Attach a file")}
        title={T("Приложить файл", "Attach a file")}><Glyph name="attach" /></button>
      <input type="file" multiple hidden bind:this={picker} onchange={addFiles} />
      <span class="hint">{T("Enter — отправить · Shift+Enter — новая строка", "Enter — send · Shift+Enter — new line")}</span>
      {#if chat.running}
        <button type="button" class="square stop" onclick={() => void chat.interrupt()} aria-label={T("Остановить ход", "Stop the turn")}
          title={T("Остановить ход", "Stop the turn")}><i></i></button>
      {/if}
      <button type="button" class="square send" disabled={none || chat.sending || (!chat.text.trim() && !chat.files.length)} onclick={() => void chat.send()}
        aria-label={T("Отправить", "Send")} title={T("Отправить", "Send")}><Glyph name="send" /></button>
    </div>
  </div>
{/if}

<style>
  /* The frame is round, the text field in it is not: the padding keeps the field out of the corners, so they cut no text. */
  .box {
    margin: 0 14px 6px; background: var(--surface); border-radius: 16px; box-shadow: 0 0 0 1px var(--line-strong); padding: 10px 8px 8px; display: flex;
    flex-direction: column; gap: 4px;
  }
  .ended { flex-direction: row; align-items: center; justify-content: space-between; gap: 10px; padding: 10px 14px; font-size: 13px; color: var(--muted); }
  textarea {
    flex: none; border: 0; border-radius: 0; outline: 0; resize: none; font-size: 13.5px; line-height: 1.5; background: transparent; min-height: 2lh; max-height: 10lh;
    padding: 0 6px;
  }
  textarea:disabled { color: var(--muted); }
  .row { display: flex; align-items: center; gap: 6px; }
  .hint { flex: 1; min-width: 0; font-size: 11.5px; color: var(--faint); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  button { font: inherit; padding: 0; cursor: pointer; }
  .square { flex: none; width: 30px; height: 30px; border-radius: 8px; border: 0; display: inline-flex; align-items: center; justify-content: center; }
  .square:disabled { opacity: .45; cursor: not-allowed; }
  .attach { background: transparent; color: var(--muted); }
  .attach:hover:enabled { background: var(--soft-hover); color: var(--ink); }
  .send { background: var(--ink); color: var(--surface); }
  .send:disabled { background: var(--line-strong); }
  .stop { border: 1px solid var(--line-strong); background: var(--surface); }
  .stop:hover { background: var(--surface-2); }
  .stop i { width: 10px; height: 10px; border-radius: 2px; background: var(--ink); }
  .files { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 6px; max-height: 170px; overflow-y: auto; padding: 1px 6px; }
</style>
