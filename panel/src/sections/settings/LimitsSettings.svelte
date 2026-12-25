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
  const claude = $derived(providers.find(({ id }) => id === "claude"));
  const opencode = $derived(providers.find(({ id }) => id === "opencode"));
  /** Only while Codex is enabled in the tools and found. */
  const codex = $derived(providers.find(({ id }) => id === "codex"));

  function source(provider: LimitProvider | undefined): string {
    const from = {
      claude_code: T("данные из Claude Code на этом компьютере", "data from Claude Code on this computer"),
      claude_api: T("от Claude по входу Claude Code, раз в 5 минут", "from Claude by the Claude Code login, every 5 minutes"),
      opencode_api: T("по ключу opencode", "by the opencode key"),
      codex_app_server: T("от Codex по его входу, раз в 5 минут", "from Codex by its own login, every 5 minutes"),
    }[provider?.source ?? ""];
    return [provider?.plan && T("план ", "plan ") + provider.plan, from].filter(Boolean).join(" · ");
  }
  function received(provider: LimitProvider | undefined): string {
    if (provider?.status !== "ok") return provider?.note ?? "";
    return provider.fetched_at ? T("получены в ", "fetched at ") + clock(provider.fetched_at) : "";
  }
  const noKey = $derived(values?.opencode_key_set === false);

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
    { value: "pause", label: T("ставить очередь на паузу до сброса — задачи продолжат с того же места", "pause the queue until the reset — tasks continue from the same place") },
    { value: "ask", label: T("спросить меня: продолжить на другой модели или ждать сброса", "ask me: continue on another model or wait for the reset") },
  ] as const);
</script>

{#snippet about(provider: LimitProvider | undefined)}
  {const from = $derived(source(provider))}
  {const word = $derived(received(provider))}
  {from}{#if word}{from ? " · " : ""}<span class={provider?.status === "ok" ? "ok" : "warn"}>{word}</span>{/if}
{/snippet}

<div class="grid">
  <span class="label">Claude</span>
  <span class="source">
    {#if !providers.length}
      <span class="muted">{T("лимиты видны в панели службы", "limits are shown in the service panel")}</span>
    {:else}
      {@render about(claude)}
    {/if}
  </span>

  <span class="label">opencode</span>
  <span class="line wrap">
    {#if source(opencode)}<span class="source">{source(opencode)}</span>{/if}
    {#if noKey}
      <span class="source warn">{T("нет ключа — лимиты не видны", "no key — limits are not shown")}</span>
    {:else if received(opencode)}
      <span class={["source", opencode?.status === "ok" ? "ok" : "warn"]}>{received(opencode)}</span>
    {/if}
    <Button class="small" bind:element={button} disabled={!values} aria-expanded={asking} onclick={() => ask(!asking)}>{values?.opencode_key_set ? T("Сменить ключ", "Change key") : T("Указать ключ", "Set key")}</Button>
  </span>
  {#if asking}
    <form class="line second" autocomplete="off" onsubmit={saveKey}>
      <input type="password" autocomplete="off" spellcheck="false" placeholder={T("ключ opencode Go", "opencode Go key")} aria-label={T("Ключ opencode Go", "opencode Go key")}
        bind:value={key} bind:this={field} onkeydown={keydown} />
      <Button type="submit" variant="primary" class="small" disabled={saving}>{T("Сохранить", "Save")}</Button>
      <Button class="small" onclick={() => ask(false)}>{T("Отмена", "Cancel")}</Button>
    </form>
  {/if}

  {#if providers.length}
    <span class="label">Codex</span>
    <span class="source">
      {#if codex}
        {@render about(codex)}
      {:else}
        <span class="muted">{T("не запрашивается: Codex выключен или не найден, включить его можно в «Инструментах»", "not asked: Codex is disabled or not found; enable it in “Tools”")}</span>
      {/if}
    </span>
  {/if}

  <label for="settings-warn" class="label">{T("Предупреждать с", "Warn from")}</label>
  <span class="line">
    <select id="settings-warn" value={String(values?.limits_warn_percent ?? "")} disabled={!values} onchange={(event) => settings.save("limits_warn_percent", Number(event.currentTarget.value))}>
      {#each [80, 90, 95] as percent (percent)}<option value={String(percent)}>{percent} %</option>{/each}
    </select>
    <span class="hint">{T("окно лимита краснеет в левой панели, приходит уведомление", "the limit window turns red in the left panel, a notification comes")}</span>
  </span>

  <span class="label top">{T("Ждать разрешения с", "Wait for permission from")}</span>
  <ApprovalThresholds values={values ? (values.limits_approval ?? {}) : undefined} save={(provider, window, percent) => settings.saveThreshold(provider, window, percent)} />

  <span class="label">{T("Темп выше цели", "Pace above target")}</span>
  <Checkbox checked={values?.limits_pace_notify ?? false} disabled={!values} onchange={(event) => settings.save("limits_pace_notify", event.currentTarget.checked)}>
    <span class="text">{T("уведомлять, если при нынешнем темпе лимит кончится до сброса", "notify if at the current pace the limit runs out before the reset")}</span>
  </Checkbox>

  <span class="label">{T("Точные данные Claude", "Exact Claude data")}</span>
  <Checkbox checked={!!values && values.claude_usage_poll !== false} disabled={!values} onchange={(event) => settings.save("claude_usage_poll", event.currentTarget.checked)}>
    <span class="text">{T("раз в 5 минут спрашивать расход у Claude по входу Claude Code на этом компьютере", "every 5 minutes ask Claude for the usage with the Claude Code login of this computer")}</span>
  </Checkbox>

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
