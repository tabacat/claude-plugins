// The message in the text field. The field holds a view of it: the message without the asterisks that do not show. Here are the places of one in
// the other, and what an edit of the view does to the message. "Places" without a word about the view are places in the message.
import { boldRanges, hiddenBold, marksOf, withoutMarks, type Range } from "./typed.ts";

export interface Draft {
  text: string;
  /** The selection; at a caret both are the same. */
  start: number;
  end: number;
  /** The caret is at the start of the selection. */
  back: boolean;
  /** The bold texts whose asterisks are not in the view. */
  hidden: readonly Range[];
  /** The place of `****` that is left of bold text after the last letter was deleted. `settled` takes it out. */
  empty?: number;
}

/** A text that the user has not touched yet: the caret is at its end. */
export const draftOf = (text: string): Draft => ({ text, start: text.length, end: text.length, back: false, hidden: hiddenBold(text, null) });

export const viewText = ({ text, hidden }: Draft): string => withoutMarks(text, marksOf(hidden));

/** The selection in the view. */
export function viewRange({ start, end, hidden }: Draft): Range {
  const inView = (place: number) => place - marksOf(hidden).reduce((sum, mark) => sum + Math.min(Math.max(place - mark, 0), 2), 0);
  return [inView(start), inView(end)];
}

/**
 * A range of the view in the message. At the edge of a hidden pair of asterisks a place is outside of the bold text. But a range of only some of its
 * letters is inside with both ends, and a range of all its letters has both pairs in it.
 */
export function sourceRange(hidden: readonly Range[], [start, end]: Range): Range {
  let [from, to] = [start, end];
  let before = 0;
  for (const bold of hidden) {
    const left = bold[0] - before;
    const right = bold[1] - before - 4;
    before += 4;
    const caret = start === end;
    const all = start <= left && end >= right;
    if (start > left || (start === left && !caret && !all)) from += 2;
    if (start >= right) from += 2;
    if (end > left) to += 2;
    if (end > right || (end === right && (caret || all))) to += 2;
  }
  return [from, to];
}

/** The draft with another selection, given by its range in the view. */
export function select(draft: Draft, view: Range, back: boolean): Draft {
  const [start, end] = sourceRange(draft.hidden, view);
  return { ...draft, start, end, back };
}

/** Hidden asterisks in the range whose other pair is not in it: the range leaves them alone. */
const single = (hidden: readonly Range[], start: number, end: number): number[] =>
  hidden.flatMap((bold) => {
    const marks = marksOf([bold]).filter((mark) => mark >= start && mark + 2 <= end);
    return marks.length === 1 ? marks : [];
  });

/** The selected text for the clipboard. */
export const selectedText = ({ text, start, end, hidden }: Draft): string => withoutMarks(text.slice(start, end), single(hidden, start, end), start);

/** Puts `words` in the place of the range. The caret stands after them. What is hidden stays hidden until `settled`. */
export function replace({ text, hidden, empty }: Draft, start: number, end: number, words: string): Draft {
  const kept = single(hidden, start, end);
  const caret = start + words.length;
  const after = caret + 2 * kept.length;
  const moved = (mark: number) => (mark < start ? mark : mark < end ? caret + 2 * kept.indexOf(mark) : mark - end + after);
  const emptied = !words && start < end && boldRanges(text).some((bold) => bold[0] + 2 === start && bold[1] - 2 === end);
  // an edit beside an earlier `****` leaves it to be taken out, one in it makes it a text of its own
  if (emptied) empty = start - 2;
  else if (empty !== undefined && end <= empty) empty += after - end;
  else if (empty !== undefined && start < empty + 4) empty = undefined;
  return {
    text: text.slice(0, start) + words + "**".repeat(kept.length) + text.slice(end),
    start: caret, end: caret, back: false,
    hidden: hidden.filter((bold) => bold[0] < start || bold[1] > end).map((bold): Range => [moved(bold[0]), moved(bold[1] - 2) + 2]),
    empty,
  };
}

/**
 * The view has become `view`, with the caret at `caret`. `overSelection`: the edit can have replaced the selection. That says more than the
 * two texts: "w" typed over "word" looks like "ord" deleted.
 */
export function edit(draft: Draft, view: string, caret: number, overSelection: boolean): Draft {
  const old = viewText(draft);
  const selected = viewRange(draft);
  const [start, end] = selected;
  const over = overSelection && start < end && view.length >= start + old.length - end && view.startsWith(old.slice(0, start)) && view.endsWith(old.slice(end));
  const range = over ? selected : changed(old, view, caret);
  const words = view.slice(range[0], view.length - (old.length - range[1]));
  // the draft knows on which side of hidden asterisks its caret is, the view does not
  const [from, to] = range[0] === start && range[1] === end ? [draft.start, draft.end] : sourceRange(draft.hidden, range);
  return replace(draft, from, to, words);
}

/** The range of `old` that is not in `view`. The caret after the edit tells which of several equal letters it was. */
function changed(old: string, view: string, caret: number): Range {
  if (!old.endsWith(view.slice(caret))) caret = view.length;
  let start = 0;
  let end = old.length - (view.length - caret);
  while (start < end && start < caret && old[start] === view[start]) start++;
  while (start < end && start < caret && old[end - 1] === view[caret - 1]) {
    end--;
    caret--;
  }
  return [start, end];
}

/** Decides again which asterisks the view has. Without the focus the caret shows none. */
export function settled(draft: Draft, focused: boolean): Draft {
  let { text, start, end } = draft;
  const { empty, back } = draft;
  if (empty !== undefined) {
    text = text.slice(0, empty) + text.slice(empty + 4);
    [start, end] = [start, end].map((place) => place - Math.min(Math.max(place - empty, 0), 4)) as [number, number];
  }
  const next = { text, start, end, back, hidden: hiddenBold(text, focused ? [start, end] : null) };
  // the caret can have been inside of what is hidden now
  return focused ? next : select(next, viewRange(next), back);
}

export type EditKind = "typing" | "deleting" | "other";
const PAUSE_MS = 1000;

/** Undo and redo. The history of the browser does not outlive a change of the field from code. */
export class EditHistory {
  #done: { before: Draft; after: Draft }[] = [];
  #undone: { before: Draft; after: Draft }[] = [];
  /** The last step while it can still grow. */
  #open: { kind: EditKind; at: number } | null = null;

  /** `joins`: a part of the last edit, whatever its kind and time. */
  add(before: Draft, after: Draft, kind: EditKind, at: number, joins = false): void {
    if (before.text === after.text) return;
    const open = this.#open;
    const grows = open && (joins || (kind !== "other" && kind === open.kind && at - open.at < PAUSE_MS));
    if (grows) this.#done.at(-1)!.after = after;
    else this.#done.push({ before, after });
    this.#undone = [];
    this.#open = { kind: grows ? open.kind : kind, at };
  }

  /** The next edit starts a new step. */
  close(): void {
    this.#open = null;
  }

  undo(): Draft | undefined {
    const step = this.#done.pop();
    if (step) this.#undone.push(step);
    this.close();
    return step?.before;
  }

  redo(): Draft | undefined {
    const step = this.#undone.pop();
    if (step) this.#done.push(step);
    this.close();
    return step?.after;
  }
}
