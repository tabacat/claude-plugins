import { T } from "../../../lib/lang.svelte.ts";

/** The roles as the feed signs them. */
export const ROLES: Record<string, () => string> = {
  planner: () => T("Планировщик", "Planner"),
  worker: () => T("Исполнитель", "Worker"),
  reviewer: () => T("Ревьюер", "Reviewer"),
  coordinator: () => T("Координатор", "Coordinator"),
};
