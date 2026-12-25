<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import OptionCards from "../../kit/OptionCards.svelte";
  import Spinner from "../../kit/Spinner.svelte";
  import { clock } from "../../lib/format.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { machine } from "./machine.svelte.ts";
  import type { Channel } from "./types.ts";
  import { version } from "./version.svelte.ts";

  const panel = getPanel();
  const { server } = panel;
  const settings = machine(panel);
  const release = version(panel);
  const { info, found, outcome, busy } = $derived(release);
  const updating = $derived(busy === "update");
  const progress = $derived(release.updating);
  /** The service answers with the progress only when it has found the files of the update on GitHub: up to two minutes. */
  const searching = $derived(updating && !progress);
  /** A step that cannot say how far it is: the bar is a moving segment. */
  const unmeasured = $derived(searching || (progress?.preparing === true && progress.percent === 0 && !progress.installing));
  /** A page that opens during an update has not checked for it. */
  const next = $derived(found?.version ?? progress?.version);
  const mb = (bytes: number) => (bytes / 1e6).toFixed(bytes < 1e7 ? 1 : 0);
  /** The time to the end of the step, by the part that was done while the page was open. */
  const left = $derived.by(() => {
    if (!progress || progress.percent - progress.from < 2) return "";
    const seconds = ((Date.now() - progress.since) / 1000 / (progress.percent - progress.from)) * (100 - progress.percent);
    return seconds < 60 ? T(" · меньше минуты", " · less than a minute") : T(` · ещё ~${Math.round(seconds / 60)} мин`, ` · ~${Math.round(seconds / 60)} min left`);
  });
  const channel = $derived<Channel>(settings.values?.update_channel === "prerelease" ? "prerelease" : "stable");

  const word = $derived(!next && (outcome?.kind === "checked" || outcome?.kind === "updated") ? T("актуальная", "up to date") : "");

  const hint = $derived.by(() => {
    if (progress?.installing)
      return T("Устанавливаю: aiflow закроется и откроется сам, это секунд десять.", "Installing: aiflow closes and opens again by itself, in about ten seconds.");
    if (progress?.preparing)
      return T(`Собираю ${progress.version} из скачанных изменений`, `Putting ${progress.version} together from the downloaded changes`) + (unmeasured ? "…" : `: ${progress.percent}%`) + left;
    if (progress)
      return T(`Скачиваю ${progress.version}: ${mb((progress.size * progress.percent) / 100)} из ${mb(progress.size)} МБ`,
        `Downloading ${progress.version}: ${mb((progress.size * progress.percent) / 100)} of ${mb(progress.size)} MB`) + left;
    if (searching) return T("Ищу файлы обновления на GitHub: это может занять пару минут.", "Looking for the files of the update on GitHub: this can take a couple of minutes.");
    if (busy) return T("Проверяю…", "Checking…");
    if (outcome?.kind === "error") return outcome.message;
    if (outcome?.kind === "updated")
      return T(`Обновлено до ${outcome.version}. Плагины для инструментов обновляются отдельно — в разделе «Инструменты».`,
        `Updated to ${outcome.version}. The plugins of the tools are updated separately — in the “Tools” section.`) + (outcome.output && "\n" + outcome.output);
    if (outcome) {
      const at = clock(release.checkedAt);
      return T(`Проверено в ${at}. Задачи в работе не прервутся: служба дождётся конца хода сессий.`,
        `Checked at ${at}. Running tasks are not interrupted: the service waits for the sessions' turns to end.`);
    }
    return !server && info && !info.can_update && info.reason ? T("Проверка обновления недоступна: ", "Update check unavailable: ") + info.reason : "";
  });

  async function setChannel(value: Channel): Promise<void> {
    if (await settings.save("update_channel", value)) release.channelChanged();
  }
</script>

<div class="line">
  <span class="version"><b>aiflow
    {#if info?.release_url}<a href={info.release_url} target="_blank" rel="noopener">{info.build}</a>
    {:else if info}{info.build}
    {:else if release.failed}<span class="muted">{T("не удалось узнать", "unknown")}</span>
    {:else}<Spinner /> <span class="muted">{T("Загрузка…", "Loading…")}</span>{/if}</b>
    {#if word}<span class="muted">· {word}</span>{/if}</span>
  {#if !server && (info ? release.canUpdate : !release.failed)}
    <Button disabled={!info || busy !== null} onclick={() => release.check()}>{T("Проверить обновления", "Check for updates")}</Button>
  {/if}
</div>
{#if next}
  <div class="line">
    <span class="version"><span class="muted">{T("Новая версия", "New version")}</span> <b>{next}</b></span>
    <Button variant="primary" disabled={busy !== null} onclick={() => release.update()}>{updating ? T("Обновляю…", "Updating…") : T("Обновить", "Update")}</Button>
    {#if found?.url}<a class="link" href={found.url} target="_blank" rel="noopener">{T("Что нового", "What's new")}</a>{/if}
  </div>
{/if}
{#if updating}
  <div class={["bar", { unmeasured, installing: progress?.installing }]} role="progressbar" aria-label={T("Обновление aiflow", "Update of aiflow")} aria-valuemin="0" aria-valuemax="100"
    aria-valuenow={unmeasured || progress?.installing ? undefined : progress?.percent}><i style:width={unmeasured || !progress ? undefined : `${progress.installing ? 100 : progress.percent}%`}></i></div>
{/if}
<span class={["hint", outcome?.kind === "error" && !busy && "error"]} role="status">
  {#if busy === "first check"}<Spinner />{T("Проверяю обновления…", "Checking for updates…")}{:else}{hint}{/if}
</span>
{#if !server}
  <div class="channel">
    <span class="label">{T("Канал обновлений", "Update channel")}</span>
    <OptionCards label={T("Канал обновлений", "Update channel")} row value={channel} disabled={!settings.values} onchange={setChannel} options={[
      { value: "stable", label: "Stable", text: T("Проверенные выпуски. Рекомендуется для работы.", "Tested releases. Recommended for work.") },
      { value: "prerelease", label: "Latest", text: T("Каждый выпуск сразу, включая предварительные. Новое раньше, но бывают ошибки.",
        "Every release at once, pre-releases included. Newer sooner, but bugs happen.") },
    ]} />
  </div>
{/if}

<style>
  .line { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
  .version { font-size: 14px; }
  .version :global(svg) { display: inline; vertical-align: -3px; }
  b { font-weight: 600; }
  .muted { color: var(--muted); font-weight: 400; }
  .link { font-size: 13px; color: var(--run); text-decoration: none; }
  .link:hover { text-decoration: underline; }
  .hint { display: flex; align-items: center; gap: 6px; font-size: 12.5px; color: var(--muted); white-space: pre-line; }
  .bar { height: 6px; max-width: 420px; border-radius: 3px; background: var(--surface-2); overflow: hidden; }
  .bar i { display: block; height: 100%; border-radius: 3px; background: var(--run); transition: width .4s; }
  .installing i { animation: pulse 1.2s ease-in-out infinite alternate; }
  .unmeasured i { width: 30%; animation: slide 1.4s ease-in-out infinite alternate; }
  @keyframes pulse { to { opacity: .35; } }
  @keyframes slide { to { transform: translateX(233%); } }
  @media (prefers-reduced-motion: reduce) { .bar i { animation: none; } }
  .error { color: var(--w-fail); }
  .channel { display: flex; flex-direction: column; gap: 8px; margin-top: 4px; }
  .label { font-size: 13.5px; font-weight: 600; }
</style>
