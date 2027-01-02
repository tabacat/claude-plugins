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
  const EXPLAINED: AskEvent = {
    kind: "ask", id: "q3", ask_kind: "question", text: "When is the search index too old?",
    questions: [{
      key: "When is the search index too old?", header: "Old index", text: "When is the search index too old?",
      options: ["An hour without an update and 50 rows or more", "An hour without an update", "Also without a pause, when the index is large"],
      descriptions: [
        "My advice: a small index is rebuilt in a moment, and a warning would only be in the way.",
        "Simpler to explain, but the warning also comes for an index of three rows.",
        "",
      ],
      multiple: false, custom: true,
    }],
  };
  const PARTS: AskEvent = {
    kind: "ask", id: "q4", ask_kind: "question", text: "How do I sort the suggestions?\nWhat does a row show?",
    questions: [
      { key: "sort", header: "Order", text: "How do I sort the suggestions?", options: ["By popularity", "By name"], multiple: false, custom: true },
      { key: "show", header: "Row", text: "What does a row show?", options: ["Title", "Price", "Picture"], multiple: true, custom: true },
    ],
  };
  const LONG = Array.from({ length: 600 }, (_, i) => `test ${i + 1} passed`).join("\n");
  const MARKDOWN = "## What I did\n\nThe suggestions are in `search/suggest.py`, **sorted by popularity**.\n\n- two letters or more\n- at most eight rows\n\n```python\n"
    + "def suggest(prefix, limit=8):\n    return rank(index.prefix(prefix))[:limit]\n```\n\n1. tests\n2. docs, see [the guide](https://example.com)\n\n<b>Markup stays text</b>";
  const TABLE = "| Query | Rows | Time | Note |\n|---|--:|:-:|---|\n| `te` | 8 | 12 ms | from the index |\n| **tea** | 3 | 9 ms | [the guide](https://example.com) |\n| a long query with many words | 0 | 31 ms | falls back to `search/index.py` |";
  const TYPED = "> at most eight rows\n> sorted by popularity, and this quote is so long that it does not fit into one line of the field\nMake it **ten**, in `search/suggest.py`:\n```python\nlimit = 10\n```\n>this line is not a quote\nThen run `npm test`";
  const picture =(width: number, height: number, color: string) =>
    new File([`<svg xmlns="http://www.w3.org/2000/svg" width="${width}" height="${height}"><rect width="100%" height="100%" fill="${color}"/></svg>`],
      "image.svg", { type: "image/svg+xml" });
</script>

