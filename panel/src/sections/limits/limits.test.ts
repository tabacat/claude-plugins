import { cleanup, fireEvent, render, screen, within } from "@testing-library/svelte";
import { beforeEach, describe, expect, test, vi } from "vitest";
import { button, openSection, settle, testPage } from "../../fixtures/testing.ts";
import { answer, fixture } from "../../fixtures/index.ts";
import type { LimitHold, Limits, LimitProvider, LimitWindow } from "../../lib/types.ts";
import { LimitHolds, LimitsCard, ProviderCards } from "./index.ts";
import { forecast, percent, resetText, resetTime, scale, span, status, tone, verdict, windowTip, worstWindow } from "./limits.ts";

testPage();
const NOW = new Date(2026, 11, 16, 12, 0); // a Wednesday
beforeEach(() => void vi.setSystemTime(NOW));
const later = (hours: number) => new Date(NOW.getTime() + hours * 36e5).toISOString();

const window = (more: Partial<LimitWindow> = {}): LimitWindow => ({
  id: "five_hour", state: "ok", used_percent: 40, target_percent: 60, resets_at: later(2), window_seconds: 5 * 3600, started_at: later(-3), elapsed: 0.6, runs_out_at: null, ...more,
});
const provider = (...windows: LimitWindow[]) => ({ id: "claude", name: "Claude", windows }) as LimitProvider;

test("the state of a window decides which one is the worst, then its distance from the target", () => {
  const near = window({ id: "week", used_percent: 55 });
  expect(worstWindow(provider(window(), near))).toBe(near);
  const over = window({ id: "week", state: "pace", used_percent: 10, target_percent: 9 });
  expect(worstWindow(provider(window({ used_percent: 100 }), over))).toBe(over);
  const out = window({ id: "month", state: "out", used_percent: 100 });
  expect(worstWindow(provider(over, out, window({ state: "high", used_percent: 99, target_percent: 0 })))).toBe(out);
  expect(worstWindow(provider(window({ state: "idle" })))).toBeNull();
});

test("a window that has not started is data, one without data is not", () => {
  expect(status(provider(window({ state: "idle" })))).toBe("ok");
  expect(status(provider(window({ state: "no_data" })))).toBe("none");
  expect(verdict(provider())).toBe("No limit data.");
});

test("the verdict says what the worst window means for the work", () => {
  expect(verdict(provider(window()))).toMatch(/^On track/);
  expect(verdict(provider(window({ state: "pace", runs_out_at: later(1), resets_at: later(2.5) })))).toBe("Pace above target — 5 hours: runs out in ~1 h, resets in 2 h 30 min.");
  expect(verdict(provider(window({ state: "high", used_percent: 93 })))).toBe("Almost used up — 5 hours: 7% left. Better hold new Claude tasks until the reset.");
  expect(verdict(provider(window({ id: "week", state: "out", used_percent: 100 })))).toBe("Used up — Week: Claude tasks wait for the reset.");
});

test("a forecast only when there is something to worry about", () => {
  expect(forecast(window())).toBe("");
  expect(forecast(window({ state: "out" }))).toBe("");
  expect(forecast(window({ state: "high", used_percent: 90.4 }))).toBe("10% left");
});

test("the reset: a time today, a weekday within a week, then a date", () => {
  expect(resetTime(later(2))).toBe("at 14:00");
  expect(resetTime(later(48))).toBe("Fri 12:00");
  expect(resetTime(later(24 * 12))).toMatch(/28/);
  expect(resetTime(null)).toBe("—");
  expect(resetText(window({ state: "out" }))).toBe("used up · resets at 14:00");
  expect(resetText(window({ state: "idle", resets_at: null }))).toBe("opens with the first request");
});

test("spans never have more than two units", () => {
  expect([0, 45 * 60, 3600, 2 * 3600 + 120, 57 * 3600, 48 * 3600].map(span)).toEqual(["0 min", "45 min", "1 h", "2 h 02 min", "2 d 9 h", "2 d"]);
});

test("the scale stays inside its track, and an empty window has no target", () => {
  expect(scale(window({ used_percent: 130, target_percent: -5 }))).toMatchObject({ used: 100, target: 0, caption: "now: 3 h of 5 h" });
  expect(scale(window({ state: "idle", used_percent: 0 }))).toEqual({ used: 0, target: null, caption: "" });
  expect(percent(null)).toBe("—");
});

test("the number warns 20 points before the threshold that the user chose", () => {
  expect(tone(window({ used_percent: 69 }), 90)).toBe("ok");
  expect(tone(window({ used_percent: 70 }), 90)).toBe("pace");
  expect(tone(window({ used_percent: 70 }), 95)).toBe("ok");
  expect(tone(window({ state: "high", used_percent: 70 }), 95)).toBe("out");
  expect(tone(window({ state: "no_data" }), 90)).toBe("none");
});

