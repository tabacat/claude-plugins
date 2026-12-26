<script lang="ts">
  import { onDestroy, tick, untrack } from "svelte";
  import { prefersReducedMotion } from "svelte/motion";
  import Button from "../../kit/Button.svelte";
  import Dialog from "../../kit/Dialog.svelte";
  import Icon from "../../kit/Icon.svelte";
  import { modal } from "../../kit/modal.ts";
  import { lang, T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { findProject, projectName } from "../../lib/tasks.ts";
  import { Config, keysOf, optionCount } from "./config.svelte.ts";
  import ConfigGroup from "./ConfigGroup.svelte";
  import ConfigMenu, { type MenuItem } from "./ConfigMenu.svelte";
  import FieldRow from "./FieldRow.svelte";
  import { Spot } from "./spot.svelte.ts";
  import type { ConfigField, ConfigSection } from "./types.ts";

  let { project, onclose }: { project: string | null; onclose: () => void } = $props();
  const panel = getPanel();
  const forAll = untrack(() => project === null);
  const config = new Config(panel, untrack(() => project));
  onDestroy(() => config.close());
  // The service words the options in the language of the panel.
  const language = $derived(lang());
  $effect(() => {
    if (language) void untrack(config.load);
  });

  let query = $state("");
  let asking = $state<"close" | "save" | null>(null);
  let search: HTMLInputElement;
  let body: HTMLElement;

  const sections = $derived(config.answer?.sections ?? []);
  const words = $derived(query.trim());
  // The role of an option is only in the title of its group.
  const matches = (field: ConfigField, { groups }: ConfigSection) =>
    [field.label, groups?.find(({ id }) => id === field.group)?.title, field.hint, ...keysOf(field)].join("\n").toLowerCase().includes(words.toLowerCase());
  const shown = $derived(words
    ? sections.map((part) => ({ ...part, fields: part.fields.filter((field) => matches(field, part)) })).filter(({ fields }) => fields.length)
    : sections);
  const count = $derived(shown.flatMap(({ fields }) => fields.flatMap(keysOf)).length);
  const changed = $derived(config.changed.length);

  const title = $derived.by(() => {
    if (project === null) return T("Настройки по умолчанию для всех проектов", "Defaults for all projects");
    const found = findProject(panel.store.state, project);
    return T("Настройки проекта", "Project settings") + (found ? ` — ${projectName(found)}` : "");
  });

  const status = $derived.by(() => {
    if (config.outcome?.kind === "refused") return { tone: "bad", text: config.outcome.message };
    if (changed) return { tone: "warn", text: T("Не сохранено: ", "Not saved: ") + optionCount(changed) };
    if (config.outcome)
      return { tone: "good", text: forAll ? T("Сохранено. Получат новые проекты и новые опции.", "Saved. New projects and new options get these values.")
        : T("Сохранено в .aiflow/config.json. Действует на сессии, запущенные после этого.", "Saved to .aiflow/config.json. Applies to sessions started after this.") };
    return { tone: "", text: config.answer ? T("Изменений нет", "No changes") : "" };
  });

  const places: Record<string, ConfigGroup> = $state({});
  function entry(id: string, name: string, fields: ConfigField[]): MenuItem {
    const keys = fields.flatMap(keysOf);
    return { id, title: name, count: keys.length, dirty: keys.filter((key) => config.changed.includes(key)).length };
  }
  const menu = $derived(sections.map(({ id, title: name, fields, groups }) => ({
    ...entry(id, name, fields),
    groups: groups?.map((group) => entry(group.id, group.title, fields.filter((field) => field.group === group.id))),
  })));

  const spot = new Spot();
  const section = $derived(menu.find(({ id }) => id === spot.place.section) ?? menu[0]);
  const group = $derived(section?.groups?.find(({ id }) => id === spot.place.group) ?? section?.groups?.[0]);

  const scrollTo = (target: Element | null | undefined, block: ScrollLogicalPosition) =>
    target?.scrollIntoView({ block, behavior: prefersReducedMotion.current ? "auto" : "smooth" });

  async function show(id: string, group?: string): Promise<void> {
    spot.pick(id, group);
    query = "";
    await tick(); // a search hides the other sections
    if (group) places[group]?.reveal();
    else scrollTo(document.getElementById(`config-${id}`), "start");
  }

  function searched(): void {
    body.scrollTop = 0;
    spot.release();
    spot.place = {};
  }

  async function clearSearch(): Promise<void> {
    query = "";
    await tick();
    search.focus();
  }

  async function save(): Promise<void> {
    await config.save();
    if (!Object.keys(config.refusals).length) return;
    await tick();
    // The first refused option can be far from where the reader is.
    spot.release();
    scrollTo(body?.querySelector('[role="group"] > [role="alert"]')?.parentElement, "nearest");
  }

  const close = () => (changed ? (asking = "close") : onclose());
</script>

<div class="scrim" {@attach modal(() => close())}>
  <div class="window" role="dialog" aria-modal="true" aria-labelledby="config-title">
    <header>
      <div class="heading">
        <h2 id="config-title">{title}</h2>
        {#if config.answer}
          <p>{forAll ? T("Файл службы ", "Service file ") : T("Все опции файла ", "All options of ")}<code>{config.answer.file}</code> · {optionCount(count)}</p>
        {/if}
      </div>
      <input type="search" placeholder={T("Найти опцию: название или ключ", "Find an option: name or key")} aria-label={T("Найти опцию", "Find an option")} spellcheck="false" autocomplete="off"
        bind:value={query} bind:this={search} oninput={searched} />
      <Button variant="icon" class="close" aria-label={T("Закрыть", "Close")} onclick={close} data-autofocus><Icon name="close" /></Button>
    </header>
    {#if forAll}
      <div class="note">
        <Icon name="info" />
        <span>{T("Эти значения получают новые проекты при подключении и новые опции при обновлении aiflow. Свои значения проектов не меняются. Опций, которые имеют смысл только для конкретного проекта (о проекте, базовая ветка, аккаунт GitHub, команды тестов и dev-сервера), здесь нет.",
          "New projects get these values when they are connected, and new options get them when aiflow updates. The projects' own values do not change. Options that make sense only for a particular project (about the project, base branch, GitHub account, test and dev server commands) are not here.")}</span>
      </div>
    {/if}
    <div class="main">
      <ConfigMenu items={menu} current={words ? undefined : section?.id} spot={group?.id} onpick={show} />
      <div class="body" bind:this={body} {@attach spot.watch}>
        {#each shown as { id, title, intro, fields, groups } (id)}
          {const loose = $derived(fields.filter((field) => !groups?.some((group) => group.id === field.group)))}
          <section aria-labelledby="config-{id}" data-section={id}>
            <h3 id="config-{id}">{title}</h3>
            {#if intro}<p class="intro">{intro}</p>{/if}
            {#each groups ?? [] as group (group.id)}
              {const own = $derived(fields.filter((field) => field.group === group.id))}
              {#if own.length}
                <ConfigGroup group={group.id} title={group.title} bind:this={places[group.id]}>
                  {#each own as field (keysOf(field).join())}<FieldRow {config} {field} {forAll} />{/each}
                </ConfigGroup>
              {/if}
            {/each}
            {#if loose.length}
              <div class="card">{#each loose as field (keysOf(field).join())}<FieldRow {config} {field} {forAll} />{/each}</div>
            {/if}
          </section>
        {:else}
          {#if config.answer}
            <div class="nothing">
              <p class="big">{T(`Нет опций по запросу «${words}»`, `No options match “${words}”`)}</p>
              <p>{T("Ищется по названию, подсказке и ключу в конфиге, например", "Searched by name, hint and config key, for example")} <code>max_rounds</code>.</p>
              <Button onclick={clearSearch}>{T("Сбросить поиск", "Clear search")}</Button>
            </div>
          {:else if config.error}
            <div class="message bad" role="alert"><p>{config.error}</p><Button onclick={config.load}>{T("Повторить", "Retry")}</Button></div>
          {:else}
            <p class="message" role="status">{T("Загрузка…", "Loading…")}</p>
          {/if}
        {/each}
      </div>
    </div>
    <footer>
      <span class={status.tone} role="status">{status.text}</span>
      <Button disabled={!changed || config.saving} onclick={() => config.undo()}>{T("Отменить изменения", "Undo changes")}</Button>
      <Button variant="primary" disabled={!changed || config.saving} onclick={() => (config.doubtfulModel ? (asking = "save") : save())}>{T("Сохранить", "Save")}</Button>
    </footer>
  </div>
</div>

{#if asking === "close"}
  <Dialog title={T("Закрыть без сохранения?", "Close without saving?")} submit={T("Закрыть без сохранения", "Close without saving")} cancel={T("Вернуться", "Go back")} danger
    onclose={() => (asking = null)} onsubmit={onclose}>
    <p>{T(`Не сохранено: ${optionCount(changed)}. Эти изменения пропадут.`, `Not saved: ${optionCount(changed)}. These changes will be lost.`)}</p>
  </Dialog>
{:else if asking === "save"}
  <Dialog title={T("Модели нет в списке", "The model is not in the list")} submit={T("Сохранить всё равно", "Save anyway")} onclose={() => (asking = null)} onsubmit={() => void save()}>
    <p>{T(`Модели «${config.doubtfulModel}» нет в списке opencode models.`, `Model “${config.doubtfulModel}” is not in the opencode models list.`)}</p>
  </Dialog>
{/if}

<style>
  .scrim { position: fixed; inset: 0; z-index: 60; background: var(--scrim); display: flex; justify-content: center; align-items: center; padding: 24px 20px; }
  .window {
    width: 1080px; max-width: 100%; height: calc(100vh - 48px); max-height: 1200px; background: var(--surface); border-radius: 12px; box-shadow: var(--sh-dialog);
    display: flex; flex-direction: column; overflow: hidden;
  }
  header { flex: none; display: flex; align-items: center; gap: 16px; padding: 18px 24px 16px; border-bottom: 1px solid var(--step); }
  .heading { flex: 1; min-width: 0; }
  h2 { margin: 0; font-size: 18px; font-weight: 700; overflow-wrap: anywhere; }
  .heading p { margin: 2px 0 0; font-size: 12.5px; color: var(--muted); }
  .heading code { font-size: inherit; color: var(--ink); }
  input { width: 300px; flex: none; height: 32px; padding: 0 10px; }
  header :global(.close) { margin-right: -6px; }
  .note {
    flex: none; display: flex; gap: 12px; align-items: flex-start; padding: 12px 24px; background: var(--focus-bg);
    border-bottom: 1px solid color-mix(in srgb, var(--run) 15%, var(--surface)); font-size: 13px; line-height: 1.5; color: color-mix(in srgb, var(--ink) 80%, var(--run));
  }
  .note :global(svg) { margin-top: 2px; color: var(--run); }

  .window :global(::placeholder) { color: var(--faint); }
  .window :global(:is(input, textarea):focus-visible) { outline-offset: 1px; }
  .main { flex: 1; min-height: 0; display: flex; }
  .body { flex: 1; min-width: 0; overflow-y: auto; overscroll-behavior: contain; background: var(--surface-2); padding: 20px 24px 28px; }
  section { margin-bottom: 20px; }
  h3 { margin: 0 0 4px; font-size: 16px; font-weight: 700; line-height: 1.35; scroll-margin-top: 20px; }
  .intro { margin: 0 0 12px; font-size: 13px; color: var(--muted); max-width: 720px; }
  .card { background: var(--surface); border-radius: 12px; padding: 4px 20px; }
  .nothing { background: var(--surface); border-radius: 12px; padding: 32px 24px; text-align: center; }
  .nothing p { margin: 6px 0 14px; font-size: 13.5px; color: var(--muted); }
  .nothing .big { margin: 0; font-size: 15px; font-weight: 600; color: var(--ink); }
  .message { margin: 0; padding: 32px 0; display: flex; flex-direction: column; align-items: center; gap: 12px; font-size: 13.5px; color: var(--muted); }
  .message p { margin: 0; }

  footer { flex: none; display: flex; align-items: center; gap: 10px; padding: 12px 24px; border-top: 1px solid var(--step); }
  footer span { flex: 1; min-width: 0; font-size: 13px; color: var(--muted); }
  footer .warn { color: var(--st-warn); font-weight: 500; }
  footer .good { color: var(--st-ok); }
  .message.bad, footer .bad { color: var(--fail); }
  /* The buttons and fields of this window are a little lower than on the pages. */
  .body :global(:is(.secondary, .primary)), footer :global(.btn) { min-height: 32px; }
  .body :global(.btn:disabled), footer :global(.btn:disabled) { background: var(--line); border-color: var(--rule); color: var(--faint); opacity: 1; }

  @media (max-width: 860px) {
    .scrim { padding: 16px 8px; }
    .window { height: calc(100vh - 32px); }
    header { flex-wrap: wrap; }
    input { order: 3; width: 100%; }
    .body { padding: 16px; }
  }
</style>
