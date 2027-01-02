<script lang="ts">
  import { onMount, type Snippet } from "svelte";
  import type { Chat } from "./chat.svelte.ts";
  import ContextWindow from "./ContextWindow.svelte";
  import Feed from "./Feed.svelte";
  import Footer from "./Footer.svelte";
  import Input from "./Input.svelte";
  import ModelWindow from "./ModelWindow.svelte";
  import type { TaskReviewResponse } from "./reviewTypes.ts";
  import { staleness } from "./stale.ts";
  import StaleNotice from "./StaleNotice.svelte";
  import { backgroundTasksOf } from "./tasks.ts";
  import TasksSidebar from "./TasksSidebar.svelte";
  import WorkLine from "./WorkLine.svelte";

  /**
   * The chat of a session. `note`: what it says while the task has no session. A hidden one keeps the place in its feed.
   * `fresh`: the chat of a coordinator, which can start a new session; `busy` while one is on its way.
   */
  interface Props {
    chat: Chat;
    role: string;
    note?: string;
    shown?: boolean;
    fresh?: { busy: boolean; start: () => void } | undefined;
    /** Stands at the end of the chat feed, before the working line. */
    feedEnd?: Snippet | undefined;
    /** Stands above the message field. */
    actions?: Snippet | undefined;
    /** Shows an attached picture over the page. */
    onimage?: ((src: string, name: string) => void) | undefined;
    /** Opens the background tasks side panel initially (used in stories). */
    defaultTasksOpen?: boolean;
    /** Cached review data for interleaving code review rounds and plan-review blocks. */
    review?: TaskReviewResponse | null;
    reviewLoading?: boolean;
    reviewRefreshing?: boolean;
    reviewError?: string | null;
    showPlanReview?: boolean;
    showCodeReview?: boolean;
    onrefreshreview?: (() => void) | undefined;
    onopenreviewer?: ((sid: string) => void) | undefined;
  }
  let {
    chat,
    role,
    note = "",
    shown = true,
    fresh,
    feedEnd,
    actions,
    onimage,
    defaultTasksOpen = false,
    review = null,
    reviewLoading = false,
    reviewRefreshing = false,
    reviewError = null,
    showPlanReview = false,
    showCodeReview = false,
    onrefreshreview,
    onopenreviewer,
  }: Props = $props();
  let input = $state<Input>();
  let modelButton = $state<HTMLButtonElement>();
  let contextButton = $state<HTMLButtonElement>();
  let tasksOverride = $state<boolean | null>(null);
  const tasksOpen = $derived(tasksOverride ?? defaultTasksOpen);
  const tasks = $derived(backgroundTasksOf(chat.events, chat.running));
  const tasksRunning = $derived(tasks.filter((t) => t.status === "running").length);
  function toggleTasks(): void {
    tasksOverride = !tasksOpen;
  }

  // The warning comes by itself to an open chat.
  let now = $state(Date.now());
  onMount(() => {
    const timer = setInterval(() => { now = Date.now(); }, 60_000);
    return () => clearInterval(timer);
  });
  const stale = $derived(fresh && chat.phase === "ready"
    ? staleness(chat.events, chat.status, chat.context?.used ?? null, chat.staleClosed, now) : null);
</script>

<div class="chat" hidden={!shown}>
  <div class="main">
    <Feed
      {chat}
      {role}
      {note}
      {shown}
      {review}
      {reviewLoading}
      {reviewRefreshing}
      {reviewError}
      {showPlanReview}
      {showCodeReview}
      {onrefreshreview}
      {onopenreviewer}
      onquote={(text) => input?.quote(text)}
    >
      {@render feedEnd?.()}
      {#if shown && chat.running}<WorkLine {chat} />{/if}
    </Feed>
    {#if shown && fresh && stale}
      <StaleNotice idleMs={stale.idleMs} tokens={stale.tokens} busy={fresh.busy} onfresh={fresh.start} onclose={() => (chat.staleClosed = stale.turn)} />
    {/if}
    {#if shown}{@render actions?.()}{/if}
    <Input bind:this={input} {chat} {onimage} />
    <Footer {chat} bind:modelButton bind:contextButton tasksCount={tasks.length} {tasksRunning} {tasksOpen} onToggleTasks={toggleTasks} />
  </div>
  {#if tasksOpen}
    <div class="side"><TasksSidebar {tasks} onclose={toggleTasks} /></div>
  {/if}
  {#if shown && chat.contextOpen && chat.context}<ContextWindow {chat} info={chat.context} button={contextButton} />{/if}
  {#if shown && chat.modelOpen && chat.switchesModel}
    <ModelWindow tools={chat.harnesses?.map(({ id, name }) => ({ value: id, label: name })) ?? null} tool={chat.harness} picked={chat.pickedHarness ?? chat.harness}
      onpick={(tool) => chat.pickHarness(tool)} model={chat.status?.model ?? ""} effort={chat.status?.effort ?? ""}
      models={chat.models?.models ?? null} modelFormat={chat.models?.model_format ?? null} efforts={chat.models?.efforts ?? null} error={chat.modelsError} tokens={chat.context?.used ?? null}
      busy={chat.atWork} saving={chat.modelSaving} button={modelButton} onretry={() => void chat.loadModels()}
      onapply={async (model, effort) => { if (await chat.setModel(model, effort)) modelButton?.focus(); }}
      onclose={(back) => { chat.modelOpen = false; if (back) modelButton?.focus(); }} />
  {/if}
</div>

<style>
  .chat { position: absolute; inset: 0; display: flex; min-height: 0; container-type: inline-size; }
  .main { flex: 1; min-width: 0; display: flex; flex-direction: column; min-height: 0; }
  .side { flex: none; display: flex; min-height: 0; }
  @container (max-width: 640px) {
    .side { position: absolute; inset: 0 0 0 auto; z-index: 5; box-shadow: var(--sh-dialog); max-width: 90%; }
  }
</style>
