<script lang="ts">
  import { getPanel } from "../../lib/panel.svelte.ts";
  import CheckWindow from "./ci/CheckWindow.svelte";
  import AddProject from "./dialogs/AddProject.svelte";
  import AllowPaths from "./dialogs/AllowPaths.svelte";
  import Amend from "./dialogs/Amend.svelte";
  import AttachFiles from "./dialogs/AttachFiles.svelte";
  import CancelTask from "./dialogs/CancelTask.svelte";
  import GiveTask from "./dialogs/GiveTask.svelte";
  import Legend from "./dialogs/Legend.svelte";
  import MoreRounds from "./dialogs/MoreRounds.svelte";
  import RemoveProject from "./dialogs/RemoveProject.svelte";
  import ScriptOutput from "./dialogs/ScriptOutput.svelte";
  import StartAfter from "./dialogs/StartAfter.svelte";
  import { boardOf } from "./state.svelte.ts";

  /** The windows of the board: one dialog at a time, and the window of the checks beside its chip. */
  const board = boardOf(getPanel());
  const dialog = $derived(board.dialog);
  const onclose = () => void (board.dialog = null);

  function onkeydown(event: KeyboardEvent): void {
    if (event.key === "Escape" && !event.defaultPrevented && board.escape()) event.preventDefault();
  }
</script>

<svelte:document {onkeydown} />

{#if board.ci}<CheckWindow target={board.ci.target} anchor={board.ci.anchor} />{/if}

{#if dialog?.kind === "legend"}<Legend {onclose} />
{:else if dialog?.kind === "add-project"}<AddProject {onclose} />
{:else if dialog?.kind === "forget"}<RemoveProject project={dialog.project} {onclose} />
{:else if dialog?.kind === "enqueue"}<GiveTask project={dialog.project} {onclose} />
{:else if dialog?.kind === "paths"}<AllowPaths project={dialog.project} task={dialog.task} {onclose} />
{:else if dialog?.kind === "after"}<StartAfter project={dialog.project} task={dialog.task} {onclose} />
{:else if dialog?.kind === "amend"}<Amend project={dialog.project} task={dialog.task} {onclose} />
{:else if dialog?.kind === "cancel"}<CancelTask project={dialog.project} task={dialog.task} {onclose} />
{:else if dialog?.kind === "rounds"}<MoreRounds project={dialog.project} task={dialog.task} {onclose} />
{:else if dialog?.kind === "files"}<AttachFiles project={dialog.project} task={dialog.task} files={dialog.files} {onclose} />
{:else if dialog?.kind === "script"}<ScriptOutput project={dialog.project} task={dialog.task} index={dialog.index} {onclose} />
{/if}
