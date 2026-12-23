import { describe, expect, test } from "vitest";
import { draftOf, edit, EditHistory, replace, select, selectedText, settled, viewRange, viewText, type Draft } from "./editing.ts";
import type { Range } from "./typed.ts";

/** A draft from a picture: `|` is the caret or an end of the selection, a place in the message. */
function draft(picture: string): Draft {
  const [before, inside, after] = picture.split("|");
  const start = before!.length;
  const text = after === undefined ? before! + inside : before! + inside + after;
  return settled({ ...draftOf(text), start, end: after === undefined ? start : start + inside!.length }, true);
}
const picture = ({ text, start, end }: Draft) => (start === end ? `${text.slice(0, start)}|${text.slice(start)}` : `${text.slice(0, start)}|${text.slice(start, end)}|${text.slice(end)}`);
/** What stands on the screen, with the caret or the selection. */
const screen = (one: Draft) => {
  const [start, end] = viewRange(one);
  return picture({ ...one, text: viewText(one), start, end });
};
/** Selects a range of the view as the user does. */
const mark = (one: Draft, range: Range) => settled(select(one, range, false), true);

/** What the browser does to the view, then what the field makes of it. */
function type(one: Draft, words: string): Draft {
  const view = viewText(one);
  const [start, end] = viewRange(one);
  return settled(edit(one, view.slice(0, start) + words + view.slice(end), start + words.length, true), true);
}
function erase(one: Draft, before: number, after = 0): Draft {
  const view = viewText(one);
  const [start, end] = viewRange(one);
  return settled(edit(one, view.slice(0, start - before) + view.slice(end + after), start - before, true), true);
}

describe("the view of a message", () => {
  test.each([
    ["a **word** b|", "a word b|"],
    ["> a **b** c\n> d|", "> a b c\n> d|"],
    ["**a****b**|", "ab|"],
    ["a **wo|rd** **b**", "a **wo|rd** b"],
    ["2 ** 3 ** 4|", "2 ** 3 ** 4|"],
  ])("%j shows as %j", (message, view) => expect(screen(draft(message))).toBe(view));

  test("a caret at the edge of hidden asterisks is outside of the bold text", () => {
    const at = (text: string, place: number) => picture(select(draftOf(text), [place, place], false));
    expect([1, 2, 3, 6, 7].map((place) => at("a **word** b", place))).toEqual(
      ["a| **word** b", "a |**word** b", "a **w|ord** b", "a **word**| b", "a **word** |b"],
    );
    expect(at("**a****b**", 1)).toBe("**a**|**b**");
  });

  test("each place of the view is the same place again on the way back", () => {
    const text = "**a** b\n> **cd****ef** `g`";
    const one = draftOf(text);
    const { length } = viewText(one);
    for (let start = 0; start <= length; start++)
      for (let end = start; end <= length; end++) expect(viewRange(select(one, [start, end], false))).toEqual([start, end]);
  });
});

describe("a selection with hidden asterisks", () => {
  const seen = () => draft("a **word** b|"); // "a word b"
  test.each<[string, Range, string, string, string]>([
    ["all the letters", [2, 6], "a |word| b", "**word**", "a x b"],
    ["more than the letters", [0, 6], "|a word| b", "a **word**", "x b"],
    ["everything", [0, 8], "|a word b|", "a **word** b", "x"],
    ["up to the edge", [0, 2], "|a |word b", "a ", "x**word** b"],
    ["from the edge", [6, 8], "a word| b|", " b", "a **word**x"],
    ["the first letters", [2, 4], "a **|wo|rd** b", "wo", "a **xrd** b"],
    ["the last letters", [3, 6], "a **w|ord|** b", "ord", "a **wx** b"],
    ["over one edge", [0, 4], "|a **wo|rd** b", "a **wo", "xrd** b"],
  ])("%s", (_, range, view, copied, typed) => {
    const one = mark(seen(), range);
    expect(screen(one)).toBe(view);
    expect(selectedText(one)).toBe(copied);
    expect(type(one, "x").text).toBe(typed);
  });

  test("asterisks that are still hidden at one end stay, whatever is done to the selection", () => {
    const one = select(seen(), [0, 4], false); // the button of the mouse is still down
    expect(selectedText(one)).toBe("a wo");
    expect(picture(replace(one, one.start, one.end, "x"))).toBe("x|**rd** b");
    const two = select(draft("**ab** **cd**|"), [1, 4], false);
    expect(selectedText(two)).toBe("b c");
    const next = replace(two, two.start, two.end, "");
    expect(picture(next)).toBe("**a|****d**");
    expect(screen(next)).toBe("a|d");
  });

  test("the first letter of the selection typed over it replaces all of it", () => {
    expect(type(mark(seen(), [2, 6]), "w").text).toBe("a w b");
  });
});