test("the tip tells the target and what comes at this pace", () => {
  expect(windowTip(window())).toBe("5 hours: 40% used. Target for now 60%: 3 h of 5 h passed. At this pace it lasts until the reset (at 14:00).");
  expect(windowTip(window({ state: "pace", runs_out_at: later(1) }))).toContain("runs out in ~1 h, 2 h before the reset");
});

describe("on the page", () => {
  const limits = (): Limits => ({ warn_percent: 90, providers: [provider(window(), window({ id: "week", state: "out", used_percent: 100 }))] }) as Limits;
  const state = (value: Limits | null | undefined) => () => {
    const state = fixture("board");
    if (value === undefined) delete state.limits;
    else state.limits = value;
    return state;
  };

  test("the card has the percent of each window and opens the usage page", async () => {
    const { ui } = await openSection(LimitsCard, {}, { state: state(limits()) });
    expect(screen.getByRole("region", { name: "Limits" }).textContent).toMatch(/Claude\s*5h 40%\s*wk 100%/);
    screen.getByRole("button", { name: "Details ›" }).click();
    expect(ui.tab).toBe("usage");
  });

  test("each provider has its row, and Codex only the windows that its plan has", async () => {
    const codex = { ...provider(window({ id: "week", used_percent: 28 })), id: "codex", name: "Codex" } as LimitProvider;
    const opencode = { ...provider(window()), id: "opencode", name: "opencode" } as LimitProvider;
    await openSection(LimitsCard, {}, { state: state({ ...limits(), providers: [provider(window()), opencode, codex] }) });
    const text = screen.getByRole("region", { name: "Limits" }).textContent;
    expect(text).toMatch(/Claude\s*5h 40%\s*opencode\s*5h 40%\s*Codex\s*wk 28%/);
  });

  test("limits that could not be got are no data; a service without limits has no card", async () => {
    await openSection(LimitsCard, {}, { state: state(null) });
    expect(screen.getAllByText("no data")).toHaveLength(2);
    cleanup();
    await openSection(LimitsCard, {}, { state: state(undefined) });
    expect(screen.queryByText("Limits")).toBeNull();
  });

  test("the button allows exactly the windows on screen, once, and says why it did not work", async () => {
    const hold: LimitHold = {
      provider: "claude", name: "Claude", at: later(-1), waiting: 2,
      windows: [{ id: "five_hour", used_percent: 82, threshold_percent: 80, resets_at: later(2) }, { id: "week", used_percent: 61, threshold_percent: 60, resets_at: later(-1) }],
    };
    let answer = (_: string | null) => {};
    const allow = vi.fn(() => new Promise<string | null>((resolve) => (answer = resolve)));
    render(LimitHolds, { holds: [hold], allow });
    const text = screen.getByRole("region", { name: "Claude: paused at the limit" }).textContent;
    expect(text).toContain("5 hours: 82%, threshold 80%, resets at 14:00");
    expect(text).toContain("Week: 61%, threshold 60%, the window has reset since");
    expect(text).toContain("Tasks waiting: 2");
    await fireEvent.click(button("Allow the work"));
    await fireEvent.click(button("Allowing…"));
    expect(allow.mock.calls).toEqual([["claude", ["five_hour", "week"]]]);
    answer("the file is read-only");
    await settle();
    expect(screen.getByRole("alert").textContent).toBe("the file is read-only");
    expect(button("Allow the work").disabled).toBe(false);
  });

  test("a provider shows its verdict, the note of a failure and that its data is old", () => {
    const failed = { ...provider(), id: "opencode", name: "opencode", status: "error", note: "no key" } as LimitProvider;
    const old = { ...provider(window()), status: "error", plan: "Max" } as LimitProvider;
    render(ProviderCards, { limits: { warn_percent: 90, providers: [old, failed] } as Limits });
    expect(screen.getByText("Max · data not refreshed")).toBeTruthy();
    const card = screen.getByRole("heading", { name: "opencode" }).closest("section")!;
    expect(within(card).getByText("No limit data.")).toBeTruthy();
    expect(within(card).getByText("no key")).toBeTruthy();
  });

  test("a Codex account without subscription limits shows the note of the service and no windows", () => {
    const limits = answer("limitsEdge") as Limits;
    const { note } = limits.providers.find(({ id }) => id === "codex")!;
    expect(note).toBeTruthy();
    render(ProviderCards, { limits });
    const card = screen.getByRole("heading", { name: "Codex" }).closest("section")!;
    expect(within(card).getByText(note!)).toBeTruthy();
    expect(card.textContent).not.toMatch(/5 hours|Week/);
  });
});
