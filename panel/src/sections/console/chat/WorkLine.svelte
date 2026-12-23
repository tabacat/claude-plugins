<script lang="ts">
  import { onMount } from "svelte";
  import type { Chat } from "./chat.svelte.ts";
  import Dots from "./Dots.svelte";
  import { currentWork } from "./feed.ts";

  /** What the current turn does and how long it has run. */
  let { chat }: { chat: Chat } = $props();
  let now = $state(Date.now());
  onMount(() => {
    const timer = setInterval(() => { now = Date.now(); }, 1000);
    return () => clearInterval(timer);
  });
  const work = $derived(currentWork(chat.events, chat.status));
  const seconds = $derived(Math.max(0, Math.round((now - Date.parse(chat.status?.turn_at ?? "")) / 1000)));
</script>

<!-- The feed is a live region: the seconds are not news. -->
<div aria-live="off">
  <Dots /><span>{work}…</span>
  {#if !Number.isNaN(seconds)}<span class="time">{Math.floor(seconds / 60)}:{String(seconds % 60).padStart(2, "0")}</span>{/if}
</div>

<style>
  div { display: flex; align-items: center; gap: 8px; padding-left: 30px; font-size: 12.5px; color: var(--muted); }
  .time { font-variant-numeric: tabular-nums; }
</style>
