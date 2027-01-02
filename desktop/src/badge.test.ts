import { test } from "node:test";
import assert from "node:assert/strict";
import { parseBadge } from "./badge";

const PNG = "data:image/png;base64,iVBORw0KGgo=";

test("zero clears the badge and needs no image", () => {
  assert.deepEqual(parseBadge(0, undefined, undefined), { count: 0 });
});

test("a count with a PNG data URL is accepted, with a default description", () => {
  assert.deepEqual(parseBadge(3, PNG, "3 waiting"), { count: 3, dataUrl: PNG, description: "3 waiting" });
  assert.equal((parseBadge(3, PNG, 5) as { description: string }).description, "Takt: 3");
});

test("a bad count is refused", () => {
  for (const bad of [-1, 1.5, 1000, NaN, "3", null, undefined]) assert.equal(parseBadge(bad, PNG, ""), null);
});

test("only a bounded PNG data URL is an image", () => {
  assert.equal(parseBadge(1, undefined, ""), null);
  assert.equal(parseBadge(1, "data:image/svg+xml;base64,AAAA", ""), null);
  assert.equal(parseBadge(1, "data:image/png;base64,AA AA", ""), null);
  assert.equal(parseBadge(1, "https://example.com/a.png", ""), null);
  assert.notEqual(parseBadge(1, "data:image/png;base64," + "A".repeat(30000), ""), null);
  assert.equal(parseBadge(1, "data:image/png;base64," + "A".repeat(70000), ""), null);
});

test("optional frames array is validated for count, format, and total size", () => {
  assert.deepEqual(parseBadge(2, PNG, "2 waiting", [PNG, PNG]), {
    count: 2,
    dataUrl: PNG,
    description: "2 waiting",
    frames: [PNG, PNG],
  });
  // empty, non-array, too many entries, bad entry, or oversized total are rejected
  assert.equal(parseBadge(2, PNG, "", []), null);
  assert.equal(parseBadge(2, PNG, "", PNG), null);
  assert.equal(parseBadge(2, PNG, "", Array(13).fill(PNG)), null);
  assert.equal(parseBadge(2, PNG, "", [PNG, "data:image/jpeg;base64,AAAA"]), null);
  assert.equal(parseBadge(2, PNG, "", [PNG, 123]), null);
  const bigFrame = "data:image/png;base64," + "A".repeat(60000);
  assert.notEqual(parseBadge(2, PNG, "", [bigFrame, bigFrame, bigFrame, bigFrame]), null);
  assert.equal(parseBadge(2, PNG, "", [bigFrame, bigFrame, bigFrame, bigFrame, bigFrame]), null);
});
