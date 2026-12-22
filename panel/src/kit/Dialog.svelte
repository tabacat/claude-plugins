<script lang="ts">
  import type { Snippet } from "svelte";
  import { T } from "../lib/lang.svelte.ts";
  import Button from "./Button.svelte";
  import Icon from "./Icon.svelte";
  import { modal } from "./modal.ts";

  /**
   * A modal window. It is open while it is in the page: the owner removes it in `onclose`. With `submit` it has the row
   * of buttons: `onsubmit` may be asynchronous, a returned text is shown as an error and the window stays.
   * Not the native <dialog>: its top layer would cover the toast.
   */
  interface Props {
    title: string;
    onclose: () => void;
    submit?: string;
    danger?: boolean;
    cancel?: string;
    ready?: boolean;
    width?: number;
    onsubmit?: () => void | string | Promise<void | string>;
    children?: Snippet;
  }
  let { title, onclose, submit, danger = false, cancel, ready = true, width = 520, onsubmit, children }: Props = $props();

  let error = $state("");
  let busy = $state(false);
  const id = $props.id();

  async function send() {
    if (busy || !ready) return;
    busy = true;
    error = "";
    try {
      const problem = await onsubmit?.();
      if (problem) error = problem;
      else onclose();
    } catch (failure) {
      error = (failure as Error).message;
    } finally {
      busy = false;
    }
  }

  function keydown(event: KeyboardEvent) {
    if (event.key !== "Enter" || !(event.ctrlKey || event.metaKey) || !submit) return;
    event.preventDefault();
    void send();
  }
</script>

<!-- svelte-ignore a11y_no_static_element_interactions -->
<div class="scrim" onkeydown={keydown} {@attach modal(() => onclose())}>
  <div class="dialog" role="dialog" aria-modal="true" aria-labelledby={id} style:--w="{width}px">
    <div class="head">
      <h2 {id}>{title}</h2>
      <Button variant="icon" class="dialog-close" aria-label={T("Закрыть", "Close")} onclick={onclose}><Icon name="close" /></Button>
    </div>
    {@render children?.()}
    {#if error}<div class="error" role="alert">{error}</div>{/if}
    {#if submit}
      <div class="foot">
        <Button onclick={onclose}>{cancel ?? T("Отмена", "Cancel")}</Button>
        <Button variant={danger ? "danger" : "primary"} disabled={busy || !ready} onclick={send} data-submit>{submit}</Button>
      </div>
    {/if}
  </div>
</div>

<style>
  .scrim {
    position: fixed; inset: 0; z-index: 70; background: var(--scrim); display: flex; justify-content: center; align-items: flex-start;
    padding: min(240px, 22vh) 16px 16px; overflow-y: auto;
  }
  .dialog {
    width: min(var(--w), 100%); background: var(--surface); border-radius: 12px; box-shadow: var(--sh-dialog); padding: 22px 24px 20px;
    display: flex; flex-direction: column; gap: 14px;
  }
  .head { display: flex; align-items: flex-start; gap: 12px; }
  .head :global(.dialog-close) { padding: 4px; }
  h2 { font-size: 17px; font-weight: 700; margin: 0; flex: 1; overflow-wrap: anywhere; line-height: 1.35; }
  .dialog :global(p) { margin: 0; color: var(--ink-2); font-size: 13.5px; line-height: 1.5; }
  .error { color: var(--w-fail); font-size: 12.5px; }
  .foot { display: flex; justify-content: flex-end; gap: 8px; margin-top: 4px; }
</style>
