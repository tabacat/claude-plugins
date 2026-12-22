<script lang="ts">
  import Button from "../kit/Button.svelte";
  import Icon from "../kit/Icon.svelte";
  import { clock } from "../lib/format.ts";
  import { T } from "../lib/lang.svelte.ts";
  import { getPanel } from "../lib/panel.svelte.ts";
  import type { Trouble } from "../lib/store.svelte.ts";

  /** Over the board while the backend does not answer or answers with an error. */
  let { trouble }: { trouble: Trouble } = $props();
  const { store, server } = getPanel();

  let now = $state(Date.now());
  $effect(() => {
    const timer = setInterval(() => (now = Date.now()), 1000);
    return () => clearInterval(timer);
  });

  const silent = $derived(trouble.message === null);
  const at = $derived(store.dataAt ? clock(store.dataAt) : "");
  const left = $derived(Math.max(0, Math.ceil((store.nextAt - now) / 1000)));
</script>

<div class="banner">
  <Icon name="warn" />
  <!-- The countdown is outside of the alert: a screen reader would read the whole text again each second. -->
  <div>
    <span role="alert">
      {#if silent}
        <b>{server ? T("Сервер aiflow не отвечает.", "The aiflow server does not respond.") : T("Служба не отвечает.", "The service does not respond.")}</b>
        {#if at}{T(`Ниже — данные на ${at};`, `Below is the data as of ${at};`)}{/if}
      {:else}
        {trouble.message}
        {#if at}{T(`Показаны данные на ${at}.`, `Showing the data as of ${at}.`)}{/if}
      {/if}
    </span>
    <span>{silent && at ? T(`следующая попытка через ${left} с.`, `next try in ${left} s.`) : T(`Следующая попытка через ${left} с.`, `Next try in ${left} s.`)}</span>
    {#if silent && !server}
      <span>{T("Консоли сессий только показывают последний вывод. Проверить:", "Session consoles only show the last output. Check:")} <code>aiflow status</code></span>
    {/if}
  </div>
  <Button size="s" onclick={store.load}>{T("Повторить сейчас", "Retry now")}</Button>
</div>

<style>
  .banner {
    display: flex; align-items: center; gap: 12px; margin-bottom: 16px; padding: 10px 12px 10px 16px; border-radius: 10px; font-size: 13.5px;
    background: var(--fail-fill); color: var(--fail-text); box-shadow: inset 0 0 0 1px var(--fail-line);
  }
  div > div { flex: 1; min-width: 0; }
  code { font-size: 12px; }
</style>
