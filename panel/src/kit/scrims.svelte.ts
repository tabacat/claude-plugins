import { untrack } from "svelte";

/** The dark layers behind the open windows, the last one is on top. */
let layers = $state.raw<HTMLElement[]>([]);

export const scrims = (): HTMLElement[] => layers;

/** Every dark layer over the page is added here: what no layer can cover takes its colours from the list. Returns its removal. */
export function addScrim(layer: HTMLElement): () => void {
  layers = [...untrack(scrims), layer];
  return () => {
    layers = untrack(scrims).filter((other) => other !== layer);
  };
}