<Story name="Question of two parts" />
<Story name="Question with explained options" args={{ history: after([{ kind: "text", text: "I know how the index works. One decision is yours." }, EXPLAINED], { status: "waiting" }) }} />
<Story name="Question with explained options, narrow" args={{
  width: 340, history: after([{ kind: "text", text: "I know how the index works. One decision is yours." }, EXPLAINED], { status: "waiting" }),
}} />
<Story name="Question without options" args={{
  history: after([
    { kind: "text", text: "I need one detail before I write the migration." },
    { kind: "ask", id: "q5", ask_kind: "question", text: "Which table name should store the audit trail?", options: [] },
  ], { status: "waiting" }),
}} />
<Story name="Messages" args={{ history: after([{ kind: "user", text: "Show me the result" }, { kind: "text", text: MARKDOWN }, { kind: "turn_end", reason: "stop" }]) }} />
<Story name="Tables and a message of the coordinator" args={{ history: after([
  { kind: "user", text: `${MARKDOWN}\n\n${TABLE}`, source: "queue" }, { kind: "text", text: `The numbers:\n${TABLE}\n\nAll is measured.` }, { kind: "turn_end", reason: "stop" },
]) }} />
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
<Story name="Server, files chosen" args={{
  server: "slow", history: after([]),
  prepare: (chat) => { chat.text = "The search field jumps, see the picture"; chat.files = [picture(320, 200, "teal"), new File(["abc"], "server.log")]; },
}} />
<Story name="Server, files on their way" args={{
  server: "slow", history: after([]),
  prepare: (chat) => { chat.text = "Look"; chat.files = [picture(320, 200, "teal"), new File(["abc"], "server.log"), new File(["abc"], "client.log")]; void chat.send(); },
}} />
<Story name="Server, the message came back with its files" args={{
  server: "refused", history: after([]),
  prepare: (chat) => { chat.text = "The search field jumps, see the picture"; chat.files = [picture(320, 200, "teal"), new File(["abc"], "server.log")]; void chat.send(); },
}} />
<Story name="Long message in the field" args={{
  history: after([]),
  prepare: (chat) => (chat.text = Array.from({ length: 14 }, (_, i) => `${i + 1}. The text reaches both edges of the field and the corners of the frame do not cut it. `.repeat(3)).join("\n")),
}} />
<Story name="Quotes, code and bold text while typing" args={{
  history: after([{ kind: "user", text: TYPED, source: "panel" }, { kind: "turn_end", reason: "stop" }]), prepare: (chat) => (chat.text = TYPED),
}} />
<Story name="Calls in a row" args={{
  history: after([
    { kind: "tool", id: "a1", name: "Read", title: "search/index.py", input: { file_path: "search/index.py" }, status: "done", output: "def index():" },
    { kind: "tool", id: "a2", name: "Read", title: "search/suggest.py", input: { file_path: "search/suggest.py" }, status: "done", output: "def suggest():" },
    { kind: "tool", id: "a3", name: "Bash", title: "Run the search tests", input: { command: "npm test -- search", description: "Run the search tests" }, status: "done", output: LONG },
    { kind: "tool", id: "a4", name: "Grep", title: "suggest", status: "done", output: "3 files" },
    { kind: "text", text: "The tests pass. Now the limit." },
    { kind: "tool", id: "a5", name: "Edit", title: "search/suggest.py", status: "done", diff: [{ path: "search/suggest.py", added: 4, removed: 1, patch: "@@ -1 +1 @@\n-limit=8\n+limit=10" }] },
    { kind: "tool", id: "a6", name: "Bash", title: "Run all the tests", status: "error", output: "1 test failed" },
    { kind: "text", text: "One test fails, I look at it." },
    { kind: "tool", id: "a7", name: "Read", title: "tests/search.py", status: "done" },
    { kind: "tool", id: "a8", name: "Bash", title: "Run the failed test", status: "running" },
  ], { status: "running", turn_at: new Date(Date.now() - 95_000).toISOString() }),
  prepare: (chat) => ["gitool:a1", "itool:a3"].forEach((key) => chat.open.add(key)),
}} />
<Story name="Finished turn, opened" args={{
  history: after([
    { kind: "turn_start", model: "sonnet", effort: "medium" },
    { kind: "user", text: "The reviewer has left two remarks, look at them.", source: "queue" },
    { kind: "text", id: "x1", text: "I look at the remarks." },
    { kind: "tool", id: "a1", name: "Read", title: "search/index.py", status: "done", output: "def index():" },
    { kind: "tool", id: "a2", name: "Bash", title: "Run the search tests", status: "done", output: "12 passed" },
    { kind: "text", text: "Now the limit." },
    { kind: "tool", id: "a3", name: "Edit", title: "search/suggest.py", status: "done", diff: [{ path: "search/suggest.py", added: 4, removed: 1 }] },
    { kind: "tool", id: "a4", name: "Bash", title: "Run all the tests", status: "done", output: "80 passed" },
    { kind: "text", text: "Both remarks are fixed: [search-suggest](http://127.0.0.1:8765/#open=search-suggest&project=ab12), [PR #61](https://example.com/pull/61)." },
    { kind: "turn_end", reason: "stop" },
  ]),
  prepare: (chat) => ["fitext:x1", "gitool:a1"].forEach((key) => chat.open.add(key)),
}} />
<Story name="Messages that wait" args={{
  history: after([
    { kind: "user", text: "The reviewer has left two remarks, look at them.", source: "queue" },
    { kind: "text", text: "I look at the remarks." },
    { kind: "user", text: "Start with the second one", source: "panel" },
    { kind: "tool", id: "a1", name: "Bash", title: "Run the tests", status: "running" },
  ], {
    status: "running", turn_at: new Date(Date.now() - 95_000).toISOString(),
    queued: [{ id: "m1", text: "And check the empty query" }, { id: "m2", text: "Then write what has changed in the docs, the page about the search needs it" }],
  }),
}} />
<Story name="Amendment that waits for the answer" args={{
  history: after([{ kind: "text", text: "I know how the index works. One decision is yours." }, QUESTION], {
    status: "waiting", queued: [{ id: "m1", text: "The user amended task search-suggest:\n\nShow **ten** rows, not eight.", source: "queue" }],
  }),
}} />
<Story name="Message that waits for the end of a compaction" args={{
  history: after([{ kind: "user", text: "Start with the second one", source: "panel" }], {
    status: "running", compacting: true, live: true, turn_at: new Date(Date.now() - 95_000).toISOString(), queued: [{ id: "m1", text: "And check the empty query", source: "panel" }],
  }),
}} />
<Story name="Messages held back by the usage limit" args={{
  history: after([{ kind: "turn_end", reason: "error", error: "You've hit your session limit" }], {
    status: "failed", limit: { at: new Date(Date.now() + 2 * 36e5).toISOString() },
    queued: [{ id: "m1", text: "And check the empty query" }, { id: "m2", text: "Then write what has changed in the docs" }],
  }),
}} />
<Story name="Message held back by the limit of a week, narrow" args={{
  width: 340, history: after([{ kind: "turn_end", reason: "error", error: "You've hit your weekly limit" }], {
    status: "failed", limit: { at: new Date(Date.now() + 3 * 864e5).toISOString() }, queued: [{ id: "m1", text: "And check the empty query" }],
  }),
}} />
<Story name="Usage limit still in force" args={{
  history: after([{ kind: "turn_end", reason: "error", error: "You've hit your session limit" }], {
    status: "failed", limit: { at: null }, queued: [{ id: "m1", text: "And check the empty query" }],
  }),
}} />
<Story name="Agent starts" args={{
  history: after([], {
    status: "running", turn_at: new Date(Date.now() - 4_000).toISOString(),
    arriving: [{ id: "p1", text: "The reviewer has left two remarks, look at them.", source: "queue" }, { id: "p2", text: "Start with the second one", source: "panel" }],
  }),
}} />
<Story name="Permission" args={{ history: after([{ kind: "ask", id: "q1", ask_kind: "permission", text: "Run `rm -r build`?" }], { status: "waiting" }) }} />
<Story name="Answered question" args={{ history: after([QUESTION, { kind: "answer", ask_id: "q2", reply: ["The new one"], text: "and drop the old one" }]) }} />
<Story name="Answered question of several parts" args={{ history: after([PARTS, { kind: "answer", ask_id: "q4", reply: "By popularity, Title, Price", replies: ["By popularity", "Title, Price"] }]) }} />
<Story name="Answered question of several parts, older log" args={{ history: after([PARTS, { kind: "answer", ask_id: "q4", reply: "By popularity, Title, Price" }]) }} />
<Story name="Read only (reviewer)" args={{ readOnly: true, history: after([QUESTION], { status: "waiting" }) }} />
<Story name="Error of a turn" args={{ history: after([{ kind: "turn_end", reason: "error", error: "The provider answered 529: overloaded" }], { status: "failed" }) }} />
<Story name="Session ended by a lost connection" args={{ history: after([
  { kind: "user", text: "Run the search tests", source: "panel" },
  { kind: "turn_end", reason: "error", error: "API Error: Connection refused — a firewall or proxy may be blocking it (ECONNREFUSED)" },
], { status: "failed" }) }} />
<Story name="No connection" args={{ answers: "error" }} />
<Story name="Loading" args={{ answers: "never" }} />
<Story name="No record of the session" args={{ answers: "gone" }} />
<Story name="No session yet" args={{ session: false }} />
<Story name="Waits: approval of the plan" args={{ task: { state: "plan_review", needs: "The plan waits for your approval", pr: 61, pr_url: "https://example.com/pull/61", pr_state: "draft" } }} />
<Story name="Waits: questions of the plan" args={{
  history: after([]),
  task: { state: "plan_review", needs: "The plan has questions", pr: 61, pr_url: "https://example.com/pull/61", questions: ["Which index do I take?\n- **Option A:** Rebuild the new index\n- **Option B:** Keep the old index", "How many rows does the list show?"] },
}} />
<Story name="Waits: stuck on protected paths" args={{
  task: {
    state: "needs_human", needs: "protected path `.github/**`: the check of the search index runs in CI. ".repeat(6),
    action: "Allow the path, then the task goes on.", asks_paths: true, wants_paths: [".github/**"],
  },
}} />
<Story name="Waits: usage limit" args={{ held: true, task: { limit_hold: { provider: "claude", role: "worker", at: "" } } }} />
<Story name="Waits: task is paused" args={{ task: { hold: { at: "", reason: "user" } } }} />
<Story name="Waits: on a phone" args={{
  width: 360, task: { state: "needs_human", needs: "The review does not pass: the reviewer and the worker disagree. ".repeat(5), pr: 61, pr_url: "https://example.com/pull/61" },
}} />
<Story name="Session stopped with a message that did not arrive" args={{
  history: after([], { status: "stopped", queued: [{ id: "m1", text: "And check the empty query" }] }),
}} />
<Story name="Context window" args={{ prepare: (chat) => setTimeout(() => (chat.contextOpen = true), 100) }} />
<Story name="Context almost full" args={{
  history: after([{ kind: "usage", input: 100, output: 100, context: 188_000, window: 1_000_000 }]), prepare: (chat) => setTimeout(() => (chat.contextOpen = true), 100),
}} />
<Story name="Context after a compaction" args={{
  history: after([{ kind: "system", code: "compacted", text: "The context is compacted" }]), prepare: (chat) => setTimeout(() => (chat.contextOpen = true), 100),
}} />
<Story name="Background tasks sidebar" args={{
  width: 1020, tasksOpen: true,
  history: after([
    { kind: "tool", id: "bg1", name: "agent", title: "Explore Dock.svelte layout", status: "running", input: { role: "Panel Layout Explorer" } },
    { kind: "tool", id: "bg2", name: "bash", title: "npm run dev -- --port 5173", status: "running", input: { run_in_background: true, command: "npm run dev -- --port 5173" }, output: "VITE v8.4.5  ready in 312 ms\n\n  ➜  Local:   http://localhost:5173/" },
    { kind: "tool", id: "bg3", name: "agent", title: "Check i18n and Storybook stories", status: "done", input: { role: "Stories Explorer" }, output: "Found 54 *.stories.svelte files.\nT(ru, en) helper in panel/src/lib/lang.svelte.ts." },
    { kind: "tool", id: "bg4", name: "bash", title: "vitest run src/kit/dock.test.ts", status: "error", input: { run_in_background: true, command: "vitest run src/kit/dock.test.ts" }, output: "FAIL src/kit/dock.test.ts > arrange > flexible stack\nAssertionError: expected 1224 to be 1200" },
    { kind: "plan", entries: [
      { title: "Redesign dock tabs in Visual Studio style", status: "done" },
      { title: "Add collapsible background tasks sidebar", status: "in_progress" },
    ] },
  ], { status: "running", turn_at: new Date(Date.now() - 45_000).toISOString() }),
}} />
