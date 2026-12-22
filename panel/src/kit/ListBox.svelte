<script lang="ts" module>
  export interface ListOption {
    value: string;
    label: string;
    group?: string;
  }
</script>

<script lang="ts">
  import { tick } from "svelte";
  import Icon from "./Icon.svelte";

  /** One of many options: a button with a list under it. `search` adds a filter field; with `free` Enter takes its text as it is. */
  interface Props {
    label: string;
    options: ListOption[];
    value: string;
    onchange: (value: string) => void;
    placeholder?: string;
    search?: string;
    free?: boolean;
    empty?: string;
    mono?: boolean;
    warn?: boolean;
  }
  let { label, options, value, onchange, placeholder = "", search, free = false, empty = "", mono = false, warn = false }: Props = $props();

  let open = $state(false);
  let query = $state("");
  let active = $state(0);
  let wrap: HTMLElement;
  let button: HTMLButtonElement;
  const id = $props.id();

  const shown = $derived(options.filter((option) => `${option.label} ${option.value}`.toLowerCase().includes(query.trim().toLowerCase())));
  const text = $derived(options.find((option) => option.value === value)?.label ?? (value || placeholder));

  async function show() {
    query = "";
    active = Math.max(0, options.findIndex((option) => option.value === value));
    open = true;
    await tick();
    wrap.querySelector<HTMLElement>("input, [role=listbox]")?.focus();
    reveal();
  }

  function hide(back: boolean) {
    open = false;
    if (back) button.focus();
  }

  function pick(next: string) {
    hide(true);
    if (next !== value) onchange(next);
  }

  const reveal = () => wrap.querySelector("[data-active]")?.scrollIntoView({ block: "nearest" });

  async function move(to: number) {
    active = Math.max(0, Math.min(shown.length - 1, to));
    await tick();
    reveal();
  }

  function keydown(event: KeyboardEvent) {
    if (!open) return;
    if (event.key === "Escape") {
      event.stopPropagation();
      hide(true);
    } else if (event.key === "ArrowDown") void move(active + 1);
    else if (event.key === "ArrowUp") void move(active - 1);
    else if (event.key === "Enter") {
      const typed = query.trim();
      if (shown[active]) pick(shown[active].value);
      else if (free && typed) pick(typed);
    } else return;
    event.preventDefault();
  }

  const outside = (event: Event) => {
    if (open && !wrap.contains(event.target as Node)) hide(false);
  };
</script>

<svelte:window onmousedown={outside} onfocusin={outside} />

{#snippet list()}
  {#each shown as option, index (option.value)}
    {#if option.group && option.group !== shown[index - 1]?.group}<div class="group" role="presentation">{option.group}</div>{/if}
    <!-- svelte-ignore a11y_click_events_have_key_events -->
    <div class={["option", mono && "mono", index === active && "active"]} role="option" tabindex="-1" id="{id}-{index}" aria-selected={option.value === value}
      data-active={index === active ? "" : undefined} onmousemove={() => (active = index)} onclick={() => pick(option.value)}>
      <span>{option.label}</span>{#if option.value === value}<Icon name="check" size={14} />{/if}
    </div>
  {/each}
{/snippet}

<!-- svelte-ignore a11y_no_static_element_interactions -->
<div class="wrap" bind:this={wrap} onkeydown={keydown}>
  <button type="button" class={["button", mono && "mono", warn && "warn"]} aria-haspopup="listbox" aria-expanded={open} aria-label="{label}: {text}" bind:this={button}
    onclick={() => (open ? hide(true) : show())}><span>{text}</span><i><Icon name="chevron" size={12} /></i></button>
  {#if open}
    <div class="pop">
      {#if search}
        <input type="text" role="combobox" aria-expanded="true" aria-controls="{id}-list" aria-activedescendant={shown.length ? `${id}-${active}` : undefined}
          aria-label={search} placeholder={search} bind:value={query} oninput={() => (active = 0)} />
        <div class="list" role="listbox" id="{id}-list" aria-label={label}>{@render list()}</div>
      {:else}
        <div class="list" role="listbox" id="{id}-list" tabindex="0" aria-label={label} aria-activedescendant="{id}-{active}">{@render list()}</div>
      {/if}
      {#if !shown.length && empty}<p>{empty}</p>{/if}
    </div>
  {/if}
</div>

<style>
  .wrap { position: relative; display: inline-block; max-width: 100%; }
  .button {
    font: inherit; display: flex; align-items: center; gap: 10px; height: 32px; min-width: min(240px, 100%); max-width: min(360px, 100%);
    padding: 0 10px 0 12px; border-radius: 8px; border: 1px solid var(--line-strong); background: var(--surface); color: var(--ink); text-align: left; cursor: pointer;
  }
  .button:hover { border-color: var(--st-off); }
  .button span { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 13px; }
  .button.mono span { font-family: var(--mono); font-size: 12.5px; }
  .button.warn span { color: var(--st-warn); }
  .button i { color: var(--muted); transform: rotate(90deg); }
  .pop {
    position: absolute; z-index: 30; top: calc(100% + 4px); left: 0; width: 340px; max-width: calc(100vw - 32px); background: var(--surface);
    border-radius: 10px; box-shadow: var(--sh-pop); padding: 6px;
  }
  input { width: 100%; height: 32px; padding: 0 10px; margin-bottom: 4px; }
  .list { max-height: 280px; overflow-y: auto; outline: none; }
  .group { font-size: 11.5px; font-weight: 600; color: var(--faint); padding: 8px 8px 4px; text-transform: uppercase; letter-spacing: .04em; }
  .option { font-size: 13px; display: flex; align-items: center; gap: 8px; padding: 7px 8px; border-radius: 6px; cursor: pointer; }
  .option.mono { font-family: var(--mono); font-size: 12.5px; }
  .option span { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  .option.active { background: var(--row-hover); }
  .option[aria-selected="true"] { background: var(--menu-focus); font-weight: 500; }
  .option :global(svg) { color: var(--run); }
  p { margin: 0; font-size: 13px; color: var(--muted); padding: 10px 8px; }
</style>
