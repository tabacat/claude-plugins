import { describe, expect, test } from "vitest";
import { isInside, typedBlocks } from "./typed.ts";

const kinds = (source: string) => typedBlocks(source).map(({ kind, parts }) => [kind, parts.map(({ text }) => text).join("")]);

describe("the text of the user", () => {
  test("quotes, fenced code and other lines are blocks of their own", () => {
    expect(kinds("Look:\n> one\n> two\n\n```ts\n> not a quote\n\nlet a;\n```\nend")).toEqual([
      ["text", "Look:"], ["quote", "> one\n> two"], ["text", ""], ["code", "```ts\n> not a quote\n\nlet a;\n```"], ["text", "end"],
    ]);
  });

  test("code that is not closed yet goes to the end", () => {
    expect(kinds("```\nlet a;\n")).toEqual([["code", "```\nlet a;\n"]]);
  });

  test("a fence that closes in its own line leaves the next lines as text", () => {
    expect(kinds("```x```\nend")).toEqual([["code", "```x```"], ["text", "end"]]);
  });

  test("code inside a line keeps its backticks; one backtick is a character", () => {
    expect(typedBlocks("run `npm test` or `")).toEqual([
      { kind: "text", parts: [{ kind: "text", text: "run " }, { kind: "code", text: "`npm test`" }, { kind: "text", text: " or `" }] },
    ]);
  });

  test("only the first > of a line is the mark of its quote", () => {
    expect(typedBlocks("> a > `b`\n  >> c")).toEqual([
      { kind: "quote", parts: [
        { kind: "mark", text: "> " }, { kind: "text", text: "a > " }, { kind: "code", text: "`b`" },
        { kind: "text", text: "\n  " }, { kind: "mark", text: ">" }, { kind: "text", text: "> c" },
      ] },
    ]);
  });

  test("bold text knows its place in the whole text, with its asterisks", () => {
    const source = "one\n> two\n> **b `c`** d";
    const bold = [12, 21] as const;
    expect(source.slice(...bold)).toBe("**b `c`**");
    expect(typedBlocks(source)[1]!.parts.slice(4)).toEqual([
      { kind: "mark", text: "**", bold }, { kind: "text", text: "b ", bold }, { kind: "code", text: "`c`", bold }, { kind: "mark", text: "**", bold },
      { kind: "text", text: " d" },
    ]);
  });

  test.each(["****", "**a", "2 ** 3 ** 4", "**a\nb**", "`**a**`", "```\n**a**\n```"])("no bold text in %j", (source) => {
    expect(typedBlocks(source).flatMap(({ parts }) => parts).filter(({ bold }) => bold)).toEqual([]);
  });

  test("the asterisks show while the caret or a part of the selection is between them", () => {
    const at = (start: number, end = start) => isInside([4, 9], [start, end]);
    expect([4, 5, 8, 9].map((caret) => at(caret))).toEqual([false, true, true, false]);
    expect([at(0, 4), at(0, 5), at(8, 12), at(9, 12), at(0, 12)]).toEqual([false, true, true, false, true]);
    expect(isInside([4, 9], null)).toBe(false);
  });

  test("no character is lost", () => {
    const source = "\n a `b` **c** \n>c\n  > **d** \n>\n```\n\n d\n```\n\n";
    expect(kinds(source).map(([, text]) => text).join("\n")).toBe(source);
  });
});
