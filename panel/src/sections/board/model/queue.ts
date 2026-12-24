// What the header of a project says about its queue: one chip, the warnings, and what the user can do.
import { time } from "../../../lib/format.ts";
import { T } from "../../../lib/lang.svelte.ts";
import { isEnded } from "../../../lib/tasks.ts";
import type { Paused, Project, ReviewHold } from "../../../lib/types.ts";
import { capital } from "./look.ts";

export interface QueueView {
  chip: { kind: "queue-on" | "queue-paused" | "queue-none"; text: string; tip?: string; link?: { url: string; text: string } };
  alerts: { tone: "fail" | "wait"; text: string }[];
  paused: boolean;
  /** The pause has only reasons that "resume" does not lift: they go away by themselves. The text says what lifts them. */
  stuck: string | null;
  /** The build of the base branch is red: the user can add a fix task or go on over it. */
  red: { canFix: boolean } | null;
}

const isWeb = (url: string | null | undefined): url is string => /^https?:\/\//.test(url ?? "");

function reasonName(reason: string): string {
  const names: Record<string, string> = {
    manual: T("вручную", "manual"),
    rate_limit: T("лимит использования", "usage limit"),
    trust: T("нет доверия к папке", "folder not trusted"),
    base_missing: T("нет базовой ветки", "no base branch"),
  };
  return names[reason] ?? reason;
}

const reasonsOf = (paused: Paused): string[] => paused.reasons ?? (paused.reason ? [paused.reason] : []);

function pausedChip(paused: Paused, keptText: string): QueueView["chip"] {
  const until = paused.until ? T(", до ", ", until ") + time(paused.until) : "";
  return { kind: "queue-paused", text: `${T("Очередь на паузе", "Queue paused")}: ${reasonsOf(paused).map(reasonName).join(", ")}${until}`, ...(keptText && { tip: keptText }) };
}

function holdChip(project: Project, hold: ReviewHold): QueueView["chip"] {
  const wait = T("Ревью и мерж ждут: ", "Review and merge wait: ");
  // The server names each cause that is not a red branch (runners offline, a GitHub outage): there is no failed build then.
  if (hold.title) return { kind: "queue-paused", text: wait + hold.title, tip: hold.lifts };
  // An old record has no address of the build: then the builds of the branch.
  const url = isWeb(hold.url) ? hold.url : isWeb(project.repo_url) ? `${project.repo_url}/actions?query=${encodeURIComponent("branch:" + project.base)}` : "";
  return {
    kind: "queue-paused",
    text: wait + (hold.rerun ? T(`перезапуск сборки ${project.base}`, `rerun of the ${project.base} build`) : T(`ветка ${project.base} красная`, `${project.base} is red`)),
    tip: hold.lifts,
    ...(url && { link: { url, text: hold.rerun ? T("сборка", "build") : T("упавшая сборка", "failed build") } }),
  };
}

function runningChip(project: Project): QueueView["chip"] {
  const open = (project.tasks ?? []).filter((task) => !isEnded(task));
  if (!open.length) return { kind: "queue-none", text: T("Задач в работе нет", "No tasks in progress") };
  return open.every((task) => task.needs)
    ? { kind: "queue-paused", text: T("Очередь ждёт вас", "The queue is waiting for you") }
    : { kind: "queue-on", text: T("Очередь идёт", "Queue running") };
}

function holdAlert(project: Project, hold: ReviewHold): string {
  const what = hold.title
    ? capital(hold.title)
    : hold.rerun
      ? T(`Сборка ветки ${project.base} перезапущена`, `The ${project.base} build was rerun`)
      : T(`Ветка ${project.base} красная`, `${project.base} is red`);
  const plainRed = !hold.title && !hold.rerun && hold.reasons?.includes("integration_red");
  const lifts = plainRed ? T("ревью и мерж — после зелёной сборки", "review and merge — after a green build") : hold.lifts;
  return `${what}${T(": задачи планируются и пишутся как обычно, ", ": tasks are planned and written as usual, ")}${lifts}.`;
}

export function queueView(project: Project): QueueView {
  const { paused, review_hold: hold, tick_error: failed } = project;
  const kept = paused?.kept ?? [];
  const keptText = kept.map((one) => `${reasonName(one.reason)} — ${one.lifts}`).join("; ");
  const stuck = !!paused && kept.length > 0 && kept.length === reasonsOf(paused).length;

  const alerts: QueueView["alerts"] = [];
  if (!project.monitor_pid) alerts.push({ tone: "fail", text: T("Очередь не обрабатывается — выполните aiflow up", "The queue is not being processed — run aiflow up") });
  if (kept.length) {
    const weak = stuck ? T(" Кнопка «Продолжить очередь» эту паузу не снимает.", " The “Resume queue” button does not lift this pause.") : "";
    alerts.push({ tone: "wait", text: `${T("Очередь стоит", "The queue is stopped")}: ${keptText}.${weak}` });
  }
  if (failed) {
    const times = Number(failed.count) > 1 ? T(` — ${failed.count} раз подряд с ${time(failed.since)}`, ` — ${failed.count} times in a row since ${time(failed.since)}`) : "";
    const retry = T(" Служба повторяет проход сама; надпись исчезнет, когда он пройдёт.", " The service retries the pass itself; this line goes away when it passes.");
    alerts.push({ tone: "fail", text: `${failed.text}${times}.${retry}` });
  }
  if (hold) alerts.push({ tone: "wait", text: holdAlert(project, hold) });

  return {
    chip: paused ? pausedChip(paused, keptText) : hold ? holdChip(project, hold) : runningChip(project),
    alerts,
    paused: !!paused,
    stuck: stuck ? keptText : null,
    red: hold?.reasons?.includes("integration_red") ? { canFix: !!hold.can_fix } : null,
  };
}

export const repoUrl = (project: Project): string => (isWeb(project.repo_url) ? project.repo_url : "");

export interface RepoLink {
  url: string;
  owner: string;
  name: string;
  /** The picture of the owner; empty on another host than github.com: the CSP of the page allows only the pictures of github.com. */
  avatar: string;
}

export function repoLink(project: Project): RepoLink | null {
  const url = repoUrl(project);
  const [, host, owner, name] = /^https?:\/\/([^/]+)\/([^/?#]+)\/([^/?#]+)/.exec(url) ?? [];
  if (!host || !owner || !name) return null;
  return { url, owner, name, avatar: host.toLowerCase() === "github.com" ? `https://github.com/${owner}.png?size=40` : "" };
}
