<script lang="ts">
  import { onMount } from "svelte";
  import { sessionModels, sessionTools } from "../../../fixtures/chats.ts";
  import { chatFixture, fakePanel, json } from "../../../fixtures/index.ts";
  import { Chat } from "../chat/chat.svelte.ts";
  import ChatView from "../chat/ChatView.svelte";
  import type { History } from "../chat/types.ts";

  /** One chat with a ready history. `answers`: the service has the session, does not answer, or has no such session. */
  interface Props {
    history?: () => History;
    answers?: "history" | "never" | "error" | "gone";
    /** Without one the task has no session yet. */
    session?: boolean;
    prepare?: (chat: Chat) => void;
    width?: number;
    /** The chat of a reviewer. */
    readOnly?: boolean;
  }
  let { history = chatFixture, answers = "history", session = true, prepare, width = 760, readOnly = false }: Props = $props();
  const SID = "opencode-5e1a2b3c";

  function make() {
    const panel = fakePanel({
      [`GET /api/session/${SID}/history`]: () => {
        if (answers === "never") return new Promise<object>(() => undefined);
        return answers === "history" ? history() : json({ error: "no session" }, answers === "gone" ? 404 : 500);
      },
      "POST /api/action": ({ body }) => {
        const { action, value } = body as { action: string; value?: { tool?: string } };
        if (action === "session_tools") return sessionTools(SID);
        return action === "session_models" ? sessionModels(SID, value?.tool) : {};
      },
    });
    return new Chat(panel, "shop-api", "search-suggest");
  }
  const chat = make();
  onMount(() => {
    chat.readOnly = readOnly;
    chat.setShown(true);
    chat.bind(session ? SID : null);
    prepare?.(chat);
    return () => chat.stop();
  });
</script>

<div class="column" style:width="{width}px">
  <ChatView {chat} role={readOnly ? "reviewer" : "worker"} note={session ? "" : "The task has no session yet — the tab comes alive by itself when the session starts."} />
</div>

<style>
  .column { position: relative; display: flex; flex-direction: column; height: 760px; max-width: 100%; background: var(--surface); box-shadow: 0 0 0 1px var(--line); }
</style>
