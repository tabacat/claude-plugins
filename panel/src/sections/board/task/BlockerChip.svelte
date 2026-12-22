<script lang="ts">
  import Chip from "../../../kit/Chip.svelte";
  import { tip } from "../../../kit/tip.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { Blocker, Ref } from "../model/deps.ts";
  import { boardOf } from "../state.svelte.ts";

  /** A task that holds another one. A click highlights everything connected with it. `from`: the row of the chip. */
  let { blocker, from }: { blocker: Blocker; from: Ref } = $props();
  const board = boardOf(getPanel());

  const text = $derived.by(() => {
    const { ref, task, note } = blocker;
    const lines = !ref
      ? [T("Проект не загружен в панели", "The project is not loaded in the panel")]
      : task
        ? [task.title || "", task.label + (task.needs ? `: ${task.needs}` : "")]
        : [T("Задача не найдена", "The task is not found")];
    return [...lines, note].filter(Boolean).join("\n");
  });
</script>

{#if blocker.ref}
  {const ref = $derived(blocker.ref)}
  <Chip kind="dep-{blocker.kind}" on={board.highlight === ref} onclick={() => board.toggleHighlight(ref, from)} {@attach tip(() => text, "[data-brick]")}>{blocker.sameProject ? blocker.id : blocker.name}</Chip>
{:else}
  <Chip kind="dep-none" {@attach tip(() => text, "[data-brick]")}>{blocker.name.replace(/\/(?=[^/]*$)/, " / ")}</Chip>
{/if}
