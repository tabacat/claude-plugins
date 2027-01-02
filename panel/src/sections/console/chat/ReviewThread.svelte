<script lang="ts">
  import { T, pl, plRu } from "../../../lib/lang.svelte.ts";
  import Markdown from "./Markdown.svelte";
  import type { ReviewCommentRole, ReviewSeverity, ReviewThreadData } from "./reviewTypes.ts";

  let {
    thread,
    initialOpen,
    onlink = () => {},
  }: {
    thread: ReviewThreadData;
    initialOpen?: boolean;
    onlink?: (href: string, outside: boolean) => void;
  } = $props();

  let open = $state(false);
  let initialized = false;

  $effect(() => {
    if (!initialized) {
      open = initialOpen ?? !thread.is_resolved;
      initialized = true;
    }
  });

  function lineKind(line: string): string {
    if (line.startsWith("+")) return "added";
    if (line.startsWith("-")) return "removed";
    if (line.startsWith("@@")) return "place";
    return "";
  }

  function trimHunk(hunk: string): string[] {
    const lines = hunk.replace(/\r\n/g, "\n").split("\n");
    if (lines.length <= 10) return lines;
    const head = lines[0]?.startsWith("@@") ? [lines[0]] : [];
    const tail = lines.slice(lines.length - 8);
    return [...head, ...tail];
  }

  function lineLabel(t: ReviewThreadData): string {
    if (t.line == null) return T("файл", "file");
    if (t.start_line != null && t.start_line !== t.line) return `L${t.start_line}–${t.line}`;
    return `L${t.line}`;
  }

  function roleLabel(role: ReviewCommentRole): string {
    if (role === "reviewer") return T("Ревьюер", "Reviewer");
    if (role === "worker") return T("Воркер", "Worker");
    return T("Участник", "Human");
  }

  function severityLabel(sev: ReviewSeverity): string {
    if (sev === "blocking") return T("блокер", "blocking");
    if (sev === "question") return T("вопрос", "question");
    return T("мелочь", "nit");
  }

  function shortTime(iso: string): string {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return "";
    return d.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit" });
  }

  function replyCountLabel(count: number): string {
    const replies = Math.max(0, count - 1);
    if (replies === 0) return "";
    return T(
      `${replies} ${plRu(replies, "ответ", "ответа", "ответов")}`,
      `${replies} ${pl(replies, "reply", "replies")}`,
    );
  }

  const hunkLines = $derived(thread.diff_hunk ? trimHunk(thread.diff_hunk) : []);
  const externalUrl = $derived(thread.html_url || thread.comments[0]?.html_url || null);
</script>

