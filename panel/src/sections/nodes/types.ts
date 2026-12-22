/** GET /api/nodes: the computers that report to this server. */
export interface NodesAnswer {
  nodes: ServerNode[];
}

export interface ServerNode {
  id: string;
  /** Of the key of the computer: the owner compares it before the approval. */
  fingerprint: string;
  name: string | null;
  status: "pending" | "approved" | "revoked" | (string & {});
  created_at: string;
  approved_at?: string | null;
  approved_by?: string | null;
  last_seen?: string | null;
  online: boolean;
  plugin_version?: string | null;
}
