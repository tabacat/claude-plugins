<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import Icon from "../../../kit/Icon.svelte";
  import { duration } from "../../../lib/format.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { kilo } from "./context.ts";

  /** The coordinator has been silent for long: what the next message costs, and a way to start afresh. `tokens`: the size of its context, if known. */
  interface Props {
    idleMs: number;
    tokens: number | null;
    /** The new session is on its way. */
    busy?: boolean;
    onfresh: () => void;
    onclose: () => void;
  }
  let { idleMs, tokens, busy = false, onfresh, onclose }: Props = $props();
  const size = $derived(tokens ? ` (${kilo(tokens)} ${T("токенов", "tokens")})` : "");
</script>

<div class="notice" role="status">
  <span class="text">
    <b>{T("Контекст устарел:", "The context is stale:")}</b>
    {T(`координатор молчит ${duration(idleMs / 60_000)}. Со следующим сообщением модель заново прочтёт всю переписку${size}, уже без кэша.`,
      `the coordinator has been silent for ${duration(idleMs / 60_000)}. With the next message the model reads the whole conversation${size} again, without the cache.`)}
  </span>
  <span class="actions">
    <Button size="s" disabled={busy} onclick={onfresh}>{busy ? T("Запускаю…", "Starting…") : T("Новая сессия", "New session")}</Button>
    <Button variant="icon" disabled={busy} aria-label={T("Скрыть предупреждение", "Hide the warning")} title={T("Скрыть предупреждение", "Hide the warning")}
      onclick={onclose}><Icon name="close" size={12} /></Button>
  </span>
</div>

<style>
  .notice {
    flex: none; display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; margin: 0 14px 6px; padding: 8px 8px 8px 14px; border-radius: 12px;
    background: var(--wait-soft); color: var(--wait-text); font-size: 12.5px; line-height: 1.45;
  }
  .text { flex: 1 1 240px; min-width: 0; }
  b { font-weight: 600; }
  .actions { display: flex; align-items: center; gap: 4px; margin-left: auto; }
</style>
