import { expect, test } from "vitest";
import { parseMarkdown } from "./markdown.ts";

const text = (value: string) => ({ kind: "text", text: value });

test("the parts of a text", () => {
  expect(parseMarkdown("# Title\n\nOne `a*b` and **bold `x`**\nnext line\n\n- first\n- second\n\n1. one\n2) two")).toEqual([
    { kind: "heading", line: [text("Title")] },
    { kind: "paragraph", lines: [
      [text("One "), { kind: "code", text: "a*b" }, text(" and "), { kind: "bold", parts: [text("bold "), { kind: "code", text: "x" }] }],
      [text("next line")],
    ] },
    { kind: "list", ordered: false, items: [[text("first")], [text("second")]] },
    { kind: "list", ordered: true, start: 1, items: [[text("one")], [text("two")]] },
  ]);
});

test("a table: the sides of its columns, marks inside of cells, short and long rows", () => {
  const table = "| Name | Size | |\n|:--|--:|:-:|\n| `a\\|b` | **1** |\n| x | 2 | y | z |";
  expect(parseMarkdown(`Before:\n${table}\nafter`)).toEqual([
    { kind: "paragraph", lines: [[text("Before:")]] },
    {
      kind: "table", aligns: ["left", "right", "center"], head: [[text("Name")], [text("Size")], []],
      rows: [
        [[{ kind: "code", text: "a|b" }], [{ kind: "bold", parts: [text("1")] }], []],
        [[text("x")], [text("2")], [text("y")]],
      ],
    },
    { kind: "paragraph", lines: [[text("after")]] },
  ]);
  expect(parseMarkdown("a | b\r\n--- | ---\r\n1 | 2")).toMatchObject([{ kind: "table", rows: [[[text("1")], [text("2")]]] }]);
});

test("a pipe alone does not make a table", () => {
  for (const source of ["a | b\nc | d", "a | b\n---", "| a | b |\n|---|"]) expect(parseMarkdown(source)).toMatchObject([{ kind: "paragraph" }]);
});

test("blocks stand under each other without an empty line, and a list keeps its numbers", () => {
  expect(parseMarkdown("## Do\nRun:\n```\na\nb\n```\n2. two\n   more\n- x\n\n3. three")).toEqual([
    { kind: "heading", line: [text("Do")] },
    { kind: "paragraph", lines: [[text("Run:")]] },
    { kind: "code", text: "a\nb" },
    { kind: "list", ordered: true, start: 2, items: [[text("two"), text(" "), text("more")]] },
    { kind: "list", ordered: false, items: [[text("x")]] },
    { kind: "list", ordered: true, start: 3, items: [[text("three")]] },
  ]);
});

test("nothing inside of a code block is Markdown, also when the block is not closed yet", () => {
  expect(parseMarkdown("```js\n# no\n\n- **no**\n```")).toEqual([{ kind: "code", text: "# no\n\n- **no**" }]);
  expect(parseMarkdown("text\n\n```\nhalf")).toEqual([{ kind: "paragraph", lines: [[text("text")]] }, { kind: "code", text: "half" }]);
});

const link = (href: string, ...parts: object[]) => ({ kind: "link", href, parts });
const line = (source: string) => {
  const [block] = parseMarkdown(source);
  return block?.kind === "paragraph" ? block.lines[0] : block;
};

test("links: with a label, inside of bold, and bare addresses without the punctuation after them", () => {
  const open = "http://127.0.0.1:8765/#open=csv-export&project=ab12";
  expect(line(`see [csv-export](${open}).`)).toEqual([text("see "), link(open, text("csv-export")), text(".")]);
  expect(line("**[PR #7](https://example.com/pull/7)**")).toEqual([{ kind: "bold", parts: [link("https://example.com/pull/7", text("PR #7"))] }]);
  expect(line("[`a` [b]](https://example.com/x_(y))")).toEqual([link("https://example.com/x_(y)", { kind: "code", text: "a" }, text(" [b]"))]);
  expect(line("(https://example.com/a), then")).toEqual([text("("), link("https://example.com/a", text("https://example.com/a")), text("), then")]);
  expect(line("[https://example.com](https://example.com)")).toEqual([link("https://example.com", text("https://example.com"))]);
  expect(line("`https://example.com`")).toEqual([{ kind: "code", text: "https://example.com" }]);
});

test("a target that is not a web address shows only its label, and markup stays text", () => {
  expect(line("[run](javascript:alert) and [a file](src/app.ts)")).toEqual([text("run"), text(" and "), text("a file")]);
  expect(parseMarkdown("<img src=x onerror=alert(1)>")).toEqual([{ kind: "paragraph", lines: [[text("<img src=x onerror=alert(1)>")]] }]);
});
