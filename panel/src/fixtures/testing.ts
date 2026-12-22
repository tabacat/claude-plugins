// A section in a test: jsdom with what it does not have, fake timers, English, and a panel without a backend.
import { cleanup, fireEvent, render, screen, within } from "@testing-library/svelte";
import type { Component } from "svelte";
import { afterEach, beforeEach, vi } from "vitest";
import { setLang } from "../lib/lang.svelte.ts";
import type { Panel, PanelOptions } from "../lib/panel.svelte.ts";
import type { PanelState } from "../lib/types.ts";
import type { TabName } from "../lib/ui.svelte.ts";
import { fakePanel, fixture, type Routes } from "./index.ts";
import SectionStage from "./SectionStage.svelte";

export function testPage(): void {
  beforeEach(() => {
    vi.useFakeTimers();
    setLang("en");
    localStorage.clear();
    history.replaceState(null, "", "/");
    vi.stubGlobal("matchMedia", () => ({ matches: false, addEventListener: () => undefined, removeEventListener: () => undefined }));
    Element.prototype.scrollIntoView = () => undefined; // jsdom has no layout
  });
  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });
}

/** Lets every answer that is ready come. */
export const settle = (ms = 0) => vi.advanceTimersByTimeAsync(ms);

interface Options extends Partial<PanelOptions> {
  tab?: TabName;
  also?: Component;
  /** What the state is at each request; default: the example board. */
  state?: () => PanelState;
  prepare?: (panel: Panel) => void;
}

export async function openSection(Section: Component, routes: Routes = {}, { tab = "tasks", also, state, prepare, ...options }: Options = {}): Promise<Panel> {
  const board = fixture("board", options.mode);
  board.lang = "en";
  const panel = fakePanel({ "GET /api/state": () => structuredClone(state?.() ?? board), ...routes }, options);
  panel.ui.tab = tab;
  prepare?.(panel);
  render(SectionStage, { panel, Section, also });
  await settle();
  return panel;
}

/** A new snapshot of the same state. */
export async function nextState(panel: Panel): Promise<void> {
  await panel.store.load();
  await settle();
}

type Where = HTMLElement | undefined;
export const button = (name: string | RegExp, where?: Where): HTMLButtonElement => (where ? within(where) : screen).getByRole<HTMLButtonElement>("button", { name });
export async function press(name: string | RegExp, where?: Where): Promise<void> {
  await fireEvent.click(button(name, where));
  await settle();
}
export const field = (label: string | RegExp): HTMLInputElement => screen.getByLabelText<HTMLInputElement>(label, { selector: "input, select, textarea" });
/** Types a text; with `change` the field also loses the focus. */
export async function type(input: HTMLElement, value: string, change = false): Promise<void> {
  await fireEvent.input(input, { target: { value } });
  if (change) await fireEvent.change(input);
  await settle();
}
