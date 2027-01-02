<script lang="ts">
  import Button from "../../kit/Button.svelte";
  import Field from "../../kit/Field.svelte";
  import { T } from "../../lib/lang.svelte.ts";

  /** The address of a Takt server and its one-time code: they connect this computer. */
  interface Props {
    address?: string;
    code?: string;
    joining?: boolean;
    /** Why the last try failed. */
    error?: string;
    /** The computer was connected before the servers had codes: it needs one now. */
    again?: boolean;
    onjoin: () => void;
  }
  let { address = $bindable(""), code = $bindable(""), joining = false, error = "", again = false, onjoin }: Props = $props();

  function submit(event: SubmitEvent): void {
    event.preventDefault();
    if (!joining && address.trim() && code.trim()) onjoin();
  }
</script>

{#if again}
  <p class="again">{T("Подключите компьютер заново: теперь он проверяет сервер по коду.", "Connect the computer again: it now checks the server with a code.")}</p>
{/if}
<form autocomplete="off" onsubmit={submit}>
  <label class="address"><span>{T("Адрес сервера", "Server address")}</span><Field type="url" placeholder="https://takt.example.com" spellcheck="false" bind:value={address} /></label>
  <label class="code"><span>{T("Код с сервера", "Code from the server")}</span><Field mono placeholder="XXXX-XXXX-XXXX-XXXX" spellcheck="false" autocapitalize="characters" bind:value={code} /></label>
  <Button type="submit" variant="primary" disabled={joining || !address.trim() || !code.trim()}>{joining ? T("Подключаю…", "Connecting…") : T("Подключить", "Connect")}</Button>
</form>
{#if error}<p class="error" role="alert">{error}</p>{/if}
<p class="hint">{T("Код на сервере: «Ноды» → «Подключить компьютер».", "Server code: Nodes → “Connect a computer”.")}</p>

<style>
  form { display: flex; align-items: flex-end; flex-wrap: wrap; gap: 10px; }
  label { display: flex; flex-direction: column; gap: 5px; font-size: 12.5px; color: var(--muted); min-width: 0; }
  .address { flex: 1 1 240px; max-width: 420px; }
  .code { flex: 0 1 210px; }
  p { margin: 0; font-size: 12.5px; }
  .hint { color: var(--muted); }
  .error { color: var(--w-fail); }
  .again { font-size: 13.5px; color: var(--ink); }
</style>
