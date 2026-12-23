// Folders outside of the repository that the sessions of a project may use.
import { clock, finite } from "../../lib/format.ts";
import { locale, pl, plRu, T } from "../../lib/lang.svelte.ts";
import type { ProjectFolder } from "../../lib/types.ts";
import type { Folder, FolderRole } from "./types.ts";

export const ROLES: FolderRole[] = ["planner", "designer", "worker", "reviewer"];

export const roleName = (role: FolderRole): string =>
  ({ planner: T("планировщик", "planner"), designer: T("дизайнер", "designer"), worker: T("исполнитель", "worker"), reviewer: T("ревьюер", "reviewer") })[role];

export const newFolder = (): Folder => ({ path: "", label: "", description: "", access: "read", roles: [...ROLES] });

/** The keys and the roles in the order of the service: a change that was taken back is then no change. */
export function canonical(folder: Partial<Folder>): Folder {
  const text = (value: unknown) => String(value ?? "").trim();
  return {
    path: text(folder.path),
    label: text(folder.label),
    description: text(folder.description),
    access: folder.access === "write" ? "write" : "read",
    roles: ROLES.filter((role) => folder.roles?.includes(role)),
  };
}

/** One folder can be written in more than one way. */
export const samePath = (a: string | undefined, b: string): boolean => {
  const plain = (path = "") => path.trim().replace(/[\\/]+$/, "").toLowerCase();
  return plain(a) !== "" && plain(a) === plain(b);
};

/** Why the form cannot be accepted yet. `others` are the other attached folders. */
export function problem(folder: Folder, others: Folder[]): string {
  if (!folder.path.trim()) return T("Укажите путь", "Enter a path");
  if (!folder.label.trim()) return T("Дайте папке метку", "Give the folder a label");
  if (others.some((other) => samePath(other.path, folder.path))) return T("Эта папка уже подключена", "This folder is already attached");
  if (!folder.roles.length) return T("Выберите, кто получает папку", "Choose who receives the folder");
  return "";
}

/** How the task of a session names the folder. The service writes it in English. */
export function preview({ path, label, description, access }: Folder): string {
  const about = description.trim();
  return "Folders attached to the project, outside the working copy — read them when relevant:\n"
    + `- ${label.trim() || "<label>"} — ${path.trim() || "<path>"} (${access === "write" ? "read and write" : "read-only"})${about && ": " + about}`;
}

export const lastPart = (path: string): string => path.replace(/[\\/]+$/, "").split(/[\\/]/).pop() ?? "";

/** What is on the disk; `disk` is absent until the path is saved. */
export function diskStatus(disk: ProjectFolder | undefined): { kind: "found" | "missing" | "unknown"; text: string } {
  if (!disk) return { kind: "unknown", text: T("Проверится после сохранения", "Will be checked after saving") };
  if (disk.status === "missing") return { kind: "missing", text: T("Не найдена на этом компьютере — задачи идут без неё", "Not found on this computer — tasks go without it") };
  const count = finite(disk.files);
  const files = disk.files_capped ? T("10 000+ файлов", "10,000+ files")
    : `${count.toLocaleString(locale())} ${T(plRu(count, "файл", "файла", "файлов"), pl(count, "file", "files"))}`;
  const at = clock(disk.modified ?? "");
  const day = at && new Date(disk.modified!).toLocaleDateString(locale(), { day: "numeric", month: "short" }).replace(/\.$/, "");
  return { kind: "found", text: [T("Найдена", "Found"), files, at && T("изменена ", "modified ") + day + T(" в ", " at ") + at].filter(Boolean).join(" · ") };
}
