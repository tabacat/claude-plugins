<script lang="ts" module>
  export type IconName =
    | "chat" | "plus" | "warn" | "close" | "chevron" | "folder" | "gear" | "to-rail" | "from-rail" | "list" | "check" | "info";
</script>

<script lang="ts">
  let { name, size = 16 }: { name: IconName; size?: number } = $props();
  const box = $derived(name === "gear" ? 24 : name === "chevron" ? 12 : 16);
</script>

<svg viewBox="0 0 {box} {box}" style:width="{size}px" style:height="{size}px" fill="none" stroke="currentColor" stroke-width="1.5"
  stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">
  {#if name === "chat"}
    <path d="M2.5 3.5a1 1 0 0 1 1-1h9a1 1 0 0 1 1 1v6.5a1 1 0 0 1-1 1H7l-3 2.5V11h-.5a1 1 0 0 1-1-1z" stroke-width="1.4" />
    <path d="M5.5 6h5M5.5 8.2h3" stroke-width="1.4" />
  {:else if name === "plus"}
    <path d="M8 3v10M3 8h10" stroke-width="1.7" />
  {:else if name === "warn"}
    <path d="M8 1.8l6.6 11.7H1.4z" stroke-width="1.4" />
    <path d="M8 6.2v3.6M8 11.6v.1" stroke-width="1.6" />
  {:else if name === "close"}
    <path d="M3.5 3.5l9 9M12.5 3.5l-9 9" stroke-width="1.6" />
  {:else if name === "chevron"}
    <path d="M4 2l4 4-4 4" stroke-width="1.6" />
  {:else if name === "folder"}
    <path d="M1.5 4.2v8.3a1 1 0 0 0 1 1h11a1 1 0 0 0 1-1V6.2a1 1 0 0 0-1-1H7.8L6.3 3.2H2.5a1 1 0 0 0-1 1z" stroke-width="1.4" />
  {:else if name === "gear"}
    <path stroke-width="1.8" d="M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z" />
    <circle cx="12" cy="12" r="3" stroke-width="1.8" />
  {:else if name === "to-rail"}
    <path d="M6.5 3.5L11 8l-4.5 4.5M3 3.5v9" />
  {:else if name === "from-rail"}
    <path d="M9.5 3.5L5 8l4.5 4.5M13 3.5v9" />
  {:else if name === "list"}
    <path d="M5.5 4h8M5.5 8h8M5.5 12h8" />
    <g fill="currentColor" stroke="none"><circle cx="2.5" cy="4" r="1" /><circle cx="2.5" cy="8" r="1" /><circle cx="2.5" cy="12" r="1" /></g>
  {:else if name === "info"}
    <circle cx="8" cy="8" r="6.25" />
    <path d="M8 7.2v4M8 4.8v.1" stroke-width="1.6" />
  {:else if name === "check"}
    <path d="M3.5 8.5l3 3 6-7" stroke-width="1.8" />
  {/if}
</svg>

<style>
  svg { display: block; flex: none; }
</style>
