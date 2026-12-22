<script lang="ts" module>
  export type ChipKind =
    | "plain" | "pill" | "goal" | "holds" | "serve"
    | "pr-open" | "pr-draft" | "pr-merged" | "pr-closed"
    | "dep-run" | "dep-wait" | "dep-fail" | "dep-hold" | "dep-done" | "dep-none"
    | "queue-on" | "queue-paused" | "queue-none";
</script>

<script lang="ts">
  import type { Snippet } from "svelte";
  import type { HTMLAttributes } from "svelte/elements";

  /** A link with `href`, a button with `onclick`, else plain text. `on` marks the chip whose tasks are highlighted. */
  interface Props extends HTMLAttributes<HTMLElement> {
    kind?: ChipKind;
    href?: string;
    on?: boolean;
    children: Snippet;
  }
  let { kind = "plain", href, on = false, onclick, class: extra, children, ...rest }: Props = $props();
  const classes = $derived(["chip", kind, kind.startsWith("pr-") && "pr", /^(goal|holds|serve|dep-)/.test(kind) && "pill", on && "on", extra]);
</script>

{#if href}
  <a {...rest} {href} {onclick} target="_blank" rel="noopener noreferrer" class={classes}>{@render children()}</a>
{:else if onclick}
  <button {...rest} type="button" {onclick} class={classes}>{@render children()}</button>
{:else}
  <span {...rest} class={classes}>{@render children()}</span>
{/if}

<style>
  .chip {
    display: inline-flex; align-items: center; gap: 4px; white-space: nowrap; border: 0; font: inherit; line-height: 1.35; text-decoration: none;
    border-radius: 6px; padding: 3px 8px; font-size: 12px; font-weight: 500; color: var(--ink-2); background: var(--surface-2);
  }
  button.chip { cursor: pointer; }
  button.chip:hover { filter: brightness(.96); }
  .on { outline: 2px solid var(--ink); outline-offset: 1px; }
  .pill { border-radius: 9px; padding: 1px 8px; font-size: 11.5px; font-weight: 400; }
  .pr { padding: 5px 12px; min-height: 30px; font-size: 13.5px; font-weight: 600; background: var(--pr-open); color: var(--on-pr); }
  .pr-draft { background: var(--pr-draft); color: var(--pr-draft-ink); }
  .pr-merged { background: var(--pr-merged); }
  .pr-closed { background: var(--pr-closed); }
  a.pr:hover { filter: brightness(1.08); }
  .goal { background: var(--goal-fill); color: var(--goal-text); }
  .holds { background: var(--surface); box-shadow: inset 0 0 0 1px var(--track); }
  .serve { background: var(--serve-fill); color: var(--w-run); font-weight: 400; }
  .dep-run { background: var(--run); color: var(--on-run); }
  .dep-wait { background: var(--wait-fill); color: var(--w-wait); box-shadow: inset 0 0 0 1px var(--wait-ring); }
  .dep-fail { background: var(--fail-fill); color: var(--fail-text); box-shadow: inset 0 0 0 1px var(--fail-ring); }
  .dep-hold { background: var(--hold-a); }
  .dep-done { background: var(--step); color: var(--muted); }
  .dep-none { background: var(--surface); box-shadow: inset 0 0 0 1px var(--line-strong); }
  .queue-on, .queue-paused, .queue-none { border-radius: 10px; padding: 3px 9px; font-size: 12.5px; font-weight: 400; }
  .queue-on { background: var(--ok-fill); color: var(--ok-text); }
  .queue-paused { background: var(--wait-fill); color: var(--wait-text); }
</style>
