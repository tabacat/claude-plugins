<script module lang="ts">
  import { defineMeta } from "@storybook/svelte-vite";
  import type { ComponentProps } from "svelte";
  import OwnMessage from "../chat/OwnMessage.svelte";
  import WorkRow from "../chat/WorkRow.svelte";

  type Args = ComponentProps<typeof OwnMessage>;
  const TEXT = "Добавь в отчёт колонку с датой оплаты";
  const FULL = "Добавь в отчёт колонку с датой оплаты и отсортируй по ней, новые сверху.";
  const LONG = Array.from({ length: 14 }, (_, i) => `${i + 1}. Проверь строку отчёта номер ${i + 1}`).join("\n");

  const QUOTE = `> Колонка с датой оплаты добавлена, отчёт отсортирован по ней: новые строки стоят сверху, строки без даты — в конце.\n> Проверил на \`report.csv\`.\n\nСтроки без даты убери совсем.`;

  const { Story } = defineMeta({ title: "Console/Edit a message", component: OwnMessage, parameters: { layout: "fullscreen" }, args: { text: TEXT } });
</script>

<script lang="ts">
  let opened = $state(false);
  /** The story in which the buttons work. */
  let sent = $state(TEXT);
  let draft = $state<string | null>(null);
  let changed = $state(false);
</script>

{#snippet stopped()}<div class="pill"><span>Ход остановлен</span></div>{/snippet}
{#snippet stage(args: Args, after = true)}
  <div class="column"><OwnMessage {...args} />{#if after}{@render stopped()}{/if}</div>
{/snippet}

<Story name="With a quote" args={{ text: QUOTE }}>{#snippet template(args)}{@render stage(args as Args, false)}{/snippet}</Story>
<Story name="Answer stopped" args={{ edit: "rewind" }}>{#snippet template(args)}{@render stage(args as Args)}{/snippet}</Story>
<Story name="Editing" args={{ edit: "rewind", draft: FULL }}>{#snippet template(args)}{@render stage(args as Args)}{/snippet}</Story>
<Story name="Editing, the agent remembers" args={{ edit: "correction", draft: FULL }}>{#snippet template(args)}{@render stage(args as Args)}{/snippet}</Story>
<Story name="Editing a long text" args={{ edit: "rewind", draft: LONG }}>{#snippet template(args)}{@render stage(args as Args)}{/snippet}</Story>
<Story name="Nothing to send" args={{ edit: "rewind", draft: "" }}>{#snippet template(args)}{@render stage(args as Args)}{/snippet}</Story>
<Story name="Sending" args={{ edit: "rewind", draft: FULL, saving: true }}>{#snippet template(args)}{@render stage(args as Args)}{/snippet}</Story>
<Story name="Correction sent" args={{ text: FULL, replaces: "correction" }}>{#snippet template(args)}{@render stage(args as Args, false)}{/snippet}</Story>
<Story name="Edited, the earlier version folded">
  {#snippet template()}
    <div class="column">
      <WorkRow open={opened} ruled ontoggle={() => (opened = !opened)}><span>Прежний вариант сообщения</span></WorkRow>
      {#if opened}<div class="old"><OwnMessage text={TEXT} />{@render stopped()}</div>{/if}
      <OwnMessage text={FULL} replaces="rewind" />
    </div>
  {/snippet}
</Story>
<Story name="Try it">
  {#snippet template()}
    <div class="column">
      <OwnMessage text={sent} edit={changed ? undefined : "rewind"} replaces={changed ? "rewind" : undefined} bind:draft onedit={() => (draft = sent)}
        oncancel={() => (draft = null)} onsave={() => {
          sent = draft!;
          draft = null;
          changed = true;
        }} />
      {#if !changed}{@render stopped()}{/if}
    </div>
  {/snippet}
</Story>

<style>
  .column {
    display: flex; flex-direction: column; gap: 10px; box-sizing: border-box; width: 760px; max-width: 100%; min-height: 320px; padding: 16px 18px;
    background: var(--surface); box-shadow: 0 0 0 1px var(--line); font-size: 13.5px; line-height: 1.55;
  }
  .old { display: flex; flex-direction: column; gap: 10px; margin-left: 20px; }
  .pill { display: flex; justify-content: center; }
  .pill span { background: var(--surface-2); color: var(--ink-2); border-radius: 999px; padding: 3px 12px; font-size: 12px; }
</style>
