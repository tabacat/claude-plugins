import { test } from "node:test";
import assert from "node:assert/strict";
import { placement } from "./bounds";

const PRIMARY = { x: 0, y: 0, width: 1920, height: 1040 };
const RIGHT = { x: 1920, y: 0, width: 2560, height: 1400 };

test("nothing saved: the default size on the primary display", () => {
  assert.deepEqual(placement(undefined, [PRIMARY]), { bounds: { width: 1320, height: 900 }, maximized: false });
  assert.deepEqual(placement("garbage", [PRIMARY]), { bounds: { width: 1320, height: 900 }, maximized: false });
  assert.deepEqual(placement({ x: 1, y: 2 }, [PRIMARY]), { bounds: { width: 1320, height: 900 }, maximized: false });
});

test("the default size is clamped to a small primary display", () => {
  assert.deepEqual(placement(null, [{ x: 0, y: 0, width: 1280, height: 680 }]).bounds, { width: 1280, height: 680 });
});

test("saved bounds on a display are restored with the maximized state", () => {
  const saved = { x: 2000, y: 100, width: 1500, height: 1000, maximized: true };
  assert.deepEqual(placement(saved, [PRIMARY, RIGHT]), {
    bounds: { x: 2000, y: 100, width: 1500, height: 1000 },
    maximized: true,
  });
});

test("saved bounds on a display that is gone fall back to the default", () => {
  const saved = { x: 2000, y: 100, width: 1500, height: 1000, maximized: true };
  assert.deepEqual(placement(saved, [PRIMARY]), { bounds: { width: 1320, height: 900 }, maximized: false });
});

test("bounds larger than the display are clamped to it, the title bar stays on it", () => {
  const saved = { x: -50, y: -30, width: 2500, height: 1300 };
  assert.deepEqual(placement(saved, [PRIMARY]).bounds, { x: -50, y: 0, width: 1920, height: 1040 });
});
