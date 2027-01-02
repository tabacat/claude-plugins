<script lang="ts">
  import { fullTime } from "../../../lib/format.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import type { Project, ProjectNode } from "../../../lib/types.ts";
  import ProjectSection from "./ProjectSection.svelte";

  /** On the server: a node and its projects. */
  let { node, projects }: { node: ProjectNode; projects: Project[] } = $props();
</script>

<section>
  <div class="head">
    <h2><i class={{ online: node.online }}></i>{node.name || node.id || T("нода", "node")}</h2>
    <span class="about">
      {#if node.online}{T("в сети", "online")}{:else}<span class="offline">{T("офлайн", "offline")}</span>{/if}
      {#if !node.online && node.last_seen}· {T("снимок от ", "snapshot from ")}{fullTime(node.last_seen)}{/if}
      {#if node.plugin_version}· {T("клиент ", "client ")}{node.plugin_version}{/if}
    </span>
  </div>
  {#each projects as project (project.key)}<ProjectSection {project} />{/each}
</section>

<style>
  section { margin-bottom: 12px; }
  .head { display: flex; align-items: baseline; gap: 4px 14px; flex-wrap: wrap; padding-bottom: 8px; margin-bottom: 20px; border-bottom: 2px solid var(--rule); }
  h2 { font-size: 21px; font-weight: 650; margin: 0; letter-spacing: -0.01em; display: flex; align-items: center; gap: 8px; }
  .about { color: var(--muted); font-size: 13.5px; }
  .offline { color: var(--w-fail); }
  i { width: 10px; height: 10px; border-radius: 50%; background: var(--track); flex: none; }
  .online { background: var(--done); }
  @container board (max-width: 640px) {
    .head { gap: 2px 10px; padding-bottom: 6px; margin-bottom: 10px; }
    h2 { font-size: 17px; overflow-wrap: anywhere; }
    .about { font-size: 12.5px; }
  }
  :global([data-phone]) .head { margin-bottom: 8px; }
  :global([data-phone]) h2 { font-size: 17px; overflow-wrap: anywhere; }
</style>
