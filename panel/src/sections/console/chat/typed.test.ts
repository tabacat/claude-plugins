import { describe, expect, test } from "vitest";
import { typedBlocks } from "./typed.ts";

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
      { kind: "text", parts: [{ code: false, text: "run " }, { code: true, text: "`npm test`" }, { code: false, text: " or `" }] },
    ]);
    expect(typedBlocks("> see `a`")[0]!.parts[1]).toEqual({ code: true, text: "`a`" });
  });

  test("no character is lost", () => {
    const source = "\n a `b` \n>c\n```\n\n d\n```\n\n";
    expect(kinds(source).map(([, text]) => text).join("\n")).toBe(source);
  });
});
