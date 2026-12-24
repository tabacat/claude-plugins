import { beforeEach, describe, expect, test } from "vitest";
import { setLang } from "../../../lib/lang.svelte.ts";
import { event, resetPage } from "../testing/service.ts";
import { editText, feedRows, type Row } from "./feed.ts";
import type { SessionEvent, ToolEvent } from "./types.ts";
import { workSummary, workTime } from "./work.ts";

beforeEach(() => {
  resetPage();
  setLang("en");
});

let id = 0;
const at = (minute: number) => new Date(Date.UTC(2026, 0, 1, 0, minute)).toISOString();
const start = (minute = 0) => event({ kind: "turn_start", model: "m", at: at(minute) });
const end = (minute = 0, reason = "stop") => event({ kind: "turn_end", reason, at: at(minute) });
const user = (text: string, minute = 0) => event({ kind: "user", text, source: "panel", at: at(minute) });
const text = (value: string, minute = 0) => event({ kind: "text", text: value, at: at(minute) });
const tool = (name: string, more: Partial<ToolEvent> = {}) => event({ kind: "tool", id: `t${++id}`, name, status: "done", ...more }) as SessionEvent & ToolEvent;

/** A row in a word: the texts, the calls of a run, `(…)` around what a fold hides. */
const short = (row: Row): string => {
  const body = row.kind === "tools" ? row.tools.map((item) => item.tool.name).join("+") : row.kind === "text" || row.kind === "user" || row.kind === "pill" ? row.text : row.kind;
  return row.fold ? `(${body})` : body;
};
const shown = (events: SessionEvent[], active = false) => feedRows(events, active).map(short).filter((one) => one !== "head");

describe("runs of calls", () => {
  test("a run ends where something is said or asked; what the feed does not show leaves it whole", () => {
    const events = [start(), tool("Read"), event({ kind: "usage", input: 1 }), tool("Bash"), text("so"), tool("Edit"), event({ kind: "ask", id: "q", ask_kind: "question", text: "?" }), tool("Bash")];
    expect(shown(events)).toEqual(["Read+Bash", "so", "Edit", "ask", "Bash"]);
  });

  test("a run keeps its key while it grows", () => {
    const events = [start(), tool("Read"), tool("Bash")];
    const key = (list: SessionEvent[]) => feedRows(list).find((row) => row.kind === "tools")!.key;
    expect(key(events)).toBe(key(events.slice(0, 2)));
  });

  test("the running call shows only while the turn runs", () => {
    const events = [start(), tool("Read"), tool("Bash", { status: "running" })];
    const live = (active: boolean) => feedRows(events, active).flatMap((row) => (row.kind === "tools" ? [row.live?.name] : []));
    expect(live(true)).toEqual(["Bash"]);
    expect(live(false)).toEqual([undefined]); // the session broke and the call never ended
  });
});

test("the agent is named once until the user writes, also when its model changes", () => {
  const events = [start(), user("a"), text("one"), end(), event({ kind: "turn_start", model: "other", effort: "high" }), text("two"), user("b"), text("three")];
  expect(feedRows(events).map(short)).toEqual(["a", "head", "one", "two", "b", "head", "three"]);
});

