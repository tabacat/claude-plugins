import { test } from "node:test";
import assert from "node:assert/strict";
import { winVersion } from "./winversion";

test("a stable or numeric version is the exe version as it is", () => {
  assert.equal(winVersion("2.3.0"), "2.3.0");
  assert.equal(winVersion("0.0.0"), "0.0.0");
  assert.equal(winVersion("2.3.0.4"), "2.3.0.4");
});

test("a pre-release puts its commit count in the fourth component", () => {
  assert.equal(winVersion("2.3.0-0.g7ed65f1"), "2.3.0.0");
  assert.equal(winVersion("2.3.0-12.gabc1234"), "2.3.0.12");
});

test("a version without a numeric form is refused", () => {
  assert.throws(() => winVersion("0.0.0-dev"));
  assert.throws(() => winVersion("2.3.0-12"));
  assert.throws(() => winVersion("1.2.3.4.5"));
});
