<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import { pl, plRu, T } from "../../../lib/lang.svelte.ts";
  import type { Tool } from "../types.ts";
  import type { CliChoice } from "./agentCli.ts";
  import PluginConsent from "./PluginConsent.svelte";
  import PluginRow from "./PluginRow.svelte";
  import type { AppPlugin, OfferedPlugin, PluginPackage, PluginSource } from "./types.ts";

  /** The plugins of the app: the installed ones, the ones that the sources offer, and the sources. */
  interface Props {
    /** Null until the first answer. */
    plugins: AppPlugin[] | null;
    offered?: OfferedPlugin[];
    sources?: PluginSource[];
    /** The list did not load. */
    error?: string;
    /** The ids of the plugins with an action in progress. */
    busy?: string[];
    /** A package that waits for the consent of the user. */
    consent?: PluginPackage | null;
    onenable: (id: string, enabled: boolean) => void;
    onrestart: (id: string) => void;
    onlog: (id: string) => void;
    onremove: (id: string, data: boolean) => void;
    /** The new largest number of unfinished tasks; a text is a refusal. */
    onlimit: (id: string, value: number | null) => Promise<void | string> | void;
    /** The CLIs for the agents of the plugins; null until they are checked. */
    tools: Tool[] | null;
    /** Why there is no list of CLIs. */
    toolsError?: string;
    /** What an agent runs on; null: the plugin decides. A text is a refusal. */
    onagentcli: (id: string, agent: string, value: CliChoice | null) => Promise<void | string> | void;
    /** Downloads and checks the package of an install or an update; the answer comes back as `consent`. */
    onprepare: (id: string, source: string) => void;
    onagree: () => Promise<void | string> | void;
    ondecline: () => void;
    onrefresh: () => void;
    onaddsource: (address: string) => Promise<void | string> | void;
    onremovesource: (address: string) => void;
  }
  let { plugins, offered = [], sources = [], error = "", busy = [], consent = null, onenable, onrestart, onlog, onremove, onlimit, tools, toolsError = "", onagentcli, onprepare, onagree, ondecline,
    onrefresh, onaddsource, onremovesource }: Props = $props();

  let address = $state("");
  let adding = $state(false);
  let refused = $state("");
  async function add(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    if (adding || !address.trim()) return;
    adding = true;
    refused = (await onaddsource(address.trim())) || "";
    adding = false;
    if (!refused) address = "";
  }
</script>

{#if !plugins}
  <span class={error ? "error" : "hint"} role={error ? "alert" : "status"}>{error || T("Загружаю плагины…", "Loading the plugins…")}</span>
{:else}
  {#if error}<span class="error" role="alert">{error}</span>{/if}
  {#each plugins as plugin (plugin.id)}
    <PluginRow {plugin} busy={busy.includes(plugin.id)} onenable={(enabled) => onenable(plugin.id, enabled)} onupdate={() => onprepare(plugin.id, plugin.source)}
      onrestart={() => onrestart(plugin.id)} onlog={() => onlog(plugin.id)} onremove={(data) => onremove(plugin.id, data)}
      onlimit={(value) => onlimit(plugin.id, value)} clis={{ tools, error: toolsError, onchange: (agent, value) => onagentcli(plugin.id, agent, value) }} />
  {:else}
    <span class="hint">{sources.length ? T("Ни один плагин не установлен.", "No plugin is installed.") : T("Плагинов пока нет. Добавьте источник: репозиторий или папку с файлом index.json.", "There are no plugins yet. Add a source: a repository or a folder with an index.json file.")}</span>
  {/each}

  {#if offered.length}
    <h3>{T("Можно установить", "Available")}</h3>
    <ul>
      {#each offered as { id, name, description, version, source, incompatible } (source + id)}
        <li>
          <span class="main"><b>{name}</b> <span class="hint">{version}</span><span class="detail">{description}</span>{#if incompatible}<span class="detail bad">{incompatible}</span>{/if}</span>
          <Button size="s" disabled={!!incompatible || busy.includes(id)} onclick={() => onprepare(id, source)}>{busy.includes(id) ? T("Скачиваю…", "Downloading…") : T("Установить…", "Install…")}</Button>
        </li>
      {/each}
    </ul>
  {/if}

  <div class="heading"><h3>{T("Источники", "Sources")}</h3>{#if sources.length}<Button variant="link" onclick={onrefresh}>{T("Проверить обновления", "Check for updates")}</Button>{/if}</div>
  {#if sources.length}
    <ul>
      {#each sources as { address, count, reading, error, skipped } (address)}
        <li>
          <span class="main"><span class="address">{address}</span>
            {#if error}<span class="detail bad">{error}</span>{:else if reading}<span class="detail">{T("читаю источник…", "reading the source…")}</span>{:else}<span class="detail">{count} {T(plRu(count, "плагин", "плагина", "плагинов"), pl(count, "plugin", "plugins"))}</span>{/if}
            {#each skipped ?? [] as entry, n (n)}<span class="detail bad">{T("пропущено: ", "skipped: ")}{entry}</span>{/each}</span>
          <Button size="s" aria-label={T(`Убрать источник ${address}`, `Remove the source ${address}`)} onclick={() => onremovesource(address)}>{T("Убрать", "Remove")}</Button>
        </li>
      {/each}
    </ul>
  {/if}
  <form onsubmit={add} oninput={() => (refused = "")}>
    <label for="plugin-source">{T("Репозиторий GitHub, ссылка на index.json или папка", "A GitHub repository, a link to index.json or a folder")}</label>
    <div class="line">
      <input id="plugin-source" spellcheck="false" autocomplete="off" placeholder="github:acme/takt-plugins" aria-invalid={!!refused} bind:value={address} />
      <Button type="submit" disabled={adding || !address.trim()}>{adding ? T("Проверяю…", "Checking…") : T("Добавить", "Add")}</Button>
    </div>
    {#if refused}<span class="error" role="alert">{refused}</span>{/if}
  </form>
{/if}

{#if consent}<PluginConsent plugin={consent} {onagree} onclose={ondecline} />{/if}

<style>
  .hint, .detail { font-size: 12.5px; color: var(--muted); }
  .heading { display: flex; align-items: baseline; justify-content: space-between; gap: 12px; margin-top: 6px; }
  h3 { margin: 0; font-size: 13.5px; font-weight: 650; }
  ul { list-style: none; margin: 0; padding: 0; }
  li { display: flex; align-items: center; gap: 12px; padding: 10px 0; border-top: 1px solid var(--line); }
  .main { flex: 1; min-width: 0; font-size: 13.5px; overflow-wrap: anywhere; }
  .main b { font-weight: 600; }
  .detail { display: block; }
  .address { font-family: var(--mono); font-size: 12.5px; }
  form { display: flex; flex-direction: column; gap: 6px; }
  label { font-size: 13px; color: var(--ink-2); }
  .line { display: flex; gap: 8px; }
  input { flex: 1; min-width: 0; max-width: 520px; height: 34px; padding: 0 10px; font-family: var(--mono); font-size: 12.5px; }
  input[aria-invalid="true"] { border-color: var(--w-fail); }
  .error { font-size: 12.5px; color: var(--w-fail); }
  .bad { color: var(--w-fail); }
</style>
