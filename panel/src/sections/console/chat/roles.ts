import { T } from "../../../lib/lang.svelte.ts";

/** The roles as the feed signs them. */
export const ROLES: Record<string, () => string> = {
  planner: () => T("Планировщик", "Planner"),
  designer: () => T("Дизайнер", "Designer"),
  worker: () => T("Исполнитель", "Worker"),
  reviewer: () => T("Ревьюер", "Reviewer"),
  coordinator: () => T("Координатор", "Coordinator"),
};

/**
 * Who a message that the user has not typed here is from. The queue delivers the tasks and the amendments of the coordinator
 * and its own messages alike, and the event does not tell them apart. The coordinator and the reviewer hear only the queue.
 */
export const senderOf = (role: string): string =>
  role === "coordinator" || role === "reviewer" ? T("Очередь aiflow", "The aiflow queue") : T("Координатор · очередь aiflow", "Coordinator · the aiflow queue");
