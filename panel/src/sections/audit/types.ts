/** GET /api/audit?limit=&before=: the newest actions first. `next` is `before` of the next page. */
export interface AuditAnswer {
  rows: AuditRow[];
  next?: number | string | null;
}

export interface AuditRow {
  at: string;
  actor: string;
  ip: string;
  action: string;
  details?: unknown;
}