<article class={["thread", { resolved: thread.is_resolved, open }]}>
  <div class="head">
    <button type="button" class="toggle" aria-expanded={open} onclick={() => (open = !open)}>
      <span class="chev" aria-hidden="true">{open ? "▾" : "▸"}</span>
      <span class="path" title={thread.path}>{thread.path}</span>
      <span class="loc">{lineLabel(thread)}</span>
      {#if thread.severity && !thread.is_resolved}
        <span class={["sev", thread.severity]}>{severityLabel(thread.severity)}</span>
      {/if}
      {#if thread.is_outdated && !thread.is_resolved}
        <span class="badge outdated">{T("устарел", "outdated")}</span>
      {/if}
      {#if thread.is_resolved}
        <span class="badge ok">✓ {T("Решён", "Resolved")}</span>
      {:else}
        <span class="badge open">{T("Открыт", "Open")}</span>
      {/if}
      {#if !open && thread.comments.length > 1}
        <span class="meta">{replyCountLabel(thread.comments.length)}</span>
      {/if}
    </button>
    {#if externalUrl}
      <a
        class="gh"
        href={externalUrl}
        rel="noopener noreferrer"
        title={T("Открыть на GitHub", "Open on GitHub")}
        onclick={(event) => {
          event.preventDefault();
          onlink(externalUrl, event.ctrlKey || event.metaKey);
        }}
      >GitHub ↗</a>
    {/if}
  </div>

  {#if open}
    {#if hunkLines.length > 0}
      <div class="hunk-wrap">
        <pre class="diff">{#each hunkLines as line, i (i)}<span class={lineKind(line)}>{line}</span>{#if i < hunkLines.length - 1}{"\n"}{/if}{/each}</pre>
      </div>
    {/if}

    <div class="comments">
      {#each thread.comments as comment (comment.id)}
        <div class="comment">
          <div class="comment-head">
            {#if comment.avatar_url}
              <img class="avatar-img" src={comment.avatar_url} alt="" />
            {:else}
              <span class={["avatar", comment.role]}>{comment.author.slice(0, 1).toUpperCase()}</span>
            {/if}
            <span class="author">{comment.author}</span>
            <span class={["role", comment.role]}>{roleLabel(comment.role)}</span>
            {#if shortTime(comment.created_at)}
              <span class="time">{shortTime(comment.created_at)}</span>
            {/if}
          </div>
          <div class="comment-body">
            <Markdown text={comment.body} {onlink} />
          </div>
        </div>
      {/each}
    </div>
  {/if}
</article>

<style>
  .thread {
    background: var(--surface);
    border-radius: 10px;
    box-shadow: 0 0 0 1px var(--line-strong);
    overflow: hidden;
  }
  .thread.resolved {
    box-shadow: 0 0 0 1px var(--line);
  }
  .head {
    display: flex;
    align-items: center;
    gap: 6px;
    background: var(--surface-2);
    padding-right: 8px;
  }
  .thread.resolved:not(.open) .head {
    background: var(--surface);
  }
  .toggle {
    flex: 1;
    min-width: 0;
    min-height: 34px;
    display: flex;
    align-items: center;
    gap: 6px;
    padding: 5px 10px;
    border: 0;
    background: transparent;
    color: var(--ink);
    text-align: left;
    cursor: pointer;
    font: inherit;
    font-size: 12.5px;
    flex-wrap: wrap;
  }
  .toggle:hover {
    background: var(--soft-hover);
  }
  .chev {
    color: var(--muted);
    width: 10px;
    flex-shrink: 0;
  }
  .path {
    font: 600 12px/1.35 "JetBrains Mono", var(--mono);
    color: var(--ink);
    overflow-wrap: anywhere;
  }
  .thread.resolved .path {
    color: var(--ink-2);
  }
  .loc {
    font: 11.5px/1.3 "JetBrains Mono", var(--mono);
    color: var(--muted);
    background: var(--surface);
    box-shadow: 0 0 0 1px var(--line);
    border-radius: 4px;
    padding: 1px 5px;
  }
  .sev,
  .badge {
    font-size: 11px;
    font-weight: 600;
    line-height: 1.3;
    border-radius: 999px;
    padding: 1px 7px;
    white-space: nowrap;
  }
  .sev.blocking {
    background: var(--fail-fill);
    color: var(--fail-text);
  }
  .sev.question {
    background: var(--goal-fill);
    color: var(--goal-text);
  }
  .sev.nit {
    background: var(--wait-fill);
    color: var(--wait-text);
  }
  .badge.ok {
    background: var(--ok-fill);
    color: var(--ok-text);
  }
  .badge.open {
    background: var(--wait-fill);
    color: var(--wait-text);
  }
  .badge.outdated {
    background: var(--surface);
    color: var(--muted);
    box-shadow: 0 0 0 1px var(--line);
  }
  .meta {
    font-size: 11.5px;
    color: var(--muted);
  }
  .gh {
    font-size: 11.5px;
    color: var(--link);
    text-decoration: none;
    white-space: nowrap;
    padding: 3px 6px;
    border-radius: 6px;
  }
  .gh:hover {
    background: var(--soft-hover);
    text-decoration: underline;
  }
  .hunk-wrap {
    border-top: 1px solid var(--line);
    background: var(--surface);
    max-height: 220px;
    overflow: auto;
  }
  pre.diff {
    margin: 0;
    padding: 6px 0;
    font: 12px/1.45 "JetBrains Mono", var(--mono);
    color: var(--ink);
    white-space: pre;
    overflow-wrap: normal;
  }
  .diff span {
    display: inline-block;
    min-width: 100%;
    padding: 0 10px;
    box-sizing: border-box;
  }
  .diff .added {
    color: var(--ok-text);
    background: var(--ok-fill);
  }
  .diff .removed {
    color: var(--fail-text);
    background: var(--fail-fill);
  }
  .diff .place {
    color: var(--muted);
    background: var(--surface-2);
  }
  .comments {
    border-top: 1px solid var(--line);
    display: flex;
    flex-direction: column;
  }
  .comment {
    padding: 9px 12px;
  }
  .comment + .comment {
    border-top: 1px solid var(--line);
    background: var(--row-soft);
  }
  .comment-head {
    display: flex;
    align-items: center;
    gap: 6px;
    margin-bottom: 5px;
    font-size: 12px;
  }
  .avatar,
  .avatar-img {
    width: 18px;
    height: 18px;
    border-radius: 50%;
    flex-shrink: 0;
  }
  .avatar-img {
    object-fit: cover;
  }
  .avatar {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    font-size: 10.5px;
    font-weight: 700;
    color: var(--surface);
    background: var(--muted);
  }
  .avatar.reviewer {
    background: var(--role-reviewer);
  }
  .avatar.worker {
    background: var(--role-worker);
  }
  .author {
    font-weight: 600;
    color: var(--ink);
  }
  .role {
    font-size: 10.5px;
    font-weight: 600;
    padding: 0 6px;
    border-radius: 999px;
    background: var(--surface-2);
    color: var(--ink-2);
    box-shadow: 0 0 0 1px var(--line);
  }
  .role.reviewer {
    color: var(--role-reviewer);
  }
  .role.worker {
    color: var(--role-worker);
  }
  .time {
    color: var(--muted);
    margin-left: auto;
    font-size: 11px;
  }
  .comment-body {
    padding-left: 24px;
    font-size: 13px;
    line-height: 1.5;
    color: var(--ink);
  }
  :global([data-phone]) .toggle {
    min-height: var(--tap);
  }
  :global([data-phone]) .comment-body {
    padding-left: 0;
  }
</style>
