<script lang="ts">
  import { onMount } from "svelte";
  import { sessionModels, sessionTools } from "../../../fixtures/chats.ts";
  import { chatFixture, fakePanel, fixture, json } from "../../../fixtures/index.ts";
  import { setPanel } from "../../../lib/panel.svelte.ts";
  import { findProject, findTask } from "../../../lib/tasks.ts";
  import type { Task } from "../../../lib/types.ts";
  import { BoardWindows, ChatActions, questionsOf } from "../../board/index.ts";
  import { Chat } from "../chat/chat.svelte.ts";
  import ChatView from "../chat/ChatView.svelte";
  import PlanQuestionsCard from "../chat/PlanQuestionsCard.svelte";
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
    /** The panel on the server. The second file of a message: it is on its way without an end, or the proxy refuses it. */
    server?: "" | "slow" | "refused";
    /** What the task waits for: it changes the task of the chat, so the chat has its strip. */
    task?: Partial<Task> | undefined;
    /** A limit that the task can wait at. */
    held?: boolean;
    /** Opens the background tasks side panel initially. */
    tasksOpen?: boolean;
  }
  let { history = chatFixture, answers = "history", session = true, prepare, width = 760, readOnly = false, server = "", task, held = false, tasksOpen = false }: Props = $props();
  const SID = "opencode-5e1a2b3c";
  const projectKey = () => (server ? "n2/shop-api" : "shop-api");

  /** The state of the service with the task as the story tells; its current session is the one of the chat. */
  function state(mode: "local" | "server") {
    const snapshot = fixture("console", mode);
    const found = findTask(snapshot, projectKey(), "search-suggest");
    if (found && task) Object.assign(found, { session: { ...found.session, id: SID } }, task);
    if (held) {
      const hold = {
        provider: "claude", name: "Claude", at: snapshot.now, waiting: 2,
        windows: [{ id: "session", used_percent: 92, threshold_percent: 90, resets_at: new Date(Date.now() + 2 * 36e5).toISOString() }],
      };
      snapshot.limits = { ...snapshot.limits!, holds: [hold] };
    }
    return snapshot;
  }

  function make() {
    const mode = server ? "server" : "local";
    let uploads = 0;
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
      "GET /api/state": () => state(mode),
      "POST /api/files": () => {
        if (++uploads === 1) return { file: "f1" };
        return server === "slow" ? new Promise<object>(() => undefined) : new Response("<h1>413 Request Entity Too Large</h1>", { status: 413 });
      },
    }, { mode });
    if (server || task) void panel.store.load();
    setPanel(panel);
    return { panel, chat: new Chat(panel, projectKey(), "search-suggest") };
  }
  const { panel, chat } = make();
  const project = $derived(findProject(panel.store.state, projectKey()));
  const found = $derived(findTask(panel.store.state, projectKey(), "search-suggest"));
  const planQuestions = $derived(task && found ? questionsOf(found) : []);
  const planPr = $derived(found?.pr && found.pr_url ? { number: found.pr, url: found.pr_url } : null);
  onMount(() => {
    chat.readOnly = readOnly;
    chat.bind(session ? SID : null);
    prepare?.(chat);
    return () => chat.stop();
  });
</script>

{#snippet feedEnd()}
  {#if planQuestions.length > 0 && !chat.pending}
    <PlanQuestionsCard
      questions={planQuestions}
      pr={planPr}
      sending={chat.sending || chat.modelSaving}
      updating={chat.running || (!!chat.sendingMessage && !chat.sending)}
      readOnly={chat.readOnly || chat.cutOff || chat.phase !== "ready"}
      onsend={(text) => chat.sendText(text)}
      onlink={(href, outside) => chat.openLink(href, outside)}
    />
  {/if}
{/snippet}
{#snippet actions()}
  {#if task && project && found}<ChatActions {project} task={found} sid={SID} />{/if}
{/snippet}
<div class="column" style:width="{width}px">
  <ChatView {chat} {feedEnd} {actions} defaultTasksOpen={tasksOpen} role={readOnly ? "reviewer" : "worker"} note={session ? "" : "The task has no session yet — the tab comes alive by itself when the session starts."} />
</div>
{#if task}<BoardWindows />{/if}

<style>
  .column { position: relative; display: flex; flex-direction: column; height: 760px; max-width: 100%; background: var(--surface); box-shadow: 0 0 0 1px var(--line); }
</style>
