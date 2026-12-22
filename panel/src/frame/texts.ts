import { T } from "../lib/lang.svelte.ts";

/** What the page says before the first answer: it still loads, or nobody answers. */
export const waitingTexts = (server: boolean, failed: boolean): { title: string; text: string } =>
  failed
    ? {
        title: server ? T("Сервер aiflow не отвечает", "The aiflow server does not answer") : T("Служба aiflow не отвечает", "The aiflow service does not answer"),
        text: T("Повторяем попытку каждые несколько секунд.", "Trying again every few seconds."),
      }
    : {
        title: T("Загружаем проекты…", "Loading projects…"),
        text: T("Доска появится, как только служба aiflow ответит.", "The panel shows the board as soon as the aiflow service answers."),
      };
