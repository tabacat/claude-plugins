<script lang="ts">
  import { onMount } from "svelte";
  import { back } from "../../../kit/back.ts";
  import Button from "../../../kit/Button.svelte";
  import Icon from "../../../kit/Icon.svelte";
  import ListBox, { type ListOption } from "../../../kit/ListBox.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { kilo } from "./context.ts";

  /** The CLI, the model and the effort of this chat only. The project settings stay as they are. */
  interface Props {
    /** The connected CLIs that can take the chat, its own one too. Null: not here yet. */
    tools: ListOption[] | null;
    /** The CLI of the session. */
    tool: string;
    /** The CLI that the user has picked: `models`, `efforts` and `error` are of this one. */
    picked: string;
    /** In force now; an empty string is the default of the CLI. */
    model: string;
    effort: string;
    /** Null: the lists are not here yet. An empty list: the CLI does not list its models, so the user types one. */
    models: ListOption[] | null;
    /** Model format metadata (`"alias"`, `"provider/model"`, or null). */
    modelFormat?: string | null;
    /** Null: the CLI has no effort setting. */
    efforts: string[] | null;
    /** Why there are no lists. */
    error?: string;
    /** The size of the context, which the next turn reads again; null: not known. */
    tokens: number | null;
    /** A turn runs or a compaction is in progress: the model changes only when the agent is not actively working. */
    busy?: boolean;
    saving?: boolean;
    /** The button in the footer that opens the window: a press on it is not a press outside. */
    button?: HTMLButtonElement | undefined;
    onpick: (tool: string) => void;
    onapply: (model: string, effort: string) => void;
    onretry: () => void;
    /** `back`: the focus returns to the button. */
    onclose: (back: boolean) => void;
  }
  let { tools, tool, picked, model, effort, models, modelFormat = null, efforts, error = "", tokens, busy = false, saving = false, button, onpick, onapply, onretry, onclose }: Props = $props();
  const FEW = 8;

  let box: HTMLElement;
  let cross = $state<HTMLButtonElement>();
  let pickedModel = $state<string | null>(null);
  let pickedEffort = $state<string | null>(null);

  /** Another CLI cannot go on with the session: the chat moves to a new one. */
  const moves = $derived(picked !== tool);
  const nowModel = $derived(moves ? "" : model);
  const nextModel = $derived((pickedModel ?? nowModel).trim());
  // Without the setting the CLI refuses an effort that the session still has: only its default can be sent.
  const nextEffort = $derived(efforts ? (pickedEffort ?? (moves ? "" : effort)) : "");
  const changed = $derived(moves || nextModel !== model || nextEffort !== effort);
  const options = $derived([
    { value: "", label: T("по умолчанию", "default") },
    // The session can have a model that is not in the list.
    ...(nowModel && !models?.some(({ value }) => value === nowModel) ? [{ value: nowModel, label: nowModel }] : []),
    ...(models ?? []),
  ]);
  const name = $derived(tools?.find(({ value }) => value === picked)?.label ?? picked);
  const size = $derived(tokens ? ` (${kilo(tokens)} ${T("токенов", "tokens")})` : "");
  const toolTitle = $derived(T("Харнесс", "Harness"));
  const modelTitle = $derived(T("Модель", "Model"));

  onMount(() => cross?.focus({ preventScroll: true }));

  function pickTool(next: string) {
    pickedModel = null;
    pickedEffort = null;
    onpick(next);
  }
  function outside(event: Event) {
    const target = event.target as Node;
    if (!box.contains(target) && !button?.contains(target)) onclose(false);
  }
  function keydown(event: KeyboardEvent) {
    // An open list closes first.
    if (event.key !== "Escape" || box.querySelector('[aria-haspopup="listbox"][aria-expanded="true"]')) return;
    event.preventDefault();
    event.stopPropagation();
    onclose(true);
  }
</script>

<svelte:document onpointerdowncapture={outside} onkeydowncapture={keydown} />

