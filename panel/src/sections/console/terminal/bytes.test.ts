import { describe, expect, test } from "vitest";
import { completeLength, Output } from "./bytes.ts";

const bytes = (text: string) => new TextEncoder().encode(text);

describe("a message ends inside of something", () => {
  test.each([
    ["a character", "ab\u2500", 1, "ab"],
    ["a colour", "ab\x1b[31m", 1, "ab"],
    ["the start of a sequence", "ab\x1b[31m", 4, "ab"],
    ["a title", "ab\x1b]0;name\x07", 1, "ab"],
    ["the end of a title", "ab\x1b]0;name\x1b\\", 1, "ab"],
    ["a choice of characters", "ab\x1b(B", 1, "ab"],
  ])("%s waits", (_, text, missing, whole) => {
    const all = bytes(text);
    expect(completeLength(all.subarray(0, all.length - missing))).toBe(whole.length);
    expect(completeLength(all)).toBe(all.length);
  });

  test("a cancelled sequence and a wrong character do not hold the rest", () => {
    expect(completeLength(bytes("\x1b[31\x18ok"))).toBe(7);
    expect(completeLength(new Uint8Array([0x80, 0xff, 0x61]))).toBe(3);
  });
});

function output() {
  const written: string[] = [];
  const out = new Output((part) => written.push(new TextDecoder().decode(part)));
  return { out, written };
}

test("cut sequences reach the terminal whole, and nothing of the old output after a reset", () => {
  const { out, written } = output();
  const all = bytes("a\x1b[31mb\u2500c");
  for (const byte of all) out.push(Uint8Array.of(byte), false);
  expect(written.join("")).toBe("a\x1b[31mb\u2500c");
  expect(written).toContain("\x1b[31m");
  out.push(bytes("\x1b[3"), false);
  out.reset();
  out.push(bytes("1m"), false);
  expect(written.at(-1)).toBe("1m");
});

test("the last screen of `attach` stays: the exit from the alternate screen waits", () => {
  const { out, written } = output();
  out.push(bytes("\x1b[?1049hscreen\x1b[?1049lresume with x"), true);
  out.push(bytes("more"), true);
  expect(written.join("")).toBe("\x1b[?1049hscreen");
  out.push(bytes("\x1b[?1049hagain"), true); // the program came back to it
  expect(written.join("")).toBe("\x1b[?1049hscreen\x1b[?1049lresume with xmore\x1b[?1049hagain");
});

test("a program that goes on without the alternate screen is shown", () => {
  const { out, written } = output();
  out.push(bytes("\x1b[?1049l"), true);
  out.push(bytes("x".repeat((1 << 20) + 1)), true);
  expect(written.join("")).toHaveLength((1 << 20) + 9);
});

test("another program leaves the alternate screen as usual", () => {
  const { out, written } = output();
  out.push(bytes("\x1b[?1049lbye"), false);
  expect(written.join("")).toBe("\x1b[?1049lbye");
});
