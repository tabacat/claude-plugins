import type { Column } from "../../kit/DataTable.svelte";
import { T } from "../../lib/lang.svelte.ts";

/** The usage tables of the local panel and of the server have the same columns. */
export const usageColumns = (): Column[] => [
  { label: T("Проект, задача", "Project, task") },
  { label: T("Модель", "Model") },
  {
    label: T("Циклы", "Cycles"),
    title: T("Сколько раз весь контекст ушёл на сервер и вернулся ответ", "How many times the whole context went to the server and a reply came back"),
  },
  { label: T("Вход", "Input") },
  { label: T("Выход", "Output") },
  { label: T("Кэш: чтение", "Cache read") },
  { label: T("Кэш: запись", "Cache write") },
  {
    label: T("Кэш, %", "Cache hit %"),
    title: T("Доля входных токенов, взятых из кэша: чтение / (вход + чтение + запись)", "Share of input tokens served from the cache: read / (input + read + write)"),
  },
  { label: T("Цена", "Cost") },
];
