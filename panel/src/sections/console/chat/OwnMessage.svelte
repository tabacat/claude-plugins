<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import { clock, time } from "../../../lib/format.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import Field from "./Field.svelte";
  import Typed from "./Typed.svelte";

  /** A message of the user in the feed. When its answer was stopped, the user can change it and send it again from its place. */
  interface Props {
    text: string;
    /**
     * What a change does. `rewind`: the agent forgets the message and its stopped answer. `correction`: it keeps both and gets the new text after
     * them. Absent: the message cannot be changed.
     */
    edit?: "rewind" | "correction";
    /** The message replaces an earlier one, in the same two ways. */
    replaces?: "rewind" | "correction";
    /** The text that the user is changing; null: nothing is being changed. */
    draft?: string | null;
    saving?: boolean;
    onedit?: () => void;
    oncancel?: () => void;
    onsave?: () => void;
    /** The agent has not got the message yet: the user can take it back. `taking`: a message is on its way back. */
    ontakeback?: (() => void) | undefined;
    taking?: boolean;
    /** The usage limit holds the message back. `at`: when it goes by itself; null: only the user can send it now. */
    limit?: { at: string | null } | null | undefined;
    onsendnow?: (() => void) | undefined;
    sending?: boolean;
  }
  let {
    text, edit, replaces, draft = $bindable(null), saving = false, onedit, oncancel, onsave, ontakeback, taking = false, limit, onsendnow, sending = false,
  }: Props = $props();
  const ready = $derived(!saving && !!draft?.trim());
  /** The limit of a week can end on another day. */
  const sentAt = (at: string) => {
    const today = new Date(at).toDateString() === new Date().toDateString();
    return `${today ? T("в", "at") : time(at) + T(" в", " at")} ${clock(at)}`;
  };

  function keydown(event: KeyboardEvent) {
    if (event.isComposing) return;
    if (event.key === "Escape") {
      event.preventDefault();
      event.stopPropagation();
      if (!saving) oncancel?.();
    } else if (event.key === "Enter" && !event.shiftKey) {
      event.preventDefault();
      if (ready) onsave?.();
    }
  }
  /** The caret stands after the last letter. */
  function focus(node: HTMLElement) {
    const area = node.querySelector("textarea")!;
    area.focus();
    area.setSelectionRange(area.value.length, area.value.length);
  }
</script>

{#if draft !== null}
  <div class="editor" role="group" aria-label={T("Правка сообщения", "Editing the message")} {@attach focus}>
    <Field lines={2} disabled={saving} aria-label={T("Текст сообщения", "Text of the message")} bind:value={draft} onkeydown={keydown} />
    <div class="row">
      <span class="note">{edit === "correction"
        ? T("Агент помнит прежний вариант: новый текст уйдёт как поправка к нему.", "The agent remembers the earlier version: the new text goes as a correction of it.")
        : T("Агент забудет прежний вариант и прерванный ответ. Изменённые файлы останутся.",
          "The agent forgets the earlier version and the stopped answer. Changed files stay.")}</span>
      <span class="actions">
        <Button size="s" variant="quiet" disabled={saving} onclick={oncancel}>{T("Отмена", "Cancel")}</Button>
        <Button size="s" variant="primary" disabled={!ready} onclick={onsave}>{saving ? T("Отправляю…", "Sending…") : T("Отправить", "Send")}</Button>
      </span>
    </div>
  </div>
{:else}
  <div class="message">
    <div class="bubble"><Typed {text} /></div>
    {#if edit || replaces || ontakeback || limit}
      <div class="under">
        {#if limit}
          <span>{limit.at
            ? T("Лимит использования. Отправится", "Usage limit. Will be sent") + " " + sentAt(limit.at)
            : T("Лимит всё ещё действует", "The limit is still in force")}</span>
          {#if onsendnow}<button type="button" disabled={sending} onclick={onsendnow}>{T("Отправить сейчас", "Send now")}</button>{/if}
        {/if}
        {#if replaces}<span>{replaces === "rewind" ? T("Изменено", "Edited") : T("Поправка к прежнему сообщению", "Corrects the earlier message")}</span>{/if}
        {#if edit}<button type="button" onclick={onedit}>{T("Изменить", "Edit")}</button>{/if}
        {#if ontakeback}
          <button type="button" disabled={taking} onclick={ontakeback}
            title={T("Вернуть текст в поле ввода", "Return the text into the input field")}>{T("Отозвать", "Take back")}</button>
        {/if}
      </div>
    {/if}
  </div>
{/if}

<style>
  .message { display: flex; flex-direction: column; align-items: flex-end; gap: 4px; }
  .bubble {
    max-width: 82%; background: color-mix(in srgb, var(--ink) 11%, transparent); color: var(--ink); border-radius: 14px 14px 4px 14px; padding: 8px 12px;
    overflow-wrap: anywhere; --md-fill: color-mix(in srgb, var(--ink) 9%, transparent); --md-line: color-mix(in srgb, var(--ink) 35%, transparent);
  }
  .under { display: flex; flex-wrap: wrap; justify-content: flex-end; align-items: center; gap: 0 8px; font-size: 11.5px; color: var(--muted); }
  .under button { border: 0; padding: 2px 6px; margin-right: -2px; border-radius: 6px; background: transparent; color: var(--ink-2); font: inherit; font-size: 12px; cursor: pointer; }
  .under button:hover:enabled { background: var(--soft-hover); color: var(--ink); }
  .under button:disabled { opacity: .5; cursor: default; }
  .editor {
    align-self: flex-end; box-sizing: border-box; width: 100%; max-width: 640px; display: flex; flex-direction: column; gap: 8px; padding: 10px 8px 8px;
    background: var(--surface); border-radius: 14px; box-shadow: 0 0 0 1px var(--line-strong);
  }
  .row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; padding-left: 6px; }
  .note { flex: 1 1 220px; min-width: 0; font-size: 12px; line-height: 1.4; color: var(--muted); }
  .actions { display: flex; gap: 6px; margin-left: auto; }
</style>
