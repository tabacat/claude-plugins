<script lang="ts">
  import { toastError } from "../../kit/toast.svelte.ts";

  /** A whole number that is saved on `change`. Until then the field keeps its own text, whatever comes from outside. */
  interface Props {
    id: string;
    value: number | undefined;
    min: number;
    max: number;
    /** Said when the text is not such a number. */
    refusal: string;
    disabled: boolean;
    onchange: (value: number) => void;
  }
  let { id, value, min, max, refusal, disabled, onchange }: Props = $props();
  let text = $state<string | null>(null);

  function change({ currentTarget: { value: typed } }: { currentTarget: HTMLInputElement }): void {
    text = null;
    const number = Number(typed);
    if (typed.trim() === "" || !Number.isInteger(number) || number < min || number > max) toastError(refusal);
    else if (number !== value) onchange(number);
  }
</script>

<input {id} type="number" {min} max={max === Infinity ? undefined : max} step="1" {disabled} value={text ?? String(value ?? "")}
  oninput={(event) => (text = event.currentTarget.value)} onchange={change} onblur={() => (text = null)} />

<style>
  input { height: 34px; width: 110px; padding: 0 10px; font-variant-numeric: tabular-nums; }
</style>
