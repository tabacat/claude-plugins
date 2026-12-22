<script lang="ts">
  import Chip, { type ChipKind } from "../../../kit/Chip.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import type { Task } from "../../../lib/types.ts";

  let { task }: { task: Task } = $props();

  const looks = $derived<Record<string, [ChipKind, string]>>({
    draft: ["pr-draft", T("черновик", "draft")],
    open: ["pr-open", T("открыт", "open")],
    merged: ["pr-merged", T("смержен", "merged")],
    closed: ["pr-closed", T("закрыт", "closed")],
  });
  const look = $derived(looks[task.pr_state ?? ""]);
</script>

{#if task.pr && task.pr_url}
  <Chip kind={look?.[0] ?? "pr-open"} href={task.pr_url} title={look?.[1]}>PR #{task.pr}</Chip>
{:else if task.pr}
  <Chip kind="pr-draft">PR #{task.pr}</Chip>
{/if}
