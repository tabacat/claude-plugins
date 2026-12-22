<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import { T } from "../lib/lang.svelte.ts";
  import DataTable from "./DataTable.svelte";

  const { Story } = defineMeta({ title: "Kit/Data table" });
  const ROWS = [["large-4", 12, 34_000], ["small-4", 5, 1_200]] as const;
</script>

{#snippet table(props: { card?: boolean; dim?: boolean })}
  <DataTable {...props} columns={[{ label: T("Модель", "Model") }, { label: T("Циклы", "Cycles"), title: T("Запросы к модели", "Requests to the model") }, { label: T("Выход", "Output") }]}>
    {#each ROWS as [model, cycles, output] (model)}
      <tr><td>{model}</td><td>{cycles}</td><td>{output}</td></tr>
    {/each}
  </DataTable>
{/snippet}

<Story name="On the page" asChild>{@render table({})}</Story>
<Story name="On a card" asChild>{@render table({ card: true })}</Story>
<Story name="Old rows while new ones load" asChild>{@render table({ dim: true })}</Story>