<div class="window" role="dialog" aria-label={T("Модель этого чата", "The model of this chat")} tabindex="-1" bind:this={box} {@attach back(() => onclose(true))}>
  <div class="head">
    <span>{T("Модель этого чата", "The model of this chat")}</span>
    <Button variant="icon" bind:element={cross} aria-label={T("Закрыть", "Close")} title={T("Закрыть", "Close")} onclick={() => onclose(true)}><Icon name="close" size={12} /></Button>
  </div>
  <p class="note">{T("Настройки проекта не меняются.", "The project settings do not change.")}</p>

  {#if tools}
    <div class="part">
      <span class="name">{toolTitle}</span>
      <ListBox up fill label={toolTitle} options={tools} value={picked} onchange={pickTool}
        note={T("Другие подключаются в настройках Takt → «Инструменты»", "Connect others in Takt settings → “Tools”")} />
    </div>
  {/if}
  {#if error}
    <div class="error" role="alert">
      <span>{T("Список моделей не загружен: ", "The list of models was not loaded: ")}{error}</span>
      <Button size="s" onclick={onretry}>{T("Повторить", "Try again")}</Button>
    </div>
  {:else if !models}
    <p class="loading" role="status">{T("Загружаю список моделей…", "Loading the list of models…")}</p>
  {:else}
    <div class="part">
      <span class="name">{modelTitle}</span>
      {#if models.length}
        <!-- Another CLI has another list. -->
        {#key picked}
          <ListBox up fill mono={modelFormat !== "alias"} label={modelTitle} {options} value={nextModel} search={models.length > FEW ? T("Найти модель", "Find a model") : undefined}
            empty={(query) => T(`Нет моделей по запросу «${query}»`, `No models match “${query}”`)} onchange={(value) => (pickedModel = value)} />
        {/key}
      {:else}
        <input type="text" value={pickedModel ?? nowModel} placeholder={T("по умолчанию", "default")} maxlength="200" spellcheck="false" autocomplete="off" aria-label={modelTitle}
          oninput={(event) => (pickedModel = event.currentTarget.value)} />
      {/if}
    </div>
    <div class="part">
      <span class="name">Effort</span>
      {#if efforts}
        <ListBox up fill label="Effort" options={["", ...efforts].map((value) => ({ value, label: value || T("по умолчанию", "default") }))} value={nextEffort}
          onchange={(value) => (pickedEffort = value)} />
      {:else}
        <span class="note">{T(`у ${name} не настраивается`, `${name} has no such setting`)}</span>
      {/if}
    </div>
    {#if busy}
      <p class="notice" role="status">
        {T("Агент сейчас работает. Дождитесь конца хода или остановите его, тогда модель можно будет сменить.",
          "The agent is working now. Wait for the end of the turn or stop it, then you can change the model.")}
      </p>
    {:else if moves}
      <p class="notice" role="status">
        <b>{T(`Чат продолжится в новой сессии ${name}.`, `The chat goes on in a new session of ${name}.`)}</b>
        {T("Она прочтёт переписку этого чата текстом, но без вывода команд и содержимого файлов. Нынешняя сессия остановится.",
          "It reads the messages of this chat as text, without the output of commands and the contents of files. The current session stops.")}
      </p>
    {:else if changed}
      <p class="notice" role="status">
        <b>{T("Кэш контекста будет потерян.", "The cache of the context will be lost.")}</b>
        {T(`Переписка сохранится, но следующий ход заново прочтёт её целиком${size}, по полной цене.`,
          `The conversation stays, but the next turn reads all of it${size} again, at the full price.`)}
      </p>
    {/if}
    <div class="actions">
      <Button size="s" variant="quiet" onclick={() => onclose(true)}>{T("Отмена", "Cancel")}</Button>
      <Button size="s" variant="primary" disabled={!changed || busy || saving} onclick={() => onapply(nextModel, nextEffort)}>
        {saving ? T("Меняю…", "Changing…") : T("Сменить", "Change")}
      </Button>
    </div>
  {/if}
</div>

<style>
  .window {
    position: absolute; z-index: 30; left: 12px; bottom: 34px; width: 420px; max-width: calc(100% - 24px); background: var(--surface); color: var(--ink);
    border-radius: 12px; box-shadow: var(--sh-pop); padding: 14px 16px; font-size: 13.5px; outline: 0;
  }
  .head { display: flex; align-items: center; justify-content: space-between; font-size: 15px; font-weight: 650; }
  p { margin: 0; }
  .note { font-size: 12.5px; line-height: 1.45; color: var(--muted); }
  .part { display: flex; align-items: center; gap: 8px; min-height: 32px; margin-top: 8px; }
  .note + .part { margin-top: 14px; }
  .name { flex: none; width: 72px; font-size: 12.5px; color: var(--muted); }
  input { flex: 1; min-width: 0; height: 32px; padding: 0 10px; font-family: var(--mono); font-size: 12.5px; }
  .loading { margin-top: 14px; color: var(--muted); }
  .error { display: flex; align-items: center; justify-content: space-between; gap: 12px; margin-top: 14px; color: var(--st-warn); font-size: 12.5px; line-height: 1.45; }
  .notice { margin-top: 14px; padding: 8px 12px; border-radius: 8px; background: var(--wait-soft); color: var(--wait-text); font-size: 12.5px; line-height: 1.45; }
  b { font-weight: 600; }
  .actions { display: flex; justify-content: flex-end; gap: 8px; margin-top: 14px; }
  :global([data-phone]) .window { left: 8px; right: 8px; bottom: 8px; width: auto; max-width: 480px; max-height: calc(100% - 16px); overflow-y: auto; }
  :global([data-phone]) .part { flex-wrap: wrap; row-gap: 2px; }
  :global([data-phone]) .name { width: 100%; }
  :global([data-phone]) .error { flex-wrap: wrap; overflow-wrap: anywhere; }
</style>
