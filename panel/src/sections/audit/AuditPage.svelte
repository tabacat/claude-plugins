<script lang="ts">
  import { untrack } from "svelte";
  import Button from "../../kit/Button.svelte";
  import DataTable from "../../kit/DataTable.svelte";
  import { isSilent } from "../../lib/api.ts";
  import { fullTime } from "../../lib/format.ts";
  import { T } from "../../lib/lang.svelte.ts";
  import { getPanel } from "../../lib/panel.svelte.ts";
  import LoadFailed from "../LoadFailed.svelte";
  import AuditList from "./AuditList.svelte";
  import type { AuditAnswer, AuditRow } from "./types.ts";

  const PAGE = 50;

  const { api, ui } = getPanel();
  let rows = $state.raw<AuditRow[] | null>(null);
  let next = $state.raw<AuditAnswer["next"]>(null);
  let error = $state("");
  /** What "Retry" asks for again. */
  let failed: AuditAnswer["next"] = null;
  let busy = $state(false);
  let asked = 0;

  $effect(() => {
    if (ui.isTabVisible("audit")) untrack(load);
  });

  /** The first page, or the page before the row `before`. */
  async function load(before: AuditAnswer["next"] = null): Promise<void> {
    const request = ++asked;
    busy = true;
    try {
      const answer = await api.get<AuditAnswer>(`/api/audit?limit=${PAGE}${before == null ? "" : `&before=${encodeURIComponent(before)}`}`);
      if (request !== asked) return;
      rows = before == null ? answer.rows ?? [] : [...(rows ?? []), ...(answer.rows ?? [])];
      next = answer.next ?? null;
      error = "";
    } catch (failure) {
      if (request !== asked || isSilent(failure)) return;
      error = (failure as Error).message;
      failed = before;
    } finally {
      if (request === asked) busy = false;
    }
  }

  const details = ({ details }: AuditRow): string => (details == null ? "" : typeof details === "string" ? details : JSON.stringify(details));
  const columns = $derived([T("Когда", "When"), T("Кто", "Who"), "IP", T("Действие", "Action"), T("Подробности", "Details")].map((label) => ({ label })));
</script>

<section aria-labelledby="audit-title">
  <h2 id="audit-title">{T("Журнал действий", "Audit log")}</h2>
  {#if rows?.length && ui.phone}
    <AuditList {rows} {details} />
  {:else if rows?.length}
    <DataTable {columns} left="all">
      {#each rows as row, index (index)}
        <tr>
          <td>{fullTime(row.at) || row.at}</td>
          <td>{row.actor}</td>
          <td class="mono">{row.ip}</td>
          <td>{row.action}</td>
          <td class="mono">{details(row)}</td>
        </tr>
      {/each}
    </DataTable>
  {:else if rows && !error}
    <p>{T("Записей нет", "No entries")}</p>
  {:else if !error}
    <p role="status">{T("Загрузка…", "Loading…")}</p>
  {/if}
  {#if error}
    <LoadFailed message={error} onretry={() => load(failed)} />
  {:else if next != null}
    <Button class="more" disabled={busy} onclick={() => load(next)}>{T("Ещё", "More")}</Button>
  {/if}
</section>

<style>
  h2 { font-size: 15px; font-weight: 650; margin: 0 0 10px; }
  p { color: var(--muted); }
  .mono { font-family: var(--mono); font-size: 12.5px; overflow-wrap: anywhere; }
  section :global(.more) { margin-top: 12px; }
  /* The header of the phone has the title. */
  :global([data-phone]) h2 { display: none; }
  :global([data-phone]) section :global(.more) { width: 100%; min-height: 44px !important; }
</style>
