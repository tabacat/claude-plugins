<script lang="ts">
  import Dialog from "../../kit/Dialog.svelte";
  import { toast } from "../../kit/toast.svelte.ts";
  import { toastFailure } from "../../lib/api.ts";
  import { lang, T, toLang, type Lang } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { machine } from "./machine.svelte.ts";
  import NumberField from "./NumberField.svelte";

  const panel = getPanel();
  const { api, store } = panel;
  const settings = machine(panel);
  const { values, move } = $derived(settings);

  /** Chosen, but the service has not answered yet. */
  let chosen = $state<Lang | null>(null);
  let turningOff = $state(false);

  async function setLanguage(value: Lang): Promise<void> {
    chosen = value;
    try {
      const answer = await api.action<{ lang?: string }>({ action: "set_lang", value });
      if (answer.lang !== value) return toast(T("Язык задан переменной AIFLOW_LANG службы", "The language is set by the service's AIFLOW_LANG variable"));
      await store.load();
      toast(T("Язык интерфейса: русский", "Interface language: English"));
    } catch (error) {
      toastFailure(error);
    } finally {
      chosen = null;
    }
  }

  const setPort = (port: number) => (port === 0 ? (turningOff = true) : void settings.setPort(port));
</script>

<div class="grid">
  <label for="settings-lang">Язык интерфейса / Interface language</label>
  <span>
    <select id="settings-lang" value={chosen ?? lang()} disabled={chosen !== null} onchange={(event) => setLanguage(toLang(event.currentTarget.value))}>
      <option value="ru">Русский</option>
      <option value="en">English</option>
    </select>
  </span>
  <span class="hint">{T("Для всей службы: панель, уведомления и события очереди всех проектов.", "For the whole service: the panel, notifications and queue events of all projects.")}</span>

  <label for="settings-port">{T("Порт панели", "Panel port")}</label>
  <span class="line">
    <NumberField id="settings-port" value={turningOff ? 0 : values?.ui_port} min={0} max={65535} disabled={!values} onchange={setPort}
      refusal={T("Порт — целое число от 0 до 65535", "The port is a whole number from 0 to 65535")} />
    <span class="unit">{T("0 — без панели", "0 — no panel")}</span>
  </span>
  <span class="hint" role="status">
    {#if move?.late}
      {T("Панель не ответила на новом адресе за 15 с. Откройте её сами: ", "The panel did not answer at the new address in 15 s. Open it yourself: ")}<a href={move.url}>{move.url}</a>
    {:else if move}
      {T(`Панель переезжает на ${move.url}…`, `The panel is moving to ${move.url}…`)}
    {:else if values?.ui_port}
      {const url = $derived(`http://127.0.0.1:${values.ui_port}`)}
      {T(`Адрес общей панели всех проектов: ${url}. Сменили — служба перенесёт панель на новый порт без перезапуска, эта страница перейдёт туда сама.`,
        `The address of the shared panel of all projects: ${url}. Change it and the service moves the panel to the new port without a restart; this page follows by itself.`)}
    {:else if values}
      {T("Панель выключена: служба её не открывает.", "The panel is off: the service does not open it.")}
    {/if}
  </span>

  <label for="settings-tick">{T("Интервал опроса очереди", "Queue poll interval")}</label>
  <span class="line">
    <NumberField id="settings-tick" value={values?.tick_seconds} min={10} max={86_400} disabled={!values} onchange={(seconds) => settings.save("tick_seconds", seconds)}
      refusal={T("Интервал — целое число секунд, не меньше 10", "The interval is a whole number of seconds, at least 10")} />
    <span class="unit">{T("с", "s")}</span>
  </span>
  <span class="hint">{T("Как часто очередь проверяет задачи, PR и CI во всех проектах. Реже — меньше запросов к GitHub, но события доходят позже. Не меньше 10 с.",
    "How often the queue checks tasks, PRs and CI in all projects. Less often means fewer GitHub requests, but events arrive later. At least 10 s.")}</span>
</div>

{#if turningOff}
  <Dialog title={T("Выключить панель?", "Turn the panel off?")} submit={T("Выключить панель", "Turn the panel off")} danger
    onclose={() => (turningOff = false)} onsubmit={() => settings.setPort(0)}>
    <p>{T("Служба закроет панель, и эта страница перестанет отвечать. Вернуть панель:", "The service closes the panel and this page stops answering. To bring it back:")}
      <code>aiflow ui</code> {T("или", "or")} <code>ui_port</code> {T("в", "in")} <code>~/.aiflow/config.json</code>.</p>
  </Dialog>
{/if}

<style>
  .grid { display: grid; grid-template-columns: 220px minmax(0, 1fr); gap: 6px 24px; align-items: center; }
  label { font-size: 13.5px; }
  select { width: 200px; height: 34px; padding: 0 10px; }
  .line { display: inline-flex; align-items: center; gap: 10px; }
  .hint, .unit { font-size: 12.5px; color: var(--muted); }
  .hint { grid-column: 2; }
  a { color: var(--run); }
</style>
