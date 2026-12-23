<script lang="ts">
  import { onMount } from "svelte";
  import { chatFixture, fakePanel } from "../../../fixtures/index.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { Chat } from "../chat/chat.svelte.ts";
  import ChatView from "../chat/ChatView.svelte";
  import type { History, SessionEvent } from "../chat/types.ts";

  /** The chat of a coordinator on made-up sessions. */
  interface Props {
    stale?: boolean;
    /** The new session is on its way. */
    busy?: boolean;
    tokens?: number | null;
    /** The session replaces another one: nothing said yet, or a talk already. */
    fresh?: "no" | "empty" | "talk";
    /** The replaced one has one before it too. */
    earlier?: boolean;
    width?: number;
  }
  let { stale = false, busy = false, tokens = 84_000, fresh = "no", earlier = false, width = 760 }: Props = $props();
  const HOUR = 3_600_000;
  const SID = "claude-5e1a2b3c";
  const OLD = "claude-4d0f1a2b";

  const ago = (ms: number) => new Date(Date.now() - ms).toISOString();
  function talk(pairs: [string, string][], at: string, size: number | null = null): SessionEvent[] {
    let seq = 0;
    const next = (turn: number, body: object) => ({ v: 1, seq: ++seq, at, turn, ...body }) as SessionEvent;
    return pairs.flatMap(([user, said], i) => [
      next(i + 1, { kind: "turn_start" }),
      next(i + 1, { kind: "user", text: user }),
      next(i + 1, { kind: "text", text: said }),
      ...(size ? [next(i + 1, { kind: "usage", context: size, window: 200_000 })] : []),
      next(i + 1, { kind: "turn_end", reason: "stop" }),
    ]);
  }
  const history = (sid: string, events: SessionEvent[], more: object = {}): History =>
    ({ sid, status: { ...chatFixture().status, status: "idle", queued: [], started_at: ago(HOUR), ...more }, events });

  const before = (): [string, string][] => [
    [T("Добавь подсказки в поиск", "Add suggestions to the search"), T("Поставил в очередь: search-suggest.", "Queued: search-suggest.")],
    [T("А экспорт в CSV уже в работе?", "Is the CSV export in progress?"), T("Да, csv-export на ревью.", "Yes, csv-export is in review.")],
  ];
  const after = (): [string, string][] =>
    [[T("Исправь опечатку в шапке", "Fix the typo in the header"), T("Поставил в очередь: header-typo.", "Queued: header-typo.")]];

  const panel = fakePanel({
    [`GET /api/session/${SID}/history`]: () => (fresh === "no"
      ? history(SID, talk(before(), ago(stale ? 3.2 * HOUR : 60_000), tokens))
      : history(SID, fresh === "talk" ? talk(after(), ago(60_000)) : [], { previous: OLD })),
    [`GET /api/session/${OLD}/history`]: () => history(OLD, talk(before(), ago(5 * HOUR)), earlier ? { previous: "claude-3c9e0f1a" } : {}),
  });
  const chat = new Chat(panel, "shop-api", null);
  onMount(() => {
    chat.bind(SID);
    return () => chat.stop();
  });
</script>

<div class="column" style:width="{width}px">
  <ChatView {chat} role="coordinator" fresh={{ busy, start: () => undefined }} />
</div>

<style>
  .column { position: relative; height: 620px; max-width: 100%; background: var(--surface); box-shadow: 0 0 0 1px var(--line); }
</style>
