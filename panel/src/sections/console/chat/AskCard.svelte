<script lang="ts">
  import Button from "../../../kit/Button.svelte";
  import { T } from "../../../lib/lang.svelte.ts";
  import { answersByQuestion, answerText, isReady, PERMISSIONS, questionsOf, stepOf } from "./answers.ts";
  import type { Chat } from "./chat.svelte.ts";
  import Field from "./Field.svelte";
  import type { AnswerEvent, AskEvent } from "./types.ts";

  /** A question of the session: open while the session waits for it, then with the answer. `past`: of an earlier session, it takes none. */
  let { chat, ask, answer, past = false }: { chat: Chat; ask: AskEvent; answer: AnswerEvent | undefined; past?: boolean | undefined } = $props();
  const uid = $props.id();
  const questions = $derived(questionsOf(ask));
  const answers = $derived(answer && answersByQuestion(ask, answer));
  const waits = $derived(!past && !answer && chat.pending?.id === ask.id);
  const dropped = $derived(past && !answer ? true : chat.isDropped(ask, answer));
  const draft = $derived(chat.draftOf(ask));
  const step = $derived(stepOf(ask, draft));
  const question = $derived(questions[step]!);
  const ready = $derived(isReady(draft, step));
  const options = $derived(ask.ask_kind === "permission" ? PERMISSIONS.map(({ reply, label }) => ({ value: reply, label: label(), about: "" }))
    : (question.options ?? []).map((option, i) => ({ value: option, label: option, about: question.descriptions?.[i] ?? "" })));

  /** The next part, and after the last one the answer goes. */
  function goOn() {
    if (!ready) return;
    if (step < questions.length - 1) chat.move(ask, 1);
    else if (!chat.sending) void chat.answer(ask);
  }
  function keydown(event: KeyboardEvent) {
    if (event.key !== "Enter" || event.shiftKey || event.isComposing) return;
    event.preventDefault();
    if (!event.repeat) goOn(); // a held key does not run through the parts
  }
</script>

{#snippet given(text: string | undefined)}<div class="answer">{T("Ответ: ", "Answer: ")}{text || "—"}</div>{/snippet}

<div class={["card", { done: !waits }]}>
  <div class="mark">{T("Сессия спрашивает", "The session asks")}</div>
  {#if !waits || chat.readOnly}
    {#each questions as one, i (i)}
      <div class="part">
        <div class="question">{one.text || one.header}</div>
        {#if answers && !dropped}{@render given(answers[i])}{/if}
      </div>
    {/each}
    {#if dropped}<div class="answer">{T("Осталось без ответа", "Not answered")}</div>
    {:else if answer && !answers}{@render given(answerText(answer))}{/if}
  {:else}
    {#if questions.length > 1}
      <div class="step">{T(`${step + 1} из ${questions.length}`, `${step + 1} of ${questions.length}`)}{question.header ? ` · ${question.header}` : ""}</div>
    {/if}
    <div class="question" id="{uid}-q">{question.text || question.header}</div>
    <div class="options" role="group" aria-labelledby="{uid}-q">
      {#each options as { value, label, about } (`${step}:${value}`)}
        <label class={{ explained: about }}>
          <input type={question.multiple ? "checkbox" : "radio"} name="{uid}-{step}" checked={draft.picked[step]?.includes(value) ?? false}
            onchange={(event) => chat.pick(ask, value, event.currentTarget.checked)} />
          <span>{label}{#if about}<span class="about">{about}</span>{/if}</span>
        </label>
      {/each}
      {#if question.custom}
        <div class="own">
          <Field placeholder={T("Свой вариант", "Your own answer")} aria-label={T("Свой вариант", "Your own answer")}
            bind:value={() => draft.own[step] ?? "", (text) => chat.writeOwn(ask, text)} onkeydown={keydown} />
        </div>
      {/if}
    </div>
    <div class="buttons">
      {#if step > 0}<Button size="s" onclick={() => chat.move(ask, -1)}>{T("Назад", "Back")}</Button>{/if}
      {#if step === questions.length - 1}
        <Button size="s" disabled={!ready || chat.sending} onclick={goOn}>{T("Ответить", "Answer")}</Button>
      {:else}
        <Button size="s" disabled={!ready} onclick={goOn}>{T("Далее", "Next")}</Button>
      {/if}
    </div>
  {/if}
</div>

<style>
  .card {
    flex: none; margin-left: 30px; background: var(--surface); border-radius: 10px; box-shadow: 0 0 0 1.5px var(--wait-ring); padding: 10px 12px; display: flex;
    flex-direction: column; gap: 8px;
  }
  .done { box-shadow: 0 0 0 1px var(--line-strong); }
  .mark { align-self: flex-start; background: var(--wait-fill); color: var(--wait-text); border-radius: 4px; padding: 1px 6px; font-size: 11.5px; font-weight: 600; }
  .done .mark { background: var(--surface-2); color: var(--muted); }
  .step { font-size: 11.5px; color: var(--muted); }
  .part { display: flex; flex-direction: column; gap: 2px; }
  .question { font-weight: 600; }
  .options { display: flex; flex-direction: column; gap: 4px; }
  label { display: flex; align-items: center; gap: 8px; font-size: 13px; cursor: pointer; }
  .explained { align-items: flex-start; padding: 2px 0; }
  .explained input { flex: none; margin-top: 3px; }
  .about { display: block; color: var(--muted); font-size: 12.5px; }
  .own { padding: 4px 2px; border: 1px solid var(--line-strong); border-radius: 6px; font-size: 13px; line-height: 20px; }
  .own:focus-within { border-color: var(--run); outline: 2px solid var(--run); outline-offset: -1px; }
  .buttons { display: flex; justify-content: flex-end; gap: 6px; }
  .answer { color: var(--ink-2); }
</style>
