<script lang="ts">
  import { onMount } from "svelte";
  import Button from "../../../kit/Button.svelte";
  import Choices from "../../../kit/Choices.svelte";
  import Icon from "../../../kit/Icon.svelte";
  import ListBox, { type ListOption } from "../../../kit/ListBox.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { kilo } from "./context.ts";

  /** The model and the effort of this chat only. The project settings stay as they are. */
  interface Props {
    /** The name of the CLI of the session; empty: not known before the lists come. */
    tool: string;
    /** In force now; an empty string is the default of the CLI. */
    model: string;
    effort: string;
    /** Null: the lists are not here yet. An empty list: the CLI does not list its models, so the user types one. */
    models: ListOption[] | null;
    /** Null: the CLI has no effort setting. */
    efforts: string[] | null;
    /** Why there are no lists. */
    error?: string;
    /** The size of the context, which the next turn reads again; null: not known. */
    tokens: number | null;
    /** A turn runs or a question waits: the model changes only between turns. */
    busy?: boolean;
    saving?: boolean;
    /** The button in the footer that opens the window: a press on it is not a press outside. */
    button?: HTMLButtonElement | undefined;
    onapply: (model: string, effort: string) => void;
    onretry: () => void;
    /** `back`: the focus returns to the button. */
    onclose: (back: boolean) => void;
  }
  let { tool, model, effort, models, efforts, error = "", tokens, busy = false, saving = false, button, onapply, onretry, onclose }: Props = $props();
  const FEW = 8;

  let box: HTMLElement;
  let cross = $state<HTMLButtonElement>();
  let pickedModel = $state<string | null>(null);
  let pickedEffort = $state<string | null>(null);

  const nextModel = $derived((pickedModel ?? model).trim());
  // Without the setting the CLI refuses an effort that the session still has: only its default can be sent.
  const nextEffort = $derived(efforts ? (pickedEffort ?? effort) : "");
  const changed = $derived(nextModel !== model || nextEffort !== effort);
  const options = $derived([
    { value: "", label: T("по умолчанию", "default") },
    // The session can have a model that is not in the list.
    ...(model && !models?.some(({ value }) => value === model) ? [{ value: model, label: model }] : []),
    ...(models ?? []),
  ]);
  const size = $derived(tokens ? ` (${kilo(tokens)} ${T("токенов", "tokens")})` : "");
  const modelTitle = $derived(T("Модель", "Model"));

  onMount(() => cross?.focus({ preventScroll: true }));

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

<div class="window" role="dialog" aria-label={T("Модель этого чата", "The model of this chat")} tabindex="-1" bind:this={box}>
  <div class="head">
    <span>{T("Модель этого чата", "The model of this chat")}</span>
    <Button variant="icon" bind:element={cross} aria-label={T("Закрыть", "Close")} title={T("Закрыть", "Close")} onclick={() => onclose(true)}><Icon name="close" size={12} /></Button>
  </div>
  <p class="note">{tool ? `${tool}. ` : ""}{T("Настройки проекта не меняются.", "The project settings do not change.")}</p>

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
      {#if !models.length}
        <input type="text" value={pickedModel ?? model} placeholder={T("по умолчанию", "default")} maxlength="200" spellcheck="false" autocomplete="off" aria-label={modelTitle}
          oninput={(event) => (pickedModel = event.currentTarget.value)} />
      {:else if options.length > FEW}
        <ListBox up mono label={modelTitle} {options} value={nextModel} search={T("Найти модель", "Find a model")}
          empty={(query) => T(`Нет моделей по запросу «${query}»`, `No models match “${query}”`)} onchange={(value) => (pickedModel = value)} />
      {:else}
        <Choices label={modelTitle} {options} value={nextModel} onchange={(value) => (pickedModel = value)} />
      {/if}
    </div>
    <div class="part">
      <span class="name">effort</span>
      {#if efforts}
        <Choices label="effort" options={["", ...efforts].map((value) => ({ value, label: value || T("по умолчанию", "default") }))} value={nextEffort}
          onchange={(value) => (pickedEffort = value)} />
      {:else}
        <span class="note">{T(`у ${tool} не настраивается`, `${tool} has no such setting`)}</span>
      {/if}
    </div>
    {#if busy}
      <p class="notice" role="status">
        {T("Агент сейчас работает. Дождитесь конца хода или остановите его, тогда модель можно будет сменить.",
          "The agent is working now. Wait for the end of the turn or stop it, then you can change the model.")}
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
  .part { display: flex; flex-direction: column; align-items: flex-start; gap: 6px; margin-top: 14px; }
  .name { font-size: 12.5px; color: var(--muted); }
  input { width: 100%; height: 32px; padding: 0 10px; font-family: var(--mono); font-size: 12.5px; }
  .loading { margin-top: 14px; color: var(--muted); }
  .error { display: flex; align-items: center; justify-content: space-between; gap: 12px; margin-top: 14px; color: var(--st-warn); font-size: 12.5px; line-height: 1.45; }
  .notice { margin-top: 14px; padding: 8px 12px; border-radius: 8px; background: var(--wait-soft); color: var(--wait-text); font-size: 12.5px; line-height: 1.45; }
  b { font-weight: 600; }
  .actions { display: flex; justify-content: flex-end; gap: 8px; margin-top: 14px; }
</style>
