import { toast } from "../kit/toast.svelte.ts";
import { T } from "../lib/lang.svelte.ts";

/** An entry function whose section task has not come yet. The last section task removes this file. */
export const notPorted = (name: string): void => toast(T(`«${name}» ещё не перенесено`, `“${name}” is not ported yet`));
