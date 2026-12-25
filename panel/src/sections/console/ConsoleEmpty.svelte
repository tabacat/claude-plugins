<script lang="ts">
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { getConsoles } from "./consoles.svelte.ts";

  /** "Tabs" without a session in it: none is open, or all have places of their own. */
  const panel = getPanel();
  const { ui } = panel;
  const consoles = getConsoles(panel);
</script>

<div class="empty">
  <span>{consoles.tabs.length ? T("Все открытые сессии стоят в своих панелях", "All open sessions are in their own panels") : T("Открытых сессий нет", "No open sessions")}</span>
  {#if ui.expanded === "tabs"}<button type="button" onclick={() => (ui.expanded = null)}>{T("Вернуть доску", "Bring the board back")}</button>{/if}
</div>

<style>
  .empty {
    flex: 1; min-height: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 12px; padding: 16px; background: var(--surface);
    color: var(--muted); font-size: 13.5px; text-align: center;
  }
  button { font: inherit; font-size: 12.5px; line-height: 1; min-height: 28px; padding: 0 8px; border: 1px solid var(--line-strong); border-radius: 6px; background: var(--surface); color: var(--ink); cursor: pointer; }
  button:hover { background: var(--surface-2); }
</style>