describe("an edit of the view", () => {
  test("the closing asterisks take all four out of the view, and the next letters are not bold", () => {
    let one = draft("a |");
    for (const letter of "**word*") one = type(one, letter);
    expect(screen(one)).toBe("a **word*|");
    one = type(one, "*");
    expect(screen(one)).toBe("a word|");
    expect(type(one, "s").text).toBe("a **word**s");
  });

  test("typing at the edges and inside", () => {
    expect(picture(type(draft("a |**word** b"), "x"))).toBe("a x|**word** b");
    expect(picture(type(draft("a **word**| b"), "d"))).toBe("a **word**d| b");
    expect(picture(type(draft("a **wo|rd** b"), "x"))).toBe("a **wox|rd** b");
  });

  test("Backspace and Delete at an edge take the letter, and the caret is inside", () => {
    expect(screen(erase(draft("a **word**| b"), 1))).toBe("a **wor|** b");
    expect(screen(erase(draft("a |**word** b"), 0, 1))).toBe("a **|ord** b");
    expect(screen(erase(draft("a |**word** b"), 1))).toBe("a|word b");
  });

  test("among equal letters the caret tells which one it was", () => {
    expect(picture(erase(draft("a|**aa**"), 1))).toBe("|**aa**");
    expect(picture(erase(draft("a|**aa**"), 0, 1))).toBe("a**|a**");
    expect(picture(type(draft("a|**aa**"), "a"))).toBe("aa|**aa**");
  });

  test("a word deleted over an edge leaves the asterisks of the rest", () => {
    expect(picture(erase(draft("|x**ab cd**"), 0, 4))).toBe("|**cd**");
  });

  test("the last letter takes the asterisks with it, but typed ones stay", () => {
    expect(picture(erase(draft("a **b**| c"), 1))).toBe("a | c");
    expect(picture(erase(draft("a **b|** c"), 1))).toBe("a | c");
    expect(picture(erase(draft("a **|word|** c"), 0))).toBe("a | c");
    expect(picture(type(draft("***|"), "*"))).toBe("****|");
    expect(picture(erase(draft("****x|"), 1))).toBe("****|");
  });

  test("text that stops being bold has its asterisks as plain characters", () => {
    expect(screen(erase(draft("**a b**|"), 1))).toBe("**a |**");
  });

  test("without a caret that fits, the two texts tell the edit", () => {
    expect(edit(draft("a **b** c|"), "a xb c", 6, false).text).toBe("a x**b** c");
  });

  test("a view that is held stays, whatever the edit makes of the message", () => {
    let one = draft("a **b**| c");
    for (const [view, caret] of [["a bx c", 4], ["a b c", 3], ["a  c", 2], ["a y c", 3]] as const) {
      one = edit(one, view, caret, true);
      expect(viewText(one)).toBe(view);
    }
    expect(settled(one, true).text).toBe("a y c");
    const last = edit(draft("a **b|** c"), "a **** c", 4, true);
    expect(viewText(last)).toBe("a **** c");
    expect(picture(settled(last, true))).toBe("a | c");
  });

  test.each([
    ["after it", "a **** cword", 12, "a  cword|"],
    ["right after it", "a ****x c", 7, "a x| c"],
    ["before it", "wordsa **** c", 5, "words|a  c"],
    ["in it", "a **x** c", 5, "a **x|** c"],
  ])("the asterisks of emptied bold text go after one more edit of a held view: %s", (_, view, caret, message) => {
    const emptied = edit(draft("a **|word|** c"), "a **** c", 4, true);
    expect(picture(settled(edit(emptied, view, caret, false), true))).toBe(message);
  });
});

describe("undo", () => {
  /** Types the letters one by one, `gap` ms after each other. */
  function run(history: EditHistory, from: Draft, words: string, at: number, gap = 100): Draft {
    for (const [i, letter] of [...words].entries()) {
      const next = type(from, letter);
      history.add(from, next, "typing", at + i * gap);
      from = next;
    }
    return from;
  }

  test("letters in a row are one step, also when the asterisks leave the view between them", () => {
    const history = new EditHistory();
    run(history, draft("|"), "a **b** c", 0);
    expect(history.undo()!.text).toBe("");
    expect(history.undo()).toBeUndefined();
    expect(picture(history.redo()!)).toBe("a **b** c|");
    expect(history.redo()).toBeUndefined();
  });

  test("a pause, a caret move, deleting and a paste start a new step", () => {
    const history = new EditHistory();
    let one = run(history, draft("|"), "ab", 0);
    one = run(history, one, "cd", 5000);
    history.close();
    one = run(history, one, "ef", 5200);
    for (const at of [5400, 5500]) {
      const next = erase(one, 1);
      history.add(one, next, "deleting", at);
      one = next;
    }
    for (const at of [5600, 5700]) {
      const next = type(one, "PASTE");
      history.add(one, next, "other", at);
      one = next;
    }
    expect(Array.from({ length: 6 }, () => history.undo()?.text)).toEqual(["abcdPASTE", "abcd", "abcdef", "abcd", "ab", ""]);
  });

  test("a new edit after undo ends the redo", () => {
    const history = new EditHistory();
    run(history, draft("|"), "ab", 0);
    run(history, history.undo()!, "c", 100);
    expect(history.redo()).toBeUndefined();
    expect(history.undo()!.text).toBe("");
  });

  test("a part of the last edit joins its step", () => {
    const history = new EditHistory();
    history.add(draft("ab|"), draft("a|"), "other", 0);
    history.add(draft("a|"), draft("b|a"), "other", 9000, true);
    expect(history.undo()!.text).toBe("ab");
  });
});
