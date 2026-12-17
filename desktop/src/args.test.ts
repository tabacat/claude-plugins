import { test } from "node:test";
import assert from "node:assert/strict";
import { parseArgs } from "./args";

test("reads the flags wherever they are on the command line", () => {
  const args = parseArgs([
    "C:\\aiflow\\current\\desktop\\aiflow-desktop.exe",
    "--allow-file-access-from-files",
    "--home=C:\\Users\\u\\.aiflow",
    "--url=http://127.0.0.1:8765/#open=p/t",
    "--aiflow-exe=C:\\aiflow\\current\\aiflow.exe",
  ]);
  assert.deepEqual(args, {
    url: "http://127.0.0.1:8765/#open=p/t",
    aiflowExe: "C:\\aiflow\\current\\aiflow.exe",
    home: "C:\\Users\\u\\.aiflow",
  });
});

test("a missing url is undefined", () => {
  const args = parseArgs(["aiflow-desktop.exe", "--aiflow-exe=C:\\a\\aiflow.exe"]);
  assert.equal(args.url, undefined);
  assert.equal(args.home, undefined);
  assert.equal(args.aiflowExe, "C:\\a\\aiflow.exe");
});

test("an empty value is missing", () => {
  assert.equal(parseArgs(["--url=", "--home="]).url, undefined);
  assert.equal(parseArgs(["--url=", "--home="]).home, undefined);
});

test("only a local http address is a panel address", () => {
  assert.equal(parseArgs(["--url=https://example.com/"]).url, undefined);
  assert.equal(parseArgs(["--url=http://example.com:8765/"]).url, undefined);
  assert.equal(parseArgs(["--url=file:///C:/x.html"]).url, undefined);
  assert.equal(parseArgs(["--url=not an address"]).url, undefined);
  assert.equal(parseArgs(["--url=http://localhost:9000"]).url, "http://localhost:9000/");
});
