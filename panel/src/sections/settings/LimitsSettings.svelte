<script lang="ts">
  import { tick } from "svelte";
  import Button from "../../kit/Button.svelte";
  import Checkbox from "../../kit/Checkbox.svelte";
  import { toast } from "../../kit/toast.svelte.ts";
  import { clock } from "../../lib/format.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import type { LimitProvider } from "../../lib/types.ts";
  import ApprovalThresholds from "./ApprovalThresholds.svelte";
  import { machine } from "./machine.svelte.ts";

  const panel = getPanel();
  const { store } = panel;
  const settings = machine(panel);
  const { values } = $derived(settings);

  const providers = $derived(store.state?.limits?.providers ?? []);
  const pollSettings = $derived((values?.limits_providers ?? []).flatMap((provider) => (provider.poll_setting ? [provider.poll_setting] : [])));

  function isPollKey(key: string): key is "claude_usage_poll" {
    return key === "claude_usage_poll";
  }

  function pollChecked(key: string): boolean {
    return isPollKey(key) ? !!values && values[key] !== false : false;
  }

  function savePoll(key: string, checked: boolean): void {
    if (isPollKey(key)) void settings.save(key, checked);
  }

  function source(provider: LimitProvider | undefined): string {
    const from = provider?.source_label ?? provider?.source ?? "";
    return [provider?.plan && T("план ", "plan ") + provider.plan, from].filter(Boolean).join(" · ");
  }
  function received(provider: LimitProvider | undefined): string {
    if (provider?.status !== "ok") return provider?.note ?? "";
    return provider.fetched_at ? T("получены в ", "fetched at ") + clock(provider.fetched_at) : "";
  }

  /** The key is only in this field, and only while the form is open. */
  let key = $state("");
  let asking = $state(false);
  let saving = $state(false);
  let field = $state<HTMLInputElement>();
  let button = $state<HTMLButtonElement>();

  async function ask(open: boolean): Promise<void> {
    asking = open;
    key = "";
    await tick();
    (open ? field : button)?.focus();
  }

  async function saveKey(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    const value = key.trim();
    if (!value || saving) return; // an empty value would delete the key
    saving = true;
    if (await settings.setOpencodeKey(value)) {
      await ask(false);
      toast(T("Ключ opencode сохранён", "opencode key saved"));
    }
    saving = false;
  }

  function keydown(event: KeyboardEvent): void {
    if (event.key !== "Escape") return;
    event.preventDefault();
    event.stopPropagation();
    void ask(false);
  }

  const EXHAUSTED = $derived([
    { value: "pause", label: T("пауза до сброса", "pause until reset") },
    { value: "ask", label: T("спросить: другая модель или ждать сброса", "ask: another model or wait for reset") },
  ] as const);
</script>

{#snippet about(provider: LimitProvider | undefined)}
  {const from = $derived(source(provider))}
  {const word = $derived(received(provider))}
  {from}{#if word}{from ? " · " : ""}<span class={provider?.status === "ok" ? "ok" : "warn"}>{word}</span>{/if}
{/snippet}

<div class="grid">
  {#if !providers.length}
    <span class="label">{T("Источники", "Sources")}</span>
    <span class="source"><span class="muted">{T("лимиты видны в панели службы", "limits are shown in the service panel")}</span></span>
  {:else}
    {#each providers as provider (provider.id)}
      <span class="label">{provider.name}</span>
      <span class="source">{@render about(provider)}</span>
    {/each}
  {/if}

  {#if values?.opencode_key_set !== undefined}
    <span class="label">{T("Ключ API", "API key")}</span>
    <span class="line wrap">
      {#if !values.opencode_key_set}
        <span class="source warn">{T("не указан", "not set")}</span>
      {/if}
      <Button class="small" bind:element={button} disabled={!values} aria-expanded={asking} onclick={() => ask(!asking)}>{values.opencode_key_set ? T("Сменить ключ", "Change key") : T("Указать ключ", "Set key")}</Button>
    </span>
    {#if asking}
      <form class="line second" autocomplete="off" onsubmit={saveKey}>
        <input type="password" autocomplete="off" spellcheck="false" placeholder={T("ключ opencode Go", "opencode Go key")} aria-label={T("Ключ opencode Go", "opencode Go key")}
          bind:value={key} bind:this={field} onkeydown={keydown} />
        <Button type="submit" variant="primary" class="small" disabled={saving}>{T("Сохранить", "Save")}</Button>
        <Button class="small" onclick={() => ask(false)}>{T("Отмена", "Cancel")}</Button>
      </form>
    {/if}
  {/if}

  <label for="settings-warn" class="label">{T("Предупреждать с", "Warn from")}</label>
  <span class="line">
    <select id="settings-warn" value={String(values?.limits_warn_percent ?? "")} disabled={!values} onchange={(event) => settings.save("limits_warn_percent", Number(event.currentTarget.value))}>
      {#each [80, 90, 95] as percent (percent)}<option value={String(percent)}>{percent} %</option>{/each}
    </select>
  </span>

  <span class="label top">{T("Ждать разрешения с", "Wait for permission from")}</span>
  <ApprovalThresholds values={values ? (values.limits_approval ?? {}) : undefined} providers={values?.limits_providers} save={(provider, window, percent) => settings.saveThreshold(provider, window, percent)} />

  <span class="label">{T("Темп выше цели", "Pace above target")}</span>
  <Checkbox checked={values?.limits_pace_notify ?? false} disabled={!values} onchange={(event) => settings.save("limits_pace_notify", event.currentTarget.checked)}>
    <span class="text">{T("уведомлять при риске исчерпания до сброса", "notify if limit will run out before reset")}</span>
  </Checkbox>

  {#each pollSettings as poll (poll.key)}
    <span class="label">{poll.label}</span>
    <Checkbox checked={pollChecked(poll.key)} disabled={!values} onchange={(event) => savePoll(poll.key, event.currentTarget.checked)}>
      <span class="text">{poll.text}</span>
    </Checkbox>
  {/each}

  <span class="label">{T("Исчерпан лимит", "Limit exhausted")}</span>
  <span class="radios" role="radiogroup" aria-label={T("Исчерпан лимит", "Limit exhausted")}>
    {#each EXHAUSTED as { value, label } (value)}
      <label class="radio">
        <input type="radio" name="settings-exhausted" {value} disabled={!values} checked={values?.limits_on_exhausted === value} onchange={() => settings.save("limits_on_exhausted", value)} />
        <span class="text">{label}</span>
      </label>
    {/each}
  </span>
</div>

<style>
  .grid { display: grid; grid-template-columns: 220px minmax(0, 1fr); gap: 12px 24px; align-items: center; }
  .label { font-size: 13.5px; }
  .top { align-self: start; margin-top: 7px; }
  .second { grid-column: 2; }
  .line { display: inline-flex; align-items: center; gap: 10px; }
  .wrap { flex-wrap: wrap; }
  .source, .text { font-size: 13px; color: var(--ink-2); }
  .muted { color: var(--muted); }
  .ok { color: var(--st-ok); }
  .warn { color: var(--st-warn); }
  .hint { font-size: 12.5px; color: var(--muted); }
  .grid :global(.small) { min-height: 30px; }
  input[type="password"] { width: 320px; min-width: 0; height: 34px; padding: 0 10px; }
  select { width: 110px; height: 34px; padding: 0 10px; }
  .radios { display: flex; flex-direction: column; gap: 6px; }
  .radio { display: flex; align-items: center; gap: 10px; cursor: pointer; }
  .radio input { width: 16px; height: 16px; margin: 3px 3px 0 5px; accent-color: var(--ink); flex: none; }
</style>
