<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { chatFixture } from "../../../fixtures/index.ts";
  import type { AskEvent, History, SessionEvent, SessionStatus } from "../chat/types.ts";
  import ChatStage from "./ChatStage.svelte";

  const { Story } = defineMeta({ title: "Console/Chat", component: ChatStage, parameters: { layout: "fullscreen" } });

  type NewEvent<E> = E extends SessionEvent ? Omit<E, "v" | "seq" | "at" | "turn"> : never;
  /** The captured history without its question, then these events. */
  const after = (events: NewEvent<SessionEvent>[], status: Partial<SessionStatus> = {}) => (): History => {
    const captured = chatFixture();
    const before = captured.events.filter((event) => event.kind !== "ask");
    const now = new Date().toISOString();
    return {
      ...captured,
      status: { ...captured.status, status: "idle", ...status },
      events: [...before, ...events.map((event, i) => ({ v: 1, seq: 1000 + i, at: now, turn: 2, ...event }) as SessionEvent)],
    };
  };
  const QUESTION: AskEvent = { kind: "ask", id: "q2", ask_kind: "question", text: "Which index do I take?", options: ["The new one", "The old one"] };
  const LONG = Array.from({ length: 600 }, (_, i) => `test ${i + 1} passed`).join("\n");
  const MARKDOWN = "## What I did\n\nThe suggestions are in `search/suggest.py`, **sorted by popularity**.\n\n- two letters or more\n- at most eight rows\n\n```python\n"
    + "def suggest(prefix, limit=8):\n    return rank(index.prefix(prefix))[:limit]\n```\n\n1. tests\n2. docs, see [the guide](https://example.com)\n\n<b>Markup stays text</b>";
  const picture = (width: number, height: number, color: string) =>
    new File([`<svg xmlns="http://www.w3.org/2000/svg" width="${width}" height="${height}"><rect width="100%" height="100%" fill="${color}"/></svg>`],
      "image.svg", { type: "image/svg+xml" });
</script>

<Story name="Question of two parts" />
<Story name="Messages" args={{ history: after([{ kind: "user", text: "Show me the result" }, { kind: "text", text: MARKDOWN }, { kind: "turn_end", reason: "stop" }]) }} />
<Story name="Agent at work" args={{
  history: after([
    { kind: "tool", id: "a1", name: "bash", title: "npm test", status: "done", output: LONG },
    { kind: "tool", id: "a2", name: "edit", title: "search/index.py", status: "error", output: "The text to replace was not found" },
    { kind: "tool", id: "a3", name: "bash", title: "npm run build", status: "running" },
  ], { status: "running", turn_at: new Date(Date.now() - 95_000).toISOString() }),
  prepare: (chat) => ["itool:a1", "itool:prt_t2"].forEach((key) => chat.open.add(key)),
}} />
<Story name="Attached pictures and a file" args={{
  history: after([]),
  prepare: (chat) => (chat.files = [picture(320, 200, "teal"), picture(90, 300, "peru"), picture(1600, 200, "slateblue"), new File(["abc"], "server.log")]),
}} />
<Story name="Permission" args={{ history: after([{ kind: "ask", id: "q1", ask_kind: "permission", text: "Run `rm -r build`?" }], { status: "waiting" }) }} />
<Story name="Answered question" args={{ history: after([QUESTION, { kind: "answer", ask_id: "q2", reply: ["The new one"], text: "and drop the old one" }]) }} />
<Story name="Read only (reviewer)" args={{ readOnly: true, history: after([QUESTION], { status: "waiting" }) }} />
<Story name="Error of a turn" args={{ history: after([{ kind: "turn_end", reason: "error", error: "The provider answered 529: overloaded" }], { status: "failed" }) }} />
<Story name="No connection" args={{ answers: "error" }} />
<Story name="Loading" args={{ answers: "never" }} />
<Story name="No record of the session" args={{ answers: "gone" }} />
<Story name="No session yet" args={{ session: false }} />
<Story name="Context window" args={{ prepare: (chat) => setTimeout(() => (chat.contextOpen = true), 100) }} />
<Story name="Context almost full" args={{
  history: after([{ kind: "usage", input: 100, output: 100, context: 188_000, window: 1_000_000 }]), prepare: (chat) => setTimeout(() => (chat.contextOpen = true), 100),
}} />
<Story name="Context after a compaction" args={{
  history: after([{ kind: "system", code: "compacted", text: "The context is compacted" }]), prepare: (chat) => setTimeout(() => (chat.contextOpen = true), 100),
}} />
