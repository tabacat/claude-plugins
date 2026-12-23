// The interface that a task shows with `aiflow serve`, next to its chat. Only on the local panel: the server has neither.
export { default as Preview } from "./Preview.svelte";
/** The whole page of /preview. */
export { default as PreviewWindow } from "./PreviewWindow.svelte";
export { getPreviews } from "./previews.svelte.ts";
