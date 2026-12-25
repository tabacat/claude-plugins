<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import type { LimitHold, LimitHoldWindow } from "../../lib/types.ts";
  import { percent, resetTime, windowLabel } from "./limits.ts";

  /** The subscriptions whose use reached the threshold of the user: their agents wait for the button. */
  interface Props {
    holds: LimitHold[];
    /** Allows the windows that the user sees here, not the ones that came since. → the error text, or null. */
    allow: (provider: string, windows: string[]) => Promise<string | null>;
  }
  let { holds, allow }: Props = $props();
  let busy = $state("");
  let failed = $state<{ provider: string; text: string } | null>(null);

  function reached(window: LimitHoldWindow): string {
    const [used, threshold] = [percent(window.used_percent), percent(window.threshold_percent)];
    const head = `${windowLabel(window.id)}: ` + T(`${used} при пороге ${threshold}`, `${used}, threshold ${threshold}`);
    if (Date.parse(window.resets_at) <= Date.now()) return head + T(", окно уже сбросилось", ", the window has reset since");
    const at = resetTime(window.resets_at);
    return head + T(`, сброс ${at}`, `, resets ${at}`);
  }

  function waiting(count: number): string {
    if (!count) return T("Новые ходы агентов на этой подписке не начнутся.", "Agents on this subscription start no new turn.");
    return T(`Ждут задачи: ${count}. Задачи на других подписках идут.`, `Tasks waiting: ${count}. Tasks on other subscriptions go on.`);
  }

  async function press(hold: LimitHold): Promise<void> {
    if (busy) return;
    busy = hold.provider;
    failed = null;
    const text = await allow(hold.provider, hold.windows.map(({ id }) => id));
    if (text) failed = { provider: hold.provider, text };
    busy = "";
  }
</script>

{#each holds as hold (hold.provider)}
  <section aria-label={T(`${hold.name}: пауза по лимиту`, `${hold.name}: paused at the limit`)}>
    <h3>{T(`${hold.name} ждёт разрешения`, `${hold.name} waits for your permission`)}</h3>
    {#each hold.windows as window (window.id)}<p>{reached(window)}</p>{/each}
    <p class="muted">{waiting(hold.waiting)}</p>
    {#if failed?.provider === hold.provider}<p class="error" role="alert">{failed.text}</p>{/if}
    <Button variant="primary" size="s" disabled={busy !== ""} onclick={() => press(hold)}
      title={T("Эти пороги не сработают снова до сброса своих окон", "These thresholds do not stop the work again until their windows reset")}>
      {busy === hold.provider ? T("Разрешаю…", "Allowing…") : T("Разрешить работу", "Allow the work")}
    </Button>
  </section>
{/each}

<style>
  section { display: flex; flex-direction: column; align-items: flex-start; gap: 4px; padding: 10px 12px 12px; border-top: 1px solid var(--rule); }
  h3 { font-size: 13px; font-weight: 650; color: var(--w-wait); margin: 0; }
  p { font-size: 12.5px; line-height: 1.4; color: var(--ink-2); margin: 0; overflow-wrap: anywhere; }
  .muted { color: var(--muted); }
  .error { color: var(--w-fail); }
  section :global(.btn) { margin-top: 5px; }
</style>
