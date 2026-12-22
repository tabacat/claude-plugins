// @vitest-environment node
import { expect, test } from "vitest";
import { PLACEHOLDERS } from "../dev/page.ts";
import { pageProblems, usesEval } from "./check-page.ts";

const page = (body: string) => `<html data-all="${PLACEHOLDERS.join(" ")}">${body}</html>`;
const SCRIPT = '<script type="module" nonce="__AIFLOW_NONCE__" src="/assets/a.js"></script>';

test("a page that keeps the contract has no problems", () => {
  expect(pageProblems(page(SCRIPT))).toEqual([]);
});

test.each([
  ["a lost placeholder", page(SCRIPT).replace("__AIFLOW_MODE__", "local"), "__AIFLOW_MODE__"],
  ["a script without the nonce", page(`${SCRIPT}<script src="/b.js"></script>`), "without the nonce"],
  ["an inline script", page(`${SCRIPT}<script nonce="__AIFLOW_NONCE__">run()</script>`), "inline script"],
  ["an inline handler", page(`${SCRIPT}<img onload="run()">`), "inline handler"],
  ["no script at all", page(""), "no script"],
])("%s is found", (_, html, problem) => {
  expect(pageProblems(html).join("\n")).toContain(problem);
});

test("eval and new Function are found, a method called eval is not", () => {
  expect(usesEval('a=eval("1")')).toBe(true);
  expect(usesEval("new Function('return 1')")).toBe(true);
  expect(usesEval("page.eval(1); retrieval(2)")).toBe(false);
});
