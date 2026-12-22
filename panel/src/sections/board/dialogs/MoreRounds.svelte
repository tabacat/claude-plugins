<script lang="ts">
  import Dialog from "../../../kit/Dialog.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { boardOf } from "../state.svelte.ts";
  import Labelled from "./Labelled.svelte";

  let { project, task: id, onclose }: { project: string; task: string; onclose: () => void } = $props();
  const board = boardOf(getPanel());
  let count = $state(5);
</script>

<Dialog title={T(`Ещё круги для цели ${id}`, `More rounds for goal ${id}`)} submit={T("Дать круги", "Give the rounds")} {onclose} onsubmit={() => void board.addRounds(project, id, count)}>
  <Labelled label={T("Сколько кругов добавить", "How many rounds to add")}>
    <select bind:value={count}>{#each [5, 10, 20] as option (option)}<option value={option}>{option}</option>{/each}</select>
  </Labelled>
</Dialog>
