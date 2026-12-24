<script lang="ts">
  import { onDestroy } from "svelte";
  import Button from "../../../kit/Button.svelte";
  import Dialog from "../../../kit/Dialog.svelte";
  import { toast } from "../../../kit/toast.svelte.ts";
  import { T } from "../../../lib/lang.svelte.ts";
  import { getPanel } from "../../../lib/panel.svelte.ts";
  import { findProject } from "../../../lib/tasks.ts";
  import type { ActionResult } from "../../../lib/types.ts";
  import { shortOrigin } from "../model/tasks.ts";

  /** A folder, what the service finds in it, then the base branch and how many sessions and reviewers work at once. */
  let { onclose }: { onclose: () => void } = $props();
  const { api, store, ui, desktop } = getPanel();
  const TYPING_MS = 400;

  interface Probe extends ActionResult {
    path: string;
    exists: boolean;
    git: boolean;
    branch: string | null;
    branches: string[];
    base: string;
    name: string;
    concurrency: number;
    review_concurrency: number;
    origin: boolean;
    origin_url: string | null;
    registered: boolean;
    initialized: boolean;
  }

  let folder = $state("");
  /** The answer about the folder that is in the field now; a late one for another folder is dropped. */
  let probe = $state.raw<Probe | null>(null);
  let failure = $state("");
  let checking = $state(false);
  let checked = "";
  let base = $state("");
  /** An empty number field is null. */
  let sessions = $state<number | null>(null);
  let reviewers = $state<number | null>(null);
  let typing: ReturnType<typeof setTimeout> | undefined;
  onDestroy(() => clearTimeout(typing));

  const repository = $derived(probe?.exists && probe.git ? probe : null);
  const ready = $derived(!!repository && !repository.registered);
  const isCount = (value: number | null) => Number.isInteger(value) && value! >= 1;

  async function check(): Promise<void> {
    clearTimeout(typing);
    const path = folder.trim();
    if (path === checked) return;
    checked = path;
    probe = null;
    failure = "";
    checking = !!path;
    if (!path) return;
    try {
      const answer = await api.action<Probe>({ action: "probe_project", value: path });
      if (path !== checked) return;
      probe = answer;
      base = answer.base;
      sessions = Math.max(1, answer.concurrency || 1);
      reviewers = Math.max(1, answer.review_concurrency || 1);
    } catch (error) {
      if (path !== checked) return;
      failure = (error as Error).message;
      checked = ""; // the same folder can be checked again
    }
    checking = false;
  }

  function typed(): void {
    clearTimeout(typing);
    typing = setTimeout(check, TYPING_MS);
  }

  async function pick(): Promise<void> {
    const path = await desktop!.pickFolder!().catch(() => null);
    if (!path) return;
    folder = path;
    await check();
  }

  type Line = { mark: "✓" | "✗" | "!" | "…"; text: string };
  const lines = $derived.by((): Line[] => {
    if (checking) return [{ mark: "…", text: T("проверяю…", "checking…") }];
    if (failure) return [{ mark: "✗", text: failure }];
    if (!probe) return [];
    if (!probe.exists) return [{ mark: "✗", text: T("папка не найдена", "folder not found") }];
    if (!probe.git)
      return [{ mark: "✗", text: T("в папке нет git-репозитория — выберите корень репозитория или выполните git init", "the folder has no git repository — choose the root of the repository or run git init") }];
    const { branch, origin, origin_url, registered, initialized } = probe;
    const found: Line[] = [
      { mark: "✓", text: T(`git-репозиторий, ветка ${branch || "—"}`, `git repository, branch ${branch || "—"}`) },
      origin
        ? { mark: "✓", text: T(`origin: ${shortOrigin(origin_url ?? "")} — PR и CI будут видны`, `origin: ${shortOrigin(origin_url ?? "")} — PRs and CI will be visible`) }
        : { mark: "!", text: T("origin не задан — PR и CI не будут видны", "no origin — PRs and CI will not be visible") },
    ];
    if (registered) return [...found, { mark: "✗", text: T("проект уже есть в службе", "the project is already in the service") }];
    found.push({ mark: "✓", text: T("в службе такого проекта ещё нет", "the service does not have this project yet") });
    if (initialized) found.push({ mark: "✓", text: T("aiflow в репозитории уже настроен — его настройки останутся", "aiflow is already set up in the repository — its settings stay") });
    return found;
  });

  async function submit(): Promise<string | void> {
    if (!repository || !ready) return T("Сначала укажите папку с git-репозиторием", "Choose the folder of a git repository first");
    if (!isCount(sessions)) return T("Сессий сразу — целое число, не меньше 1", "Sessions at once is a whole number, at least 1");
    if (!isCount(reviewers)) return T("Ревьюеров сразу — целое число, не меньше 1", "Reviewers at once is a whole number, at least 1");
    const { path, name } = repository;
    const value = JSON.stringify({ path, base, concurrency: sessions, review_concurrency: reviewers, name });
    const { key } = await api.action<ActionResult & { key?: string }>({ action: "add_project", value });
    toast(T(`Проект ${name} добавлен в службу`, `Project ${name} is added to the service`));
    // The selection of a project that the state does not have yet would be dropped.
    if (key) {
      const stop = store.subscribe((state) => {
        if (!findProject(state, key)) return;
        stop();
        ui.select({ project: key });
      });
    }
    void store.load();
  }
