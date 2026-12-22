<script lang="ts">
  /** The shape of what is still loading: a project with tasks, cards of the current steps, or a line of a list. */
  let { kind, rows = 1 }: { kind: "board" | "cards" | "line"; rows?: number } = $props();
</script>

<div class={kind} aria-hidden="true">
  {#each { length: rows }, row (row)}
    {#if kind === "board"}
      <i class="title"></i>
      <i class="text"></i>
      <span class="steps"><i></i><i></i><i class="wide"></i><i></i></span>
    {:else if kind === "cards"}
      <span class="card"><i class="a"></i><i class="b"></i></span>
    {:else}
      <i class="name"></i>
    {/if}
  {/each}
</div>

<style>
  i { display: block; height: 14px; border-radius: 6px; background: var(--step); }
  .title { width: 28%; height: 20px; margin: 14px 0; }
  .text { width: 62%; height: 16px; margin: 6px 0; }
  .steps { display: flex; gap: 4px; padding-left: 20px; }
  .steps i { width: 92px; height: 46px; border-radius: 8px; }
  .steps .wide { flex: 1; width: auto; }
  .steps i:last-child { width: 86px; }
  .cards { display: flex; flex-direction: column; gap: 8px; }
  .card { display: flex; flex-direction: column; gap: 6px; padding: 10px; border-radius: 8px; box-shadow: inset 0 0 0 1px var(--line); }
  .a { width: 55%; height: 12px; border-radius: 4px; }
  .b { width: 80%; height: 10px; border-radius: 4px; background: var(--line); }
  .name { width: 62%; margin: 5px 0; }
  @media (prefers-reduced-motion: no-preference) {
    i { animation: fade 1.4s ease-in-out infinite; }
    @keyframes fade { 50% { opacity: .45; } }
  }
</style>
