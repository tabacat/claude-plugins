<script module lang="ts">
  /** What this browser allows: no Web Push at all, the user has forbidden it, not subscribed, subscribed. */
  export type PushState = "loading" | "unsupported" | "blocked" | "off" | "on";
  export type PushEvents = "question" | "plan" | "human" | "failure" | "finished" | "queue";
  export interface PushChoice {
    events: PushEvents[];
    /** null: every project, also a later one. */
    projects: string[] | null;
  }
</script>

<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import Checkbox from "../../kit/Checkbox.svelte";
  import Spinner from "../../kit/Spinner.svelte";
  import { T } from "../../lib/lang.svelte.ts";

  /** The notifications of this device. The owner does the work and changes the props. */
  interface Props {
    state: PushState;
    choice?: PushChoice;
    projects?: { key: string; name: string; computer: string }[];
    busy?: "on" | "off" | "test" | null;
    error?: string;
    /** The result of the last test. */
    note?: string;
    onenable: () => void;
    ondisable: () => void;
    ontest: () => void;
    onchoose: (choice: PushChoice) => void;
  }
  let { state, choice = { events: [], projects: null }, projects = [], busy = null, error = "", note = "", onenable, ondisable, ontest, onchoose }: Props = $props();

  const EVENTS = $derived<{ id: PushEvents; label: string }[]>([
    { id: "question", label: T("Вопрос агента", "A question of an agent") },
    { id: "plan", label: T("План на одобрение", "A plan to approve") },
    { id: "human", label: T("Нужен человек", "Needs you") },
    { id: "failure", label: T("Сбой", "A failure") },
    { id: "finished", label: T("Готово", "Finished") },
    { id: "queue", label: T("Очередь", "The queue") },
  ]);

  const every = $derived(choice.projects === null);
  const toggled = <I,>(list: I[], item: I, on: boolean): I[] => (on ? [...list, item] : list.filter((other) => other !== item));
</script>

{#if state === "loading"}
  <span class="line muted" role="status"><Spinner /> {T("Загрузка…", "Loading…")}</span>
{:else if state === "unsupported"}
  <p>{T("Этот браузер не умеет принимать уведомления. Откройте панель в Chrome на Android.", "This browser cannot take notifications. Open the panel in Chrome on Android.")}</p>
{:else if state === "blocked"}
  <p>{T("Уведомления этого сайта запрещены в браузере. Разрешите их в настройках сайта (значок слева от адреса → «Разрешения» → «Уведомления») и обновите страницу.",
    "The browser blocks the notifications of this site. Allow them in the site settings (the icon to the left of the address → “Permissions” → “Notifications”) and reload the page.")}</p>
{:else if state === "off"}
  <div class="line">
    <Button variant="primary" disabled={busy !== null} onclick={onenable}>{busy === "on" ? T("Включаю…", "Turning on…") : T("Включить уведомления", "Turn on notifications")}</Button>
  </div>
{:else}
  <div class="line">
    <span class="on">{T("Включены на этом устройстве", "On for this device")}</span>
    <Button disabled={busy !== null} onclick={ontest}>{busy === "test" ? T("Отправляю…", "Sending…") : T("Проверить", "Send a test")}</Button>
    <Button disabled={busy !== null} onclick={ondisable}>{busy === "off" ? T("Отключаю…", "Turning off…") : T("Отключить", "Turn off")}</Button>
  </div>
  {#if note}<span class="muted" role="status">{note}</span>{/if}

  <fieldset>
    <legend>{T("О чём уведомлять", "What to notify about")}</legend>
    {#each EVENTS as { id, label } (id)}
      <Checkbox checked={choice.events.includes(id)} onchange={(event) => onchoose({ ...choice, events: toggled(choice.events, id, event.currentTarget.checked) })}>
        {label}
      </Checkbox>
    {/each}
  </fieldset>

  <fieldset>
    <legend>{T("Проекты", "Projects")}</legend>
    <Checkbox checked={every} onchange={(event) => onchoose({ ...choice, projects: event.currentTarget.checked ? null : projects.map(({ key }) => key) })}>
      {T("Все проекты", "All projects")}
    </Checkbox>
    {#if choice.projects}
      {const chosen = $derived(choice.projects)}
      <div class="projects">
        {#each projects as { key, name, computer } (key)}
          <Checkbox checked={chosen.includes(key)} onchange={(event) => onchoose({ ...choice, projects: toggled(chosen, key, event.currentTarget.checked) })}>
            <span class="event">{name}<span class="muted">{computer}</span></span>
          </Checkbox>
        {:else}
          <span class="muted">{T("Проектов пока нет", "No projects yet")}</span>
        {/each}
      </div>
    {/if}
  </fieldset>
{/if}
{#if error}<span class="error" role="alert">{error}</span>{/if}

<style>
  p { margin: 0; font-size: 13.5px; line-height: 1.45; color: var(--ink-2); max-width: 620px; }
  .line { display: flex; align-items: center; gap: 10px; flex-wrap: wrap; font-size: 13.5px; }
  .on { font-weight: 600; color: var(--st-ok); margin-right: 4px; }
  .muted { font-size: 12.5px; color: var(--muted); }
  fieldset { border: 0; margin: 4px 0 0; padding: 0; min-width: 0; display: flex; flex-direction: column; gap: 10px; }
  legend { padding: 0; margin-bottom: 10px; font-size: 13.5px; font-weight: 600; }
  .event { display: flex; flex-wrap: wrap; align-items: baseline; gap: 0 8px; min-width: 0; }
  .projects { display: flex; flex-direction: column; gap: 10px; padding-left: 26px; }
  .error { font-size: 12.5px; color: var(--w-fail); }
</style>
