<script lang="ts">
  import { onMount } from "svelte";
  import { SvelteSet } from "svelte/reactivity";
  import Checkbox from "../../kit/Checkbox.svelte";
  import Dialog from "../../kit/Dialog.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { tools } from "./tools.svelte.ts";
  import type { Tool } from "./types.ts";

  /** The wizard of the first run: which of the installed CLIs aiflow uses. At most once for a page. */
  const panel = getPanel();
  const list = tools(panel);
  const INSTALL_SHOWN = 2;

  let known = $state.raw<Tool[] | null>(null);
  const chosen = new SvelteSet<string>();
  const found = $derived(known?.filter((tool) => !tool.custom && tool.state !== "missing") ?? []);
  const missing = $derived(known?.filter((tool) => !tool.custom && tool.install).slice(0, INSTALL_SHOWN) ?? []);
  /** The user pressed "Enable the selected": the window then closes without the request of "Later". */
  let enabling = false;

  onMount(async () => {
    if (panel.server || panel.terminal) return;
    const answer = await list.get().catch(() => null);
    if (answer?.setup_done !== false) return;
    known = answer.tools;
    for (const tool of found) if (tool.used_by.length || tool.state !== "off") chosen.add(tool.id);
  });

  async function enable(): Promise<void> {
    enabling = true;
    try {
      await list.finishSetup([...chosen]);
    } catch (error) {
      enabling = false;
      throw error;
    }
  }

  function close(): void {
    known = null;
    if (!enabling) list.finishSetup().catch(() => undefined); // the next page asks again
  }
</script>

{#if known}
  <Dialog title={T("Инструменты для сессий", "Tools for sessions")} submit={T("Подключить выбранные", "Enable the selected")} cancel={T("Позже", "Later")} ready={found.length > 0}
    onclose={close} onsubmit={enable}>
    {#if found.length}
      <p>{T("aiflow нашёл на этом компьютере CLI для сессий. Отметьте те, которыми он будет их запускать; выбор можно изменить в настройках, раздел «Инструменты».",
        "aiflow found CLIs for sessions on this computer. Tick the ones it will start sessions with; you can change the choice in Settings, section “Tools”.")}</p>
      <div class="list">
        {#each found as { id, name, version, used_by } (id)}
          <Checkbox checked={chosen.has(id)} disabled={used_by.length > 0} onchange={(event) => (event.currentTarget.checked ? chosen.add(id) : chosen.delete(id))}>
            <span><b>{name}</b> <span class="muted">{version ? T("версия ", "version ") + version : ""}{used_by.length ? " · " + T("нужен ролям по умолчанию", "the default roles need it") : ""}</span></span>
          </Checkbox>
        {/each}
      </div>
    {:else}
      <p>{T("aiflow не нашёл ни одного CLI для сессий. Установите хотя бы Claude Code и откройте панель снова:", "aiflow found no CLI for sessions. Install at least Claude Code and open the panel again:")}</p>
      {#each missing as { id, name, install } (id)}<div class="install"><b>{name}</b><code>{install}</code></div>{/each}
    {/if}
  </Dialog>
{/if}

<style>
  .list { display: flex; flex-direction: column; gap: 8px; margin-bottom: 8px; }
  .muted { color: var(--muted); }
  .install { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
  code { font-family: var(--mono-text); font-size: 12.5px; background: var(--surface-2); border-radius: 6px; padding: 5px 10px; overflow-wrap: anywhere; }
</style>
