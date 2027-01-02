<script lang="ts">
  import { untrack } from "svelte";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import { ChatActions, questionsOf } from "../board/index.ts";
  import ChatView from "./chat/ChatView.svelte";
  import PlanQuestionsCard from "./chat/PlanQuestionsCard.svelte";
  import { fetchTaskReview, hasReviewContext, reviewSignature, shouldShowReview } from "./chat/review.ts";
  import type { TaskReviewResponse } from "./chat/reviewTypes.ts";
  import { getConsoles } from "./consoles.svelte.ts";
  import { tabNote } from "./info.ts";
  import type { Tab } from "./tab.svelte.ts";
  import type { Screen } from "./terminal/screen.ts";

  /** The terminal or the chat of a tab. A hidden one stays on the page: its terminal keeps the picture and its feed the place. */
  let { tab, shown }: { tab: Tab; shown: boolean } = $props();
  const panel = getPanel();
  const consoles = getConsoles(panel);
  const fresh = $derived(tab.task ? undefined : { busy: tab.busy, start: () => consoles.startFresh(tab) });
  const note = $derived(tabNote(tab));
  const isChat = $derived(tab.kind === "chat");
  const planQuestions = $derived(
    !panel.terminal && !!tab.taskData && !!tab.projectData && !!tab.sid && tab.sid === tab.taskData.session?.id
      ? questionsOf(tab.taskData)
      : [],
  );
  const planPr = $derived(tab.taskData?.pr && tab.taskData.pr_url ? { number: tab.taskData.pr, url: tab.taskData.pr_url } : null);
  const role = $derived(tab.role ?? "worker");
  const reviewFlags = $derived(shouldShowReview(role, tab.taskData));
  const reviewActive = $derived(
    isChat && !!tab.task && !!tab.project && (reviewFlags.showPlanReview || reviewFlags.showCodeReview) && hasReviewContext(tab.taskData),
  );
  const revSig = $derived(reviewSignature(tab.taskData));

  let reviewData = $state<TaskReviewResponse | null>(null);
  let reviewLoading = $state(false);
  let reviewRefreshing = $state(false);
  let reviewError = $state<string | null>(null);
  let reviewReq = 0;

  async function loadReview(refresh: boolean): Promise<void> {
    const project = tab.project;
    const taskId = tab.task;
    if (!project || !taskId) return;
    const seq = ++reviewReq;
    if (refresh) {
      reviewRefreshing = true;
    } else if (!reviewData) {
      reviewLoading = true;
    }
    try {
      const data = await fetchTaskReview(panel, project, taskId, refresh);
      if (seq !== reviewReq) return;
      reviewData = data;
      reviewError = null;
    } catch (e) {
      if (seq !== reviewReq) return;
      reviewError = e instanceof Error ? e.message : T("Не удалось загрузить ревью", "Failed to load review");
    } finally {
      if (seq === reviewReq) {
        reviewLoading = false;
        reviewRefreshing = false;
      }
    }
  }

  $effect(() => {
    const project = tab.project;
    const taskId = tab.task;
    const sig = revSig;
    const active = reviewActive;
    untrack(() => {
      if (!active || !project || !taskId) {
        reviewReq++;
        reviewData = null;
        reviewError = null;
        reviewLoading = false;
        reviewRefreshing = false;
        return;
      }
      void sig;
      void loadReview(false);
    });
  });

  function openReviewerSession(sid: string): void {
    if (!tab.project || !tab.task) return;
    void consoles.open("open_reviewer", tab.project, tab.task, sid);
  }

  /** xterm.js makes the element itself. The size of the terminal follows the size of its place. */
  const host = (screen: Screen) => (place: HTMLElement) => {
    place.append(screen.host);
    const observer = new ResizeObserver(() => screen.fit());
    observer.observe(place);
    return () => observer.disconnect();
  };
</script>

<!-- Not in the window of one console: it has no windows of the board. -->
{#snippet feedEnd()}
  {#if tab.chat && planQuestions.length > 0 && !tab.chat.pending}
    <PlanQuestionsCard
      questions={planQuestions}
      pr={planPr}
      sending={tab.chat.sending || tab.chat.modelSaving}
      updating={tab.chat.running || (!!tab.chat.sendingMessage && !tab.chat.sending) || (tab.chat.status?.arriving?.length ?? 0) > 0}
      readOnly={tab.chat.readOnly || tab.chat.cutOff || tab.chat.phase !== "ready"}
      onsend={(text) => tab.chat?.sendText(text)}
      onlink={(href, outside) => tab.chat?.openLink(href, outside)}
    />
  {/if}
{/snippet}
{#snippet actions()}
  {#if tab.taskData && tab.projectData && !panel.terminal}<ChatActions project={tab.projectData} task={tab.taskData} sid={tab.sid} />{/if}
{/snippet}
{#if tab.chat}
  <ChatView
    chat={tab.chat}
    {role}
    note={tab.state === "none" ? (note?.text ?? "") : ""}
    shown={shown && isChat}
    {fresh}
    {feedEnd}
    {actions}
    defaultTasksOpen={panel.ui.chatTasksOpen}
    review={reviewData}
    {reviewLoading}
    {reviewRefreshing}
    {reviewError}
    showPlanReview={reviewFlags.showPlanReview}
    showCodeReview={reviewFlags.showCodeReview}
    onrefreshreview={() => void loadReview(true)}
    onopenreviewer={openReviewerSession}
    onimage={(src, name) => consoles.showImage(src, name)}
  />
{/if}
<!-- Under the terminal: it shows while the terminal has not opened. -->
{#if note && shown && !isChat}
  <div class="note"><span class={{ blocked: note.blocked }}>{note.blocked ? "◆ " : ""}{note.text}</span>
    {#if note.reload}<button type="button" onclick={() => panel.reload()}>{T("Перезагрузить", "Reload")}</button>{/if}
  </div>
{/if}
{#if tab.screen}
  <div class="terminal" hidden={!shown || isChat || tab.conn === "stale"} {@attach host(tab.screen)}></div>
{/if}

<style>
  .terminal { position: absolute; inset: 0; }
  .terminal :global(> div) { position: absolute; inset: 12px 14px 8px; overflow: hidden; }
  .note { position: absolute; inset: 0; padding: 12px 14px; font: 12.5px/1.55 "JetBrains Mono", var(--mono); color: var(--term-muted); white-space: pre-line; }
  button {
    display: block; margin-top: 12px; font: inherit; line-height: 1; min-height: 28px; padding: 0 10px; border: 1px solid var(--term-line); border-radius: 6px; background: none;
    color: var(--term-ink); cursor: pointer;
  }
  button:hover { background: var(--term-hover); }
  .blocked { color: var(--term-blocked); }
  :global([data-phone]) button { min-height: var(--tap); }
</style>
