/** Arrow keys, Home and End of a radio group or a tab list: moves the focus and clicks, as native radio buttons do. */
export function moveChoice(event: KeyboardEvent & { currentTarget: HTMLElement }, selector: string): void {
  const list = [...event.currentTarget.querySelectorAll<HTMLElement>(selector)].filter((el) => !(el as HTMLButtonElement).disabled);
  const at = list.indexOf(document.activeElement as HTMLElement);
  if (at < 0) return;
  const next = (at + 1) % list.length;
  const previous = (at - 1 + list.length) % list.length;
  const to = { ArrowRight: next, ArrowDown: next, ArrowLeft: previous, ArrowUp: previous, Home: 0, End: list.length - 1 }[event.key];
  if (to === undefined) return;
  event.preventDefault();
  list[to]!.focus();
  list[to]!.click();
}
