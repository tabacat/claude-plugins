<script lang="ts">
  import type { Chat } from "./chat.svelte.ts";
  import ContextWindow from "./ContextWindow.svelte";
  import Feed from "./Feed.svelte";
  import Footer from "./Footer.svelte";
  import Input from "./Input.svelte";
  import Queue from "./Queue.svelte";
  import WorkLine from "./WorkLine.svelte";

  /** The chat of a session. `note`: what it says while the task has no session. A hidden one keeps the place in its feed. */
  let { chat, role, note = "", shown = true }: { chat: Chat; role: string; note?: string; shown?: boolean } = $props();
  let contextButton = $state<HTMLButtonElement>();
</script>

<div class="chat" hidden={!shown}>
  <Feed {chat} {role} {note} />
  {#if shown && chat.running}<WorkLine {chat} />{/if}
  <Queue {chat} />
  <Input {chat} />
  <Footer {chat} bind:contextButton />
  {#if shown && chat.contextOpen && chat.context}<ContextWindow {chat} info={chat.context} button={contextButton} />{/if}
</div>

<style>
  .chat { position: absolute; inset: 0; display: flex; flex-direction: column; min-height: 0; }
</style>
