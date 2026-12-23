import { test } from "node:test";
import assert from "node:assert/strict";
import { isHexColor, isPanel, isPreviewWindow, isTerminalWindow, outside } from "./nav";

const ORIGIN = "http://127.0.0.1:8765";

test("the same origin is the panel", () => {
  assert.equal(isPanel("http://127.0.0.1:8765/", ORIGIN), true);
  assert.equal(isPanel("http://127.0.0.1:8765/api/state?x=1#open=a", ORIGIN), true);
});

test("another port, another host and file: are not the panel", () => {
  assert.equal(isPanel("http://127.0.0.1:8766/", ORIGIN), false);
  assert.equal(isPanel("http://localhost:8765/", ORIGIN), false);
  assert.equal(isPanel("https://github.com/", ORIGIN), false);
  assert.equal(isPanel("file:///C:/Windows/win.ini", ORIGIN), false);
  assert.equal(isPanel("javascript:alert(1)", ORIGIN), false);
  assert.equal(isPanel("garbage", ORIGIN), false);
});

test("only /terminal/<id> of the panel opens a console window", () => {
  assert.equal(isTerminalWindow("http://127.0.0.1:8765/terminal/x", ORIGIN), true);
  assert.equal(isTerminalWindow("http://127.0.0.1:8765/terminal/a1b2-c3?x=1#y", ORIGIN), true);
  assert.equal(isTerminalWindow("http://127.0.0.1:8766/terminal/x", ORIGIN), false);
  assert.equal(isTerminalWindow("http://localhost:8765/terminal/x", ORIGIN), false);
  assert.equal(isTerminalWindow("https://github.com/terminal/x", ORIGIN), false);
  assert.equal(isTerminalWindow("http://127.0.0.1:8765/terminal", ORIGIN), false);
  assert.equal(isTerminalWindow("http://127.0.0.1:8765/terminal/", ORIGIN), false);
  assert.equal(isTerminalWindow("http://127.0.0.1:8765/terminal/x/y", ORIGIN), false);
  assert.equal(isTerminalWindow("http://127.0.0.1:8765/api/terminal/x/ws", ORIGIN), false);
  assert.equal(isTerminalWindow("http://127.0.0.1:8765/", ORIGIN), false);
  assert.equal(isTerminalWindow("file:///terminal/x", ORIGIN), false);
  assert.equal(isTerminalWindow("javascript:alert(1)", ORIGIN), false);
});

test("only /preview of the panel opens a window of the preview", () => {
  assert.equal(isPreviewWindow("http://127.0.0.1:8765/preview?project=p&task=t&path=%2Fcart", ORIGIN), true);
  assert.equal(isPreviewWindow("http://127.0.0.1:8765/preview", ORIGIN), true);
  assert.equal(isPreviewWindow("http://127.0.0.1:8765/preview/", ORIGIN), false);
  assert.equal(isPreviewWindow("http://127.0.0.1:8765/preview/x", ORIGIN), false);
  assert.equal(isPreviewWindow("http://127.0.0.1:8765/?preview", ORIGIN), false);
  // the page in the frame of the preview is on localhost: its own /preview is not the panel
  assert.equal(isPreviewWindow("http://localhost:5173/preview", ORIGIN), false);
  assert.equal(isPreviewWindow("https://github.com/preview", ORIGIN), false);
  assert.equal(isPreviewWindow("garbage", ORIGIN), false);
});

test("http and https go to the browser, the rest is dropped", () => {
  assert.equal(outside("https://github.com/o/r/pull/1"), "browser");
  assert.equal(outside("http://example.com/"), "browser");
  assert.equal(outside("file:///C:/x"), "drop");
  assert.equal(outside("mailto:a@b.c"), "drop");
  assert.equal(outside("garbage"), "drop");
});

test("a title bar colour is #RRGGBB only", () => {
  assert.equal(isHexColor("#1A211C"), true);
  assert.equal(isHexColor("#fff"), false);
  assert.equal(isHexColor("rgb(0,0,0)"), false);
  assert.equal(isHexColor(" #FFFFFF"), false);
  assert.equal(isHexColor(42), false);
});
