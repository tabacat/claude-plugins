<script lang="ts">
  import { untrack, type Component } from "svelte";
  import { Spot } from "../../kit/spot.svelte.ts";
  import { lang, T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { readJson, writeJson } from "../../lib/storage.ts";
  import ConsoleCard from "./ConsoleCard.svelte";
  import DefaultsCard from "./DefaultsCard.svelte";
  import GeneralCard from "./GeneralCard.svelte";
  import LimitsSettings from "./LimitsSettings.svelte";
  import { machine } from "./machine.svelte.ts";
  import NodeCard from "./NodeCard.svelte";
  import { appPlugins } from "./plugins/plugins.svelte.ts";
  import PluginsCard from "./plugins/PluginsCard.svelte";
  import PushCard from "./PushCard.svelte";
  import SettingCard from "./SettingCard.svelte";
  import { tools } from "./tools.svelte.ts";
  import ToolsCard from "./ToolsCard.svelte";
  import { version } from "./version.svelte.ts";
  import VersionCard from "./VersionCard.svelte";

  interface Section {
    id: string;
    title: string;
    Card: Component;
    fresh?: boolean | undefined;
    /** Shows the values of `get_machine_settings`: says so when they did not load. */
    machine?: boolean;
  }

  const panel = getPanel();
  const { ui, store, server } = panel;
  const settings = machine(panel);

  /** `takt ui` shows a panel without the service: nobody runs plugins there. */
  const noPlugins = $derived(server || store.state?.service === false);
  /** Everything else belongs to the computer of the service. */
  const ON_SERVER = ["push", "version"];
  const sections = $derived<Section[]>([
    { id: "push", title: T("Уведомления на этом устройстве", "Notifications on this device"), Card: PushCard },
    { id: "general", title: T("Общие", "General"), Card: GeneralCard, machine: true },
    { id: "version", title: T("Версия и обновления", "Version and updates"), Card: VersionCard },
    { id: "tools", title: T("Инструменты", "Tools"), Card: ToolsCard, fresh: true },
    { id: "plugins", title: T("Плагины", "Plugins"), Card: PluginsCard, fresh: true },
    { id: "defaults", title: T("Проекты по умолчанию", "Project defaults"), Card: DefaultsCard, fresh: true },
    { id: "node", title: T("Сервер Takt", "Takt server"), Card: NodeCard },
    { id: "console", title: T("Консоль сессий", "Session console"), Card: ConsoleCard, fresh: true, machine: true },
    { id: "limits", title: T("Лимиты", "Limits"), Card: LimitsSettings, fresh: true, machine: true },
  ].filter(({ id }) => (server ? ON_SERVER.includes(id) : id !== "push" && !(id === "plugins" && noPlugins))).map((section) => ({ ...section, fresh: section.fresh && !seen.includes(section.id) })));
  const spot = new Spot();
  const current = $derived(sections.find(({ id }) => id === spot.place.section)?.id ?? sections[0]?.id);

  /** The sections that the user has opened from the list: they are not new any more. */
  const SEEN_KEY = "takt.settingsSeen";
  const saved = readJson(SEEN_KEY);
  let seen = $state.raw<unknown[]>(Array.isArray(saved) ? saved : []);

  let page = $state<HTMLElement>();
  const cards: Record<string, SettingCard> = $state({});
  function show(id: string): void {
    spot.pick(id);
    if (!seen.includes(id)) writeJson(SEEN_KEY, (seen = [...seen, id]));
    cards[id]?.reveal();
  }

  const shown = $derived(ui.isTabVisible("settings"));
  const active = $derived(shown && !ui.preview);
  $effect(() => {
    const root = page;
    if (!active || !root) return;
    const stop = untrack(() => spot.watchParent(root));
    return () => {
      stop();
      spot.release();
    };
  });
  $effect(() => {
    if (!shown || server) return;
    void untrack(settings.load);
    void untrack(tools(panel).load);
  });
  $effect(() => {
    const section = shown && ui.settingsSection;
    if (!section) return;
    ui.settingsSection = null;
    untrack(() => show(section));
  });
  // The state has the plugins in short: a change of it (a plugin started or failed) is a reason to read the list again.
  // So is another language: the list has the names and descriptions in it, also of the offers that the state does not have.
  const plugins = $derived(shown && store.state && !noPlugins ? `${lang()} ${JSON.stringify(store.state.app_plugins ?? [])}` : "");
  $effect(() => {
    if (plugins) void untrack(appPlugins(panel).load);
  });
  // Without /api/version a project gives the version, so its first load can wait for the projects.
  const source = $derived(shown && store.state ? `${lang()} ${store.state.projects.find((project) => !project.error)?.key}` : "");
  $effect(() => {
    if (source) void untrack(version(panel).load);
  });
</script>

<div class="page" bind:this={page}>
  {#if !ui.phone || sections.length > 1}
    <nav aria-label={T("Разделы настроек", "Settings sections")}>
      {#each sections as { id, title, fresh } (id)}
        <button type="button" aria-current={id === current} onclick={() => show(id)}>{title}{#if fresh}<span>{T("новое", "new")}</span>{/if}</button>
      {/each}
    </nav>
  {/if}
  <div class="cards">
    <header>
      <h1>{T("Настройки", "Settings")}</h1>
      <span>{server ? T("настройки компьютера меняются в его собственной панели", "the settings of a computer are changed in its own panel") : T("для всей службы на этом компьютере; настройки проекта — шестерёнка у его названия", "for the whole service on this computer; project settings — the gear next to its name")}</span>
    </header>
    {#each sections as { id, title, fresh, Card, machine } (id)}
      <SettingCard id="settings-{id}" section={id} {title} {fresh} bind:this={cards[id]}>
        <Card />
        {#if machine && settings.error}<span class="error" role="alert">{settings.error}</span>{/if}
      </SettingCard>
    {/each}
  </div>
</div>

<style>
  .page { display: flex; gap: 32px; align-items: flex-start; max-width: 1180px; margin: 0 auto; line-height: normal; }
  /* Below the header of the page, that is sticky too. */
  nav { flex: 0 0 190px; position: sticky; top: var(--head-h, 64px); display: flex; flex-direction: column; gap: 2px; padding-top: 44px; }
  button {
    font: inherit; font-size: 13.5px; font-weight: 500; line-height: normal; text-align: left; padding: 7px 10px; border: 0; border-radius: 6px;
    background: transparent; color: var(--ink-2); cursor: pointer;
  }
  button:hover { background: var(--surface-2); }
  button[aria-current="true"] { background: var(--step); color: var(--ink); font-weight: 600; }
  button span { margin-left: 6px; font-size: 10.5px; font-weight: 600; color: var(--run); background: var(--st-badge); border-radius: 4px; padding: 1px 5px; }
  .cards { flex: 1; min-width: 0; display: flex; flex-direction: column; gap: 16px; }
  header { display: flex; align-items: baseline; gap: 12px; flex-wrap: wrap; }
  h1 { margin: 0; font-size: 20px; font-weight: 650; }
  header span { font-size: 13px; color: var(--muted); }
  .error { font-size: 12.5px; color: var(--w-fail); }
  /* The sections stand in rows above the cards, the header of the phone has the title. */
  :global([data-phone]) .page { flex-direction: column; align-items: stretch; gap: 12px; }
  :global([data-phone]) nav { position: static; flex: none; flex-flow: row wrap; padding: 0; }
  :global([data-phone]) button { min-height: var(--tap); }
  :global([data-phone]) h1 { display: none; }
</style>
