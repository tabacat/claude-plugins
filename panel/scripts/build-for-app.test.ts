// @vitest-environment node
import { existsSync, mkdirSync, mkdtempSync, rmSync, utimesSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { isInstalled, locked, sameInputs } from "./build-for-app.ts";
import { packageOf } from "./licenses.ts";

describe("the packages are installed again only when they are other ones", () => {
  const vite = { version: "8.0.0", integrity: "a" };
  const lock = { "": { version: "1.0.0" }, "node_modules/vite": vite, "node_modules/for-macos": { version: "1.0.0", optional: true } };

  test.each([
    ["the same, without the optional one of another platform", { "node_modules/vite": vite }, true],
    ["another version", { "node_modules/vite": { ...vite, version: "7.0.0" } }, false],
    ["the same version with other content", { "node_modules/vite": { ...vite, integrity: "b" } }, false],
    ["one that the lock file does not have", { "node_modules/vite": vite, "node_modules/old": vite }, false],
    ["a package is missing", {}, false],
  ])("%s", (_, installed, same) => expect(isInstalled(lock, installed)).toBe(same));
});

test("the inputs are compared as a set", () => {
  expect(sameInputs("1 a\r\n2 b\r\n", "2 b\n1 a\n")).toBe(true);
  expect(sameInputs("1 a\n2 b", "1 a")).toBe(false);
});

describe("the lock of a build", () => {
  let folder: string;
  let lock: string;
  beforeEach(() => {
    folder = mkdtempSync(path.join(os.tmpdir(), "panel-lock-"));
    lock = path.join(folder, "lock");
  });
  afterEach(() => rmSync(folder, { recursive: true, force: true }));

  test("a second build waits for the first one", async () => {
    mkdirSync(lock);
    writeFileSync(path.join(lock, "pid"), String(process.pid));
    let ran = false;
    const second = locked(lock, () => (ran = true));
    await new Promise((resolve) => setTimeout(resolve, 500));
    expect(ran).toBe(false);
    rmSync(lock, { recursive: true });
    await second;
    expect(ran).toBe(true);
    expect(existsSync(lock)).toBe(false);
  });

  test("a build that was killed does not hold it", async () => {
    mkdirSync(lock);
    writeFileSync(path.join(lock, "pid"), "2147483646");
    expect(await locked(lock, () => "built")).toBe("built");
    mkdirSync(lock); // killed before it wrote its number
    utimesSync(lock, new Date(0), new Date(0));
    expect(await locked(lock, () => "built")).toBe("built");
  });

  test("a failed build gives it back", async () => {
    await expect(locked(lock, () => { throw new Error("npm"); })).rejects.toThrow("npm");
    expect(existsSync(lock)).toBe(false);
  });
});

test("the package of a module", () => {
  expect(packageOf("C:\\repo\\panel\\node_modules\\@xterm\\xterm\\lib\\xterm.mjs")).toBe("C:/repo/panel/node_modules/@xterm/xterm");
  expect(packageOf("/repo/node_modules/svelte/node_modules/esm-env/index.js")).toBe("/repo/node_modules/svelte/node_modules/esm-env");
  expect(packageOf("/repo/panel/src/main.ts")).toBeNull();
});
