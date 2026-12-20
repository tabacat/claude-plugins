import { test } from "node:test";
import assert from "node:assert/strict";
import { parseBadge } from "./badge";

const PNG = "data:image/png;base64,iVBORw0KGgo=";

test("zero clears the badge and needs no image", () => {
  assert.deepEqual(parseBadge(0, undefined, undefined), { count: 0 });
});

test("a count with a PNG data URL is accepted, with a default description", () => {
  assert.deepEqual(parseBadge(3, PNG, "3 waiting"), { count: 3, dataUrl: PNG, description: "3 waiting" });
  assert.equal((parseBadge(3, PNG, 5) as { description: string }).description, "aiflow: 3");
});

test("a bad count is refused", () => {
  for (const bad of [-1, 1.5, 1000, NaN, "3", null, undefined]) assert.equal(parseBadge(bad, PNG, ""), null);
});

test("only a small PNG data URL is an image", () => {
  assert.equal(parseBadge(1, undefined, ""), null);
  assert.equal(parseBadge(1, "data:image/svg+xml;base64,AAAA", ""), null);
  assert.equal(parseBadge(1, "data:image/png;base64,AA AA", ""), null);
  assert.equal(parseBadge(1, "https://example.com/a.png", ""), null);
  assert.equal(parseBadge(1, "data:image/png;base64," + "A".repeat(30000), ""), null);
});
