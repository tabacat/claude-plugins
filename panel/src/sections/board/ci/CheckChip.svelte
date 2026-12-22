<script lang="ts">
  import type { Attachment } from "svelte/attachments";
  import CiChip from "../../../kit/CiChip.svelte";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import type { ChipView, CiTarget } from "../model/ci.ts";
  import { boardOf } from "../state.svelte.ts";

  /** A chip of checks. With `target` it opens their window: on hover and focus for a look, by a click to stay. */
  let { view, target }: { view: ChipView; target?: CiTarget } = $props();
  const board = boardOf(getPanel());
  const leaves: Attachment<HTMLElement> = (chip) => () => board.forgetChip(chip);
</script>

{#if target}
  <CiChip {...view} {@attach leaves} expanded={board.isCiOpen(target)}
    onclick={(event) => board.pinCi(target, event.currentTarget)}
    onmouseenter={(event) => board.openCi(target, event.currentTarget)}
    onmouseleave={() => board.leaveCi()}
    onfocusin={(event) => board.openCi(target, event.currentTarget)}
    onfocusout={() => board.leaveCi()} />
{:else}
  <CiChip {...view} />
{/if}
