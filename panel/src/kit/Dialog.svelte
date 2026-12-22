<script lang="ts">
  import { onMount, type Snippet } from "svelte";
  import { T } from "../lib/lang.svelte.ts";
  import Button from "./Button.svelte";
  import Icon from "./Icon.svelte";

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
    /** The full height of the page and no padding: for a long text that scrolls inside. */
    tall?: boolean;
    /** A form that grows while it is filled in: it stands higher on the page than a question. */
    form?: boolean;
    onsubmit?: () => void | string | Promise<void | string>;
    children?: Snippet;
  }
  let { title, onclose, submit, danger = false, cancel, ready = true, width = 520, tall = false, form = false, onsubmit, children }: Props = $props();

  let box: HTMLElement;
  let error = $state("");
  let busy = $state(false);
  const id = $props.id();

  const FOCUSABLE = "a[href], button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), [tabindex='0']";
  const focusable = () => [...box.querySelectorAll<HTMLElement>(FOCUSABLE)].filter((el) => !el.closest("[hidden]"));

  onMount(() => {
    const before = document.activeElement as HTMLElement | null;
    const first = box.querySelector<HTMLElement>("[data-autofocus], textarea, input:not([type=checkbox]), select, [data-submit]:not(:disabled)") ?? focusable()[0];
    first?.focus();
    return () => before?.isConnected && before.focus();
  });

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
    if (event.key === "Escape") {
      event.stopPropagation();
      onclose();
    } else if (event.key === "Enter" && (event.ctrlKey || event.metaKey) && submit) {
      event.preventDefault();
      void send();
    } else if (event.key === "Tab") {
      const list = focusable();
      const edge = event.shiftKey ? list[0] : list.at(-1);
      if (!list.length || document.activeElement !== edge) return;
      event.preventDefault();
      (event.shiftKey ? list.at(-1) : list[0])?.focus();
    }
  }

  function outside(event: MouseEvent) {
    if (event.target !== event.currentTarget) return;
    event.preventDefault(); // else the press takes the focus away from the element that gets it back
    onclose();
  }
</script>

<!-- svelte-ignore a11y_no_static_element_interactions -->
<div class={["scrim", { tall, form }]} onkeydown={keydown} onmousedown={outside}>
  <div class="dialog" role="dialog" aria-modal="true" aria-labelledby={id} style:--w="{width}px" bind:this={box}>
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
  .dialog :global(:where(p)) { /* a window can give its paragraph another size with one class */ margin: 0; color: var(--ink-2); font-size: 13.5px; line-height: 1.5; }
  .form { padding-top: min(170px, 16vh); }
  .form .dialog { border-radius: 14px; padding: 20px 22px 18px; }
  .form .head { align-items: center; gap: 8px; }
  .form .head :global(.dialog-close) { width: 28px; height: 28px; padding: 6px; }
  .form h2 { font-weight: 650; }
  .tall { padding: 3vh 2vw; align-items: stretch; overflow: hidden; }
  .tall .dialog { padding: 0; gap: 0; overflow: hidden; }
  .tall .head { align-items: center; padding: 16px 20px; border-bottom: 1px solid var(--line); }
  .error { color: var(--w-fail); font-size: 12.5px; }
  .foot { display: flex; justify-content: flex-end; gap: 8px; margin-top: 4px; }
</style>
