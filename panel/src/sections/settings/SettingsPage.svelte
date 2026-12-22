<script lang="ts">
  import { untrack, type Component } from "svelte";
  import { lang, T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import ConsoleCard from "./ConsoleCard.svelte";
  import DefaultsCard from "./DefaultsCard.svelte";
  import GeneralCard from "./GeneralCard.svelte";
  import LimitsSettings from "./LimitsSettings.svelte";
  import { machine } from "./machine.svelte.ts";
  import NodeCard from "./NodeCard.svelte";
  import SettingCard from "./SettingCard.svelte";
  import { tools } from "./tools.svelte.ts";
  import ToolsCard from "./ToolsCard.svelte";
  import { version } from "./version.svelte.ts";
  import VersionCard from "./VersionCard.svelte";

  interface Section {
    id: string;
    title: string;
    Card: Component;
    fresh?: boolean;
    /** Shows the values of `get_machine_settings`: says so when they did not load. */
    machine?: boolean;
  }

  const panel = getPanel();
  const { ui, store, server } = panel;
  const settings = machine(panel);

  // Everything but the version belongs to the computer of the service.
  const sections = $derived<Section[]>([
    { id: "general", title: T("Общие", "General"), Card: GeneralCard, machine: true },
    { id: "version", title: T("Версия и обновления", "Version and updates"), Card: VersionCard },
    { id: "tools", title: T("Инструменты", "Tools"), Card: ToolsCard, fresh: true },
    { id: "defaults", title: T("Проекты по умолчанию", "Project defaults"), Card: DefaultsCard, fresh: true },
    { id: "node", title: T("Сервер aiflow", "aiflow server"), Card: NodeCard },
    { id: "console", title: T("Консоль сессий", "Session console"), Card: ConsoleCard, fresh: true, machine: true },
    { id: "limits", title: T("Лимиты", "Limits"), Card: LimitsSettings, fresh: true, machine: true },
  ].filter(({ id }) => !server || id === "version"));
  let current = $state(server ? "version" : "general");

  function show(id: string): void {
    current = id;
    const behavior = matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth";
    document.getElementById(`settings-${id}`)?.scrollIntoView({ behavior, block: "start" });
  }

  const shown = $derived(ui.tab === "settings");
  $effect(() => {
    if (!shown || server) return;
    void untrack(settings.load);
    void untrack(tools(panel).load);
  });
  // Without /api/version a project gives the version, so its first load can wait for the projects.
  const source = $derived(shown && store.state ? `${lang()} ${store.state.projects.find((project) => !project.error)?.key}` : "");
  $effect(() => {
    if (source) void untrack(version(panel).load);
  });
</script>

<div class="page">
  <nav aria-label={T("Разделы настроек", "Settings sections")}>
    {#each sections as { id, title, fresh } (id)}
      <button type="button" aria-current={id === current} onclick={() => show(id)}>{title}{#if fresh}<span>{T("новое", "new")}</span>{/if}</button>
    {/each}
  </nav>
  <div class="cards">
    <header>
      <h1>{T("Настройки", "Settings")}</h1>
      <span>{T("для всей службы на этом компьютере; настройки проекта — шестерёнка у его названия", "for the whole service on this computer; project settings — the gear next to its name")}</span>
    </header>
    {#each sections as { id, title, fresh, Card, machine } (id)}
      <SettingCard id="settings-{id}" {title} {fresh} current={id === current}>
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
</style>
