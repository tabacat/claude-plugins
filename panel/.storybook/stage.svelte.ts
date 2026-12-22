export type Mode = "local" | "server";

class StageState {
  mode = $state<Mode>("local");
}

/** The mode that the toolbar selected: a story of the frame builds its Panel object for it. */
export const stage = new StageState();