describe("the notice of a turn that broke", () => {
  const notice = (error: string) => shown([start(), event({ kind: "turn_end", reason: "error", error, at: at(0) })]).at(-1);

  test("a lost connection says what broke and what to do, then the original text", () => {
    const original = "API Error: Connection refused (ECONNREFUSED)";
    expect(notice(original)).toMatch(/connection to the model's API was lost.*write to the session.*ECONNREFUSED\)\)$/);
  });

  test("another error stays as it is", () => {
    expect(notice("The provider answered 529: overloaded")).toBe("The provider answered 529: overloaded");
  });
});

describe("the fold of a turn", () => {
  test("a finished turn keeps its last words, also with a call after them", () => {
    const work = [start(), user("do it"), text("I look"), tool("Read"), text("done"), tool("Bash")];
    expect(shown(work, true)).toEqual(["do it", "I look", "Read", "done", "Bash"]);
    expect(shown([...work, end()])).toEqual(["do it", "fold", "(I look)", "(Read)", "done", "(Bash)"]);
  });

  test("a turn without calls has nothing to fold", () => {
    expect(shown([start(), user("hi"), text("one"), text("two"), end()])).toEqual(["hi", "one", "two"]);
  });

  test.each(["interrupted", "error"])("a turn that ended as %s stays open to view until the next one", (reason) => {
    const work = [start(), tool("Read"), text("half"), end(0, reason)];
    expect(shown(work).slice(0, 2)).toEqual(["Read", "half"]);
    const later = shown([...work, start()]);
    expect(later.slice(0, 3)).toEqual(["fold", "(Read)", "half"]);
    expect(later).toHaveLength(4); // the notice about the end stays
  });

  test("a turn that broke without an end folds when the next one starts", () => {
    expect(shown([start(), tool("Read"), start(), tool("Bash")], true)).toEqual(["fold", "(Read)", "Bash"]);
  });

  test("a message in the middle of a turn divides its work, and nothing folds before the turn ends", () => {
    const work = [start(), user("do it"), tool("Read"), text("half"), user("and this"), tool("Bash"), text("done")];
    expect(shown(work, true)).toEqual(["do it", "Read", "half", "and this", "Bash", "done"]);
    expect(shown([...work, end()])).toEqual(["do it", "fold", "(Read)", "half", "and this", "fold", "(Bash)", "done"]);
  });

  test("questions and notices stay in view", () => {
    const events = [start(), tool("Read"), event({ kind: "ask", id: "q", ask_kind: "question", text: "?" }), event({ kind: "system", text: "compacted" }), tool("Bash"), text("done"), end()];
    expect(shown(events)).toEqual(["fold", "(Read)", "ask", "compacted", "(Bash)", "done"]);
  });

  test("the wait for an answer is not work", () => {
    const events = [
      start(0), tool("Read", {}), event({ kind: "ask", id: "q", ask_kind: "question", text: "?", at: at(2) }),
      event({ kind: "answer", ask_id: "q", reply: "yes", at: at(30) }), text("done", 33), end(33),
    ];
    expect(feedRows(events).find((row) => row.kind === "fold")).toMatchObject({ ms: 5 * 60_000 });
  });
});

describe("a changed message", () => {
  const inTurn = (turn: number, ...events: SessionEvent[]) => events.map((one): SessionEvent => ({ ...one, turn }));
  const again = (replaces: number, rewound: boolean) => event({ kind: "turn_start", model: "m", replaces, rewound });
  const stopped = (turn: number, words: string, first = start()) => inTurn(turn, first, user(words), tool("Read"), text(`half of ${words}`), end(0, "interrupted"));
  const before = inTurn(1, start(), user("hello"), text("hi"), end());
  const marks = (events: SessionEvent[]) => feedRows(events).flatMap((row) => (row.kind === "user" ? [[row.text, row.replaces]] : []));
  /** What lies in the fold of the earlier versions, by its key, and what does not. */
  const layers = (events: SessionEvent[]) => {
    const rows = feedRows(events).filter((row) => row.kind === "user" || row.kind === "text" || row.kind === "versions");
    const words = (list: Row[]) => list.map((row) => ("text" in row ? row.text : row.kind));
    const keys = [...new Set(rows.flatMap((row) => row.version ?? []))];
    return { shown: words(rows.filter((row) => !row.version)), folds: keys.map((key) => [key, words(rows.filter((row) => row.version === key))]) };
  };

  test("after a rewind the old turn lies in one fold in its place, with its own fold inside", () => {
    const events = [...before, ...stopped(2, "first"), ...inTurn(3, again(2, true), user("second"), text("done"), end())];
    expect(layers(events)).toEqual({ shown: ["hello", "hi", "versions", "second", "done"], folds: [["v2", ["first", "half of first"]]] });
    expect(marks(events)).toEqual([["hello", undefined], ["first", undefined], ["second", "rewind"]]);
    const rows = feedRows(events);
    expect(rows.find((row) => row.kind === "versions")!.key).toBe("v2");
    expect(rows.find((row) => row.kind === "tools")).toMatchObject({ version: "v2", fold: rows.find((row) => row.kind === "fold")!.key });
  });

  test("a message that is changed again keeps one fold with all its versions", () => {
    const once = [...before, ...stopped(2, "first"), ...stopped(3, "second", again(2, true))];
    const events = [...once, ...inTurn(4, again(3, true), user("third"))];
    expect(layers(events)).toEqual({ shown: ["hello", "hi", "versions", "third"], folds: [["v2", ["first", "half of first", "second", "half of second"]]] });
    const key = (list: SessionEvent[]) => feedRows(list).find((row) => row.kind === "versions")!.key;
    expect(key(events)).toBe(key(once)); // an open fold stays open
  });

  test("two messages that were changed have two folds", () => {
    const one = [...stopped(1, "a"), ...inTurn(2, again(1, true), user("b"), end())];
    expect(layers([...one, ...stopped(3, "c"), ...inTurn(4, again(3, true), user("d"))]).folds.map(([key]) => key)).toEqual(["v1", "v3"]);
  });

  test("after a correction nothing is hidden, and only the first message of the turn has the mark", () => {
    const events = [...stopped(1, "first"), ...inTurn(2, again(1, false), user("second"), text("ok"), user("and more"))];
    expect(layers(events)).toEqual({ shown: ["first", "half of first", "second", "ok", "and more"], folds: [] });
    expect(marks(events)).toEqual([["first", undefined], ["second", "correction"], ["and more", undefined]]);
  });

  test("a correction that is changed with a rewind hides only itself", () => {
    const events = [...stopped(1, "first"), ...stopped(2, "second", again(1, false)), ...inTurn(3, again(2, true), user("third"))];
    expect(layers(events)).toEqual({ shown: ["first", "half of first", "versions", "third"], folds: [["v2", ["second", "half of second"]]] });
  });

  test("the editor starts from all messages of a turn that goes away, else from the last one", () => {
    const answer = event({ kind: "user", text: "yes", source: "answer" });
    const events = [...before, ...inTurn(2, start(), user("look"), text("so"), answer, user("and this"), end(0, "interrupted"))];
    expect(editText(events, { turn: 2, rewind: true })).toBe("look\n\nand this");
    expect(editText(events, { turn: 2, rewind: false })).toBe("and this");
  });
});

describe("the words", () => {
  const read = (path: string) => tool("Read", { input: { file_path: path } });

  test("a file read twice is one file", () => {
    expect(workSummary([read("a"), read("a"), read("b")])).toBe("Read 2 files");
  });

  test("changes and commands come before what was looked at; the rest is counted", () => {
    const tools = [read("a"), tool("Grep"), tool("Bash"), tool("apply_patch", { diff: [{ path: "a", added: 1, removed: 0 }, { path: "b", added: 1, removed: 0 }] }), tool("Bash")];
    expect(workSummary(tools)).toBe("Ran 2 commands, edited 2 files, 2 other actions");
  });

  test("the order is that of the work", () => {
    expect(workSummary([read("a"), tool("shell")])).toBe("Read 1 file, ran 1 command");
    expect(workSummary([tool("mcp__x__y"), tool("mcp__x__z")])).toBe("Made 2 calls");
  });

  test("Russian", () => {
    setLang("ru");
    expect(workSummary([...["a", "b", "c", "d", "e"].map(read), tool("Bash"), tool("Bash"), tool("Grep")])).toBe("Прочитал 5 файлов, выполнил 2 команды, ещё 1 действие");
  });

  test.each([[0, "1 s"], [45_000, "45 s"], [120_000, "2 min"], [130_000, "2 min 10 s"], [3_900_000, "1 h 5 min"]])("%i ms", (ms, words) => {
    expect(workTime(ms)).toBe(words);
  });
});