</script>

<Dialog title={T("Добавить проект", "Add project")} submit={T("Добавить проект", "Add project")} {ready} form width={560} {onclose} onsubmit={submit}>
  <div class="folder">
    <label for="add-project-folder">{T("Папка с репозиторием", "Repository folder")}</label>
    <div class="line">
      <input id="add-project-folder" bind:value={folder} spellcheck="false" autocomplete="off" placeholder={"C:\\Users\\…\\projects\\webshop"} data-autofocus
        oninput={typed} onblur={check}
        onkeydown={(event) => {
          if (event.key !== "Enter" || event.ctrlKey || event.metaKey) return;
          event.preventDefault();
          void check();
        }} />
      {#if desktop?.pickFolder}<Button onclick={pick}>{T("Выбрать папку…", "Choose folder…")}</Button>{/if}
    </div>
  </div>
  <div class={["checks", ready ? "ok" : !checking && "bad"]} aria-live="polite" hidden={!lines.length}>
    {#each lines as line, index (index)}
      <div class={{ warn: line.mark === "!" }}><span class="mark" aria-hidden="true">{line.mark}</span><span>{line.text}</span></div>
    {/each}
  </div>
  {#if !probe || repository}
    <div class="grid">
      <label for="add-project-name">{T("Имя проекта", "Project name")}</label>
      <label for="add-project-base">{T("Базовая ветка", "Base branch")}</label>
      <input id="add-project-name" value={repository?.name ?? ""} readonly tabindex="-1" />
      <select id="add-project-base" bind:value={base} disabled={!repository}>
        {#each repository?.branches ?? [] as branch (branch)}<option value={branch}>{branch}</option>{/each}
      </select>
    </div>
    <div class="grid">
      <label for="add-project-sessions">{T("Сессий сразу", "Sessions at once")}</label>
      <label for="add-project-reviewers">{T("Ревьюеров сразу", "Reviewers at once")}</label>
      <input id="add-project-sessions" type="number" min="1" step="1" bind:value={sessions} disabled={!repository} />
      <input id="add-project-reviewers" type="number" min="1" step="1" bind:value={reviewers} disabled={!repository} />
    </div>
  {/if}
  <p class="foot">
    {T("То же, что", "The same as")} <code>aiflow up</code>
    {T("в этой папке. Проект появится в панели «Проекты»; задачи можно давать сразу.", "in this folder. The project appears in the “Projects” panel; you can give it tasks at once.")}
  </p>
</Dialog>

<style>
  .folder { display: flex; flex-direction: column; gap: 6px; }
  label { font-size: 13px; font-weight: 600; }
  .line { display: flex; gap: 8px; }
  .line input { flex: 1; min-width: 0; height: 34px; padding: 0 10px; font: 12.5px/1 var(--mono); }
  .checks { display: flex; flex-direction: column; gap: 4px; padding: 10px 12px; border-radius: 8px; font-size: 12.5px; background: var(--surface-2); color: var(--muted); overflow-wrap: anywhere; }
  .checks > div { display: flex; gap: 8px; }
  .ok { background: color-mix(in srgb, var(--hook-ok) 9%, var(--surface)); color: color-mix(in srgb, var(--hook-ok) 70%, var(--ink)); }
  .bad { background: var(--fail-soft); color: var(--fail-text); box-shadow: inset 0 0 0 1px var(--fail-line); }
  .warn { color: var(--w-wait); }
  .mark { width: 14px; flex: none; font-weight: 700; text-align: center; }
  .grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 6px 12px; align-items: end; }
  .grid :is(input, select) { height: 34px; padding: 0 10px; width: 100%; min-width: 0; }
  .grid input[readonly] { background: var(--surface-2); }
  .grid input[type="number"] { font-variant-numeric: tabular-nums; }
  .foot { font-size: 12.5px; color: var(--muted); line-height: 1.45; }
  .foot code { color: var(--ink); }
</style>
