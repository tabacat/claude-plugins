// The chat of a session that the service holds: the history, then each new event, and what the user sends.
import { SvelteSet } from "svelte/reactivity";
import { toast, toastError } from "../../../kit/toast.svelte.ts";
import { ApiError, isSilent } from "../../../lib/api.ts";
import type { Connection } from "../../../lib/connections.ts";
import { T } from "../../../lib/lang.svelte.ts";
import type { Panel } from "../../../lib/panel.svelte.ts";
import { findProject } from "../../../lib/tasks.ts";
import type { ActionRequest, ActionResult, SessionFile, SessionModels, SessionRequest, SessionTools, UploadedFile } from "../../../lib/types.ts";
import { getPreviews } from "../../preview/index.ts";
import { openLink } from "../links.ts";
import { readUrl } from "../read-url.ts";
import { HOME } from "../session.ts";
import { answerValue, clear, draftText, emptyDraft, isWithdrawn, pick, stepOf, writeOwn, type Draft } from "./answers.ts";
import { contextInfo } from "./context.ts";
import { editText, eventKey, normalizeToolPath, pendingAsk, type EarlierSession } from "./feed.ts";
import { type Channel, channelOf, endOf, isEnd, troubleText } from "./trouble.ts";
import { fitting, MAX_FILES, uploadError, UPLOADS_MS } from "./upload.ts";
import type { AnswerEvent, AskEvent, History, QueuedMessage, SessionEvent, SessionStatus } from "./types.ts";

const HISTORY_RETRY_MS = 3000;
const OPTIMISTIC_FALLBACK_MS = 2000;

/** The base64 of a file, without the head of the data URL. */
const readFile = async (file: File): Promise<SessionFile> => ({ name: file.name, data: (await readUrl(file)).replace(/^data:[^,]*,/, "") });

export class Chat {
  sid = $state<string | null>(null);
  /** A reviewer: the queue leads it and answers its questions, the user only looks. */
  readOnly = $state(false);
  /** A plugin agent: its plugin sets the model. */
  fixedModel = $state(false);
  /** `none`: the task has no session yet. `stopped`: the tab shows a terminal now. */
  phase = $state<"none" | "loading" | "ready" | "error" | "gone" | "stopped">("none");
  /** On the server: why nothing new comes. */
  channel = $state<Channel>("");
  status = $state.raw<SessionStatus | null>(null);
  /** In the order of their first arrival; a later event with the same key replaces the earlier one. */
  events = $state.raw<SessionEvent[]>([]);
  /** The sessions that this one has replaced, the oldest first. Nothing of them counts for the chat. */
  earlier = $state.raw<EarlierSession[]>([]);
  loadingEarlier = $state(false);
  /** The end of the turn after which the user has hidden the warning about the stale context. */
  staleClosed = $state<number | null>(null);
  text = $state("");
  files = $state.raw<File[]>([]);
  sending = $state(false);
  /** Text of the message currently being sent, shown optimistically until the service confirms it. */
  sendingMessage = $state<string | null>(null);
  /** On the server: the file number `at` of `of` is on its way there. */
  uploading = $state.raw<{ at: number; of: number } | null>(null);
  /** The user has opened the chat: its message field takes the focus, once. */
  wantsFocus = $state(false);
  /** The id of the message that is being taken back. */
  unsending = $state<string | null>(null);
  /** The message of a stopped turn that the user is changing: `turn` and `rewind` as in the status, and the new text. */
  editing = $state<{ turn: number; rewind: boolean; text: string } | null>(null);
  editSaving = $state(false);
  /** The tool cards that are open, and those that show their whole output. */
  readonly open = new SvelteSet<string>();
  readonly whole = new SvelteSet<string>();
  contextOpen = $state(false);
  readonly contextGroups = new SvelteSet<string>();
  /** The threshold that the user has picked and the service has not confirmed. */
  wantedWindow = $state<number | null>(null);
  /** The window of the model. Of this one and that of the context only one is open. */
  modelOpen = $state(false);
  /** What the picked CLI offers; null: not here yet, or `modelsError` says why not. */
  models = $state.raw<SessionModels | null>(null);
  modelsError = $state("");
  modelSaving = $state(false);
  /** Another CLI that the user has picked in the window; null: that of the session. */
  pickedHarness = $state<string | null>(null);
  /** The CLIs that can take the chat; null: not here yet, or the service did not tell them. */
  #tools = $state.raw<SessionTools | null>(null);
  /** The CLI of the session, as its lists of models name it. */
  #own = $state.raw<SessionTools["tools"][number] | null>(null);

  #drafts = $state<Record<string, Draft>>({});
  /** On the server: this chat has ended here, and only opening it once more can help. What it has stays on screen. */
  readonly cutOff = $derived(isEnd(this.channel));
  readonly pending = $derived(this.cutOff ? null : this.phase === "ready" || this.phase === "error" ? pendingAsk(this.events, this.status) : null);
  readonly context = $derived(contextInfo(this.events, this.status, this.wantedWindow));

  readonly #panel: Panel;
  readonly #project: string;
  readonly #task: string | null;
  #at = new Map<string, number>();
  #seq = 0;
  /** Grows with each connection: the history that an older one asked for is of no use. */
  #run = 0;
  /** Grows with each `bind` to a session: the earlier one that an older binding asked for is of no use. */
  #bound = 0;
  /** The new events: they come also while the chat is not on screen. */
  #news: Connection | null = null;
  #retry: ReturnType<typeof setTimeout> | undefined;
  #optimistic: { seqAtSend: number; knownIds: Set<string>; timer?: ReturnType<typeof setTimeout> } | null = null;
  /** Grows with each question for the lists of models: only the last one is of the picked CLI. */
  #asked = 0;
  /** The sessions that the user has moved into this one: what was written for them is for this one too. */
  #movedFrom = new Set<string>();
  readonly #onmoved: (sid: string) => void;

  /** `onmoved`: the user has moved the chat to another CLI, and the new session `sid` goes on with it. */
  constructor(panel: Panel, project: string, task: string | null, onmoved?: (sid: string) => void) {
    this.#panel = panel;
    this.#project = project;
    this.#task = task;
    this.#onmoved = onmoved ?? ((sid) => this.bind(sid, true));
  }

  /** The page is on the server: a message has the limits of the server. */
  get onServer(): boolean {
    return this.#panel.server;
  }

  /** On the server only a computer that can take the files of a message says so. */
  get canAttach(): boolean {
    return !this.onServer || !!findProject(this.#panel.store.state, this.#project)?.chat_files;
  }

  get running(): boolean {
    return this.phase === "ready" && !this.cutOff && this.status?.status === "running";
  }

  get ended(): boolean {
    return this.phase === "ready" && !this.cutOff && (this.status?.status === "stopped" || this.status?.status === "failed");
  }

  /** What the user has to know about `channel`; an empty string: nothing. */
  get trouble(): string {
    return troubleText(this.channel, findProject(this.#panel.store.state, this.#project), this.sending);
  }

  /** A turn runs or the context is compacted: the model changes only when the agent is not actively working. */
  get atWork(): boolean {
    const { status, compacting, live } = this.status ?? {};
    return status === "running" || (!!compacting && live !== false);
  }

  /** A loaded chat that the user can write to. */
  get ownsModel(): boolean {
    return !this.readOnly && !this.cutOff && !!this.status && (this.phase === "ready" || this.phase === "error");
  }

  /** The user can change the model here. */
  get switchesModel(): boolean {
    return this.ownsModel && !this.fixedModel;
  }

  /** What the user has written or picked here and not sent. */
  get unsent(): boolean {
    return !!this.text.trim() || this.files.length > 0 || this.#asks.some((ask) => !!draftText(ask, this.draftOf(ask)));
  }

  /** The questions with a draft. */
  get #asks(): AskEvent[] {
    return this.events.filter((event): event is SessionEvent & AskEvent => event.kind === "ask" && !!this.#drafts[event.id!]);
  }

  /** The stopped turn whose message the user can change now. */
  get editable(): SessionStatus["edit"] {
    return this.ownsModel && !this.atWork && this.status?.status !== "waiting" && !this.pending ? this.status!.edit : null;
  }

  /**
   * Another session, or the same one after `stop`, starts from its history. What the user has written is for one session;
   * a coordinator (no task) takes it along into its new session, and so does a chat that the user has moved there (`keep`).
   */
  bind(sid: string | null, keep = false): void {
    if (this.sid === sid && this.phase !== "gone" && this.phase !== "stopped" && (sid || this.phase === "none")) return;
    this.#cut();
    this.#clearOptimistic();
    if (this.sid !== sid) {
      if (!keep) this.#movedFrom.clear();
      else if (this.sid) this.#movedFrom.add(this.sid);
      if (!sid || (this.#task !== null && !keep)) {
        this.text = "";
        this.files = [];
      } else for (const ask of this.#asks) this.#toField(ask); // the question stays in the old session
      this.#drafts = {};
      this.sending = false;
      this.uploading = null;
      this.unsending = null;
      this.editing = null;
      this.editSaving = false;
    }
    this.#bound++;
    Object.assign(this, { earlier: [], loadingEarlier: false, staleClosed: null });
    Object.assign(this, { modelOpen: false, models: null, modelsError: "", modelSaving: false, pickedHarness: null });
    this.#tools = this.#own = null;
    this.channel = "";
    Object.assign(this, { sid, events: [], status: null, contextOpen: false, wantedWindow: null, phase: sid ? "loading" : "none" });
    this.#at.clear();
    this.#seq = 0;
    this.open.clear();
    this.whole.clear();
    this.contextGroups.clear();
    if (sid) void this.#load();
  }

  stop(): void {
    this.#cut();
    this.#clearOptimistic();
    this.contextOpen = false;
    this.modelOpen = false;
    this.phase = "stopped";
  }

  #clearOptimistic(): void {
    if (this.#optimistic?.timer !== undefined) clearTimeout(this.#optimistic.timer);
    this.#optimistic = null;
    this.sendingMessage = null;
  }

  /** The user has opened the chat once more: one that has ended here loads again and goes on, when it can. */
  again(): void {
    if (this.cutOff && this.phase !== "stopped") void this.#load();
  }

  /** The chat has one connection: the next one or the end cuts it. */
  #cut(): void {
    this.#run++;
    this.#news?.close();
    this.#news = null;
    clearTimeout(this.#retry);
    this.#retry = undefined;
  }

  #later(ms: number): void {
    this.#retry = setTimeout(() => void this.#load(), ms);
  }

  /** The server finds the session by its project. */
  #history(sid: string): Promise<History> {
    const project = this.#panel.server ? `?project=${encodeURIComponent(this.#project)}` : "";
    return this.#panel.api.get<History>(`/api/session/${encodeURIComponent(sid)}/history${project}`);
  }

  async #load(): Promise<void> {
    this.#cut();
    const run = this.#run;
    let history: History;
    try {
      history = await this.#history(this.sid!);
    } catch (error) {
      if (this.#run !== run) return;
      const status = error instanceof ApiError ? error.status : 0;
      this.channel = this.#panel.server && error instanceof ApiError ? channelOf(error.data.error) : "";
      this.phase = status === 404 ? "gone" : this.cutOff && this.status ? "ready" : "error";
      if (status !== 403 && status !== 404 && !this.cutOff) this.#later(HISTORY_RETRY_MS); // with an old token no attempt helps
      return;
    }
    if (this.#run !== run) return;
    this.#apply(history.events ?? []);
    if (history.status) this.status = history.status;
    this.phase = "ready";
    this.channel = "";
    this.#keepDrafts();
    this.#follow();
    if (!this.earlier.length) void this.showEarlier();
  }

  /** Loads the session before the oldest one on screen. Without its history the chat works as before. */
  async showEarlier(): Promise<void> {
    const oldest = this.earlier[0];
    const sid = oldest ? oldest.previous : this.status?.previous;
    if (!sid || this.loadingEarlier) return;
    const until = (oldest ? oldest.startedAt : this.status?.started_at) ?? "";
    const bound = this.#bound;
    this.loadingEarlier = true;
    const history = await this.#history(sid).catch(() => null);
    if (this.#bound !== bound) return;
    this.loadingEarlier = false;
    if (!history) return;
    const { previous = null, started_at: startedAt = null } = history.status ?? {};
    this.earlier = [{ sid, events: history.events ?? [], previous, startedAt, until }, ...this.earlier];
  }

  #follow(): void {
    this.#news = this.#panel.chats.chat(this.sid!, () => this.#seq, {
      events: (events) => {
        this.#apply(events as SessionEvent[]);
        this.#keepDrafts();
      },
      session: (status) => {
        const next = status as SessionStatus;
        this.status = next;
        if (this.#optimistic) {
          const { knownIds } = this.#optimistic;
          if ([...(next.arriving ?? []), ...(next.queued ?? [])].some((m) => !knownIds.has(m.id))) this.#clearOptimistic();
        }
        this.#keepDrafts();
      },
      gone: () => {
        this.#cut();
        this.phase = "gone";
      },
      trouble: (why) => {
        this.channel = why;
      },
      closed: (reason) => {
        this.#cut();
        this.channel = endOf(reason);
      },
    }, this.#project);
  }

  /** An event that was here already comes again after a new connection. */
  #apply(events: SessionEvent[]): void {
    const next = [...this.events];
    let changed = false;
    for (const event of events) {
      if (typeof event?.seq !== "number" || event.seq <= this.#seq) continue;
      this.#seq = event.seq;
      changed = true;
      if (this.#optimistic && event.kind === "user" && event.seq > this.#optimistic.seqAtSend) this.#clearOptimistic();
      if (event.kind === "turn_start" && this.editing && event.turn > this.editing.turn) this.editing = null; // the message is not the last one any more
      const key = eventKey(event);
      const at = this.#at.get(key);
      if (at === undefined) this.#at.set(key, next.push(event) - 1);
      else next[at] = event;
    }
    if (changed) this.events = next;
  }

  /** The question got no answer and takes none any more. While its answer can still be on the way it is not. */
  isDropped(ask: AskEvent, answer: AnswerEvent | undefined): boolean {
    if (answer) return isWithdrawn(ask, answer);
    const status = this.status?.status;
    if (!status || this.pending?.id === ask.id) return false;
    if (status !== "running" && status !== "waiting") return true;
    const at = this.events.findIndex((event) => event.kind === "ask" && event.id === ask.id);
    return this.events.slice(at + 1).some((event) => event.kind === "turn_start");
  }

  /** The answer that the user was putting together for a question that is gone moves into the message field. */
  #keepDrafts(): void {
    if (this.sending) return; // the answer itself can be on its way
    let moved = false;
    for (const ask of this.#asks) {
      const answer = this.events.findLast((event): event is SessionEvent & AnswerEvent => event.kind === "answer" && event.ask_id === ask.id);
      if (this.isDropped(ask, answer)) moved = this.#toField(ask) || moved;
      else if (!answer) continue;
      delete this.#drafts[ask.id];
    }
    if (moved) toast(T("Вопрос закрыт без ответа: ваш текст — в поле сообщения", "The question was closed without an answer: your text is in the message field"));
  }

  #toField(ask: AskEvent): boolean {
    const words = draftText(ask, this.draftOf(ask));
    if (words) this.text = this.text.trim() ? `${this.text}\n${words}` : words;
    return !!words;
  }

  // ---------- what the user does ----------

  /** An address of a process of the task opens in the preview. `outside`: in the browser in any case. */
  openLink(href: string, outside = false): void {
    const inPreview = !outside && !this.#panel.terminal && !this.#panel.server && !!this.#task && getPreviews(this.#panel).openLink(this.#project, this.#task, href);
    if (!inPreview) openLink(this.#panel, href);
  }

  /** Opens a file on the local machine in the OS default application. No-op on the remote server panel. */
  async openFile(path: string): Promise<void> {
    if (this.onServer) return;
    const normalized = normalizeToolPath(path).trim();
    if (!normalized) return;
    try {
      await this.#panel.api.action(this.#addressed({ action: "open_file", value: normalized, ...(this.sid ? { sid: this.sid } : {}) }));
    } catch (error) {
      if (!isSilent(error)) toastError(T("Файл не открыт: ", "Could not open the file: ") + (error as Error).message);
    }
  }

  draftOf(ask: AskEvent): Draft {
    return this.#drafts[ask.id] ?? emptyDraft();
  }

  #edit(ask: AskEvent): Draft {
    this.#drafts[ask.id] ??= emptyDraft();
    return this.#drafts[ask.id]!;
  }

  pick(ask: AskEvent, option: string, on: boolean): void {
    pick(ask, this.#edit(ask), option, on);
  }

  writeOwn(ask: AskEvent, text: string): void {
    writeOwn(ask, this.#edit(ask), text);
  }

  clear(ask: AskEvent): void {
    clear(ask, this.#edit(ask));
  }

  move(ask: AskEvent, by: 1 | -1): void {
    const draft = this.#edit(ask);
    draft.step = Math.max(0, stepOf(ask, draft) + by);
  }

  answer(ask: AskEvent): Promise<boolean> {
    if (this.modelSaving || !this.sid) return Promise.resolve(false);
    const value = { sid: this.sid, ...answerValue(ask, this.draftOf(ask)) };
    return this.#act({ action: "session_answer", value }, T("Ответ не ушёл: ", "The answer was not sent: "));
  }

  /** Takes back a message that waits for a pause of the agent: its text returns into the input field. */
  async unsend(message: QueuedMessage): Promise<void> {
    const { sid } = this;
    if (this.unsending || !sid) return;
    this.unsending = message.id;
    const done = await this.#post({ action: "session_unsend", value: { sid, id: message.id } }, T("Не отозвано: ", "Not taken back: "));
    if (this.sid !== sid) return;
    this.unsending = null;
    if (!done) return;
    this.text = this.text.trim() ? `${message.text}\n${this.text}` : message.text;
    if (this.status) this.status = { ...this.status, queued: this.status.queued?.filter((m) => m.id !== message.id) };
  }

  startEdit(): void {
    const { editable } = this;
    if (editable && !this.editSaving) this.editing = { ...editable, text: editText(this.events, editable) };
  }

  /** Sends the changed message in place of the old one. When the service refuses it, the editor stays open with its text. */
  async saveEdit(): Promise<void> {
    const { sid, editing } = this;
    if (this.editSaving || !sid || !editing?.text.trim()) return;
    const { turn, text } = editing;
    this.editSaving = true;
    const done = await this.#post({ action: "session_edit", value: { sid, turn, text } }, T("Сообщение не изменено: ", "The message was not changed: "));
    if (this.sid !== sid) return;
    this.editSaving = false;
    if (!done) return;
    this.editing = null;
    if (this.status?.edit?.turn === turn) this.status = { ...this.status, edit: null }; // no button until the service tells the new state
  }

  interrupt(): Promise<boolean> {
    return this.#act({ action: "session_interrupt", value: { sid: this.sid! } }, T("Ход не остановлен: ", "The turn was not stopped: "));
  }

  resume(): Promise<boolean> {
    return this.#act({ action: "session_continue", value: { sid: this.sid! } }, T("Сессия не продолжена: ", "The session was not continued: "));
  }

  /** The messages that wait go to the agent at once: an open question is withdrawn, a running turn stops. */
  sendNow(): Promise<boolean> {
    return this.#act({ action: "session_continue", value: { sid: this.sid!, now: true } }, T("Не отправлено: ", "Not sent: "));
  }

  /** Sends `text` directly via `session_send` without touching `chat.text` or `chat.files`. Returns null on success or a localized error message. */
  async sendText(text: string): Promise<string | null> {
    const { sid } = this;
    const failure = T("Сообщение не ушло: ", "The message was not sent: ");
    if (!text.trim()) return failure + T("пустое сообщение", "empty message");
    if (this.sending || this.cutOff || this.modelSaving || this.readOnly || !sid) {
      return failure + T("сессия сейчас не принимает сообщения", "the session cannot accept messages right now");
    }
    this.#clearOptimistic();
    this.sending = true;
    this.sendingMessage = text;
    this.#optimistic = {
      seqAtSend: this.#seq,
      knownIds: new Set([...(this.status?.arriving ?? []), ...(this.status?.queued ?? [])].map((m) => m.id)),
    };
    const value = { sid, text, ...(this.#task ? { task: this.#task } : {}) };
    let errorText: string | null = null;
    try {
      await this.#panel.api.action(this.#addressed({ action: "session_send", value }));
    } catch (error) {
      errorText = failure + (error as Error).message;
    }
    if (this.sid === sid) {
      this.sending = false;
      this.#keepDrafts();
    }
    if (!errorText) {
      if (this.sid === sid && this.#optimistic) {
        const current = this.#optimistic;
        current.timer = setTimeout(() => {
          if (this.#optimistic === current) this.#clearOptimistic();
        }, OPTIMISTIC_FALLBACK_MS);
      }
      return null;
    }
    if (this.sid === sid) this.#clearOptimistic();
    return errorText;
  }

  /**
   * The text of the input field. It goes in place of the answers to an open question: what was picked in the card is dropped. While
   * the chat moves to another CLI it stays in the field: the old session takes nothing any more.
   */
  async send(): Promise<void> {
    const { text, files, sid } = this;
    if (this.sending || this.cutOff || this.modelSaving || !sid || (!text.trim() && !files.length)) return;
    // a message that came back can have more than the limit together with the files of the next one
    if (this.onServer && files.length > MAX_FILES)
      return toastError(T(`В сообщении не больше ${MAX_FILES} файлов: уберите лишние`, `A message takes at most ${MAX_FILES} files: remove some`));
    this.#clearOptimistic();
    this.sending = true;
    // at once, not after the answer: with a key pressed meanwhile the sent text would stay in the field, and go a second time
    this.text = "";
    this.files = [];
    if (text.trim()) {
      this.sendingMessage = text;
      this.#optimistic = {
        seqAtSend: this.#seq,
        knownIds: new Set([...(this.status?.arriving ?? []), ...(this.status?.queued ?? [])].map((m) => m.id)),
      };
    }
    let contents: SessionFile[] | UploadedFile[] | null = null;
    try {
      contents = this.onServer ? await this.#upload(sid, files) : await Promise.all(files.map(readFile));
    } catch (error) {
      toastError(T("Файл не прочитан: ", "The file was not read: ") + (error as Error).message);
    }
    if (this.sid === sid) this.uploading = null;
    if (!contents || this.sid !== sid) {
      if (this.sid === sid) {
        this.sending = false;
        this.#clearOptimistic();
      }
      return this.#giveBack(sid, text, files);
    }
    const value = { sid, text, ...(this.#task ? { task: this.#task } : {}), ...(contents.length ? { files: contents } : {}) };
    const ask = this.pending;
    const draft = ask && this.#drafts[ask.id];
    if (draft) delete this.#drafts[ask.id]; // before the question closes: a closed one leaves its draft to the field
    const sent = await this.#act({ action: "session_send", value }, T("Сообщение не ушло: ", "The message was not sent: "));
    if (sent) {
      if (this.sid === sid && this.#optimistic) {
        const current = this.#optimistic;
        current.timer = setTimeout(() => {
          if (this.#optimistic === current) this.#clearOptimistic();
        }, OPTIMISTIC_FALLBACK_MS);
      }
      return;
    }
    if (this.sid === sid) this.#clearOptimistic();
    this.#giveBack(sid, text, files);
    if (!draft || this.sid !== sid) return;
    this.#drafts[ask.id] ??= draft;
    this.#keepDrafts();
  }

  /**
   * The files go to the server one after another, before the message. Null: one of them did not get there, and the user knows
   * why, or the chat has another session now. Throws when the browser cannot read a file.
   */
  async #upload(sid: string, files: File[]): Promise<UploadedFile[] | null> {
    const uploaded: UploadedFile[] = [];
    const limit = AbortSignal.timeout(UPLOADS_MS);
    for (const file of files) {
      this.uploading = { at: uploaded.length + 1, of: files.length };
      const content = await file.arrayBuffer();
      try {
        uploaded.push({ id: await this.#panel.api.upload(this.#project, content, limit), name: file.name });
      } catch (error) {
        if (!isSilent(error)) toastError(T(`Сообщение не ушло, файл ${file.name}: `, `The message was not sent, file ${file.name}: `) + uploadError(error));
        return null;
      }
      if (this.sid !== sid) return null;
    }
    return uploaded;
  }

  /** Files for the message. What is over the limits of the server is left out, and the user is told. */
  attach(picked: File[]): void {
    const { files, refused } = this.onServer ? fitting(picked, this.files.length) : { files: picked, refused: "" };
    this.files = [...this.files, ...files];
    if (refused) toastError(refused);
  }

  /** A message that was not sent returns into the field, before what is written there now. Into another session only where `bind` takes the text along. */
  #giveBack(sid: string, text: string, files: File[]): void {
    if (this.sid !== sid && (!this.sid || (this.#task !== null && !this.#movedFrom.has(sid)))) return;
    this.text = this.text.trim() ? `${text}\n${this.text}` : text;
    this.files = [...files, ...this.files];
  }

  /** The choice shows at once; when the service refuses it, the old one comes back. */
  async setWindow(tokens: number): Promise<void> {
    const { sid } = this;
    if (this.wantedWindow || !sid || !this.status || this.status.window === tokens) return;
    this.wantedWindow = tokens;
    const failure = T("Порог сжатия не изменён: ", "The compaction threshold was not changed: ");
    const done = await this.#post({ action: "session_window", value: { sid, tokens } }, failure);
    if (this.sid !== sid) return;
    if (done && this.status) this.status = { ...this.status, window: tokens };
    this.wantedWindow = null;
  }

  toggleContext(): void {
    this.modelOpen = false;
    this.contextOpen = !this.contextOpen;
  }

  toggleModel(): void {
    this.contextOpen = false;
    this.modelOpen = !this.modelOpen;
    if (!this.modelOpen) return;
    this.pickedHarness = null;
    void this.loadModels();
    void this.#loadTools();
  }

  /** The CLI of the session; an empty string: not known yet. */
  get harness(): string {
    return this.#tools?.tool ?? this.#own?.id ?? "";
  }

  /** The CLIs that the window offers. Without an answer of the service only that of the session. */
  get harnesses(): SessionTools["tools"] | null {
    return this.#tools?.tools ?? (this.#own && [this.#own]);
  }

  async #loadTools(): Promise<void> {
    const { sid } = this;
    if (!sid) return;
    const bound = this.#bound;
    const answer = await this.#panel.api.action<SessionTools>(this.#addressed({ action: "session_tools", value: { sid } })).catch(() => null);
    if (this.#bound === bound && answer?.tools) this.#tools = answer;
  }

  pickHarness(tool: string): void {
    this.pickedHarness = tool === this.harness ? null : tool;
    void this.loadModels();
  }

  /** The lists of the picked CLI. */
  async loadModels(): Promise<void> {
    const { sid, pickedHarness: tool } = this;
    if (!sid) return;
    const bound = this.#bound;
    const asked = ++this.#asked;
    const late = () => this.#bound !== bound || this.#asked !== asked;
    this.models = null;
    this.modelsError = "";
    try {
      const answer = await this.#panel.api.action<SessionModels>(this.#addressed({ action: "session_models", value: { sid, ...(tool ? { tool } : {}) } }));
      if (late()) return;
      if (!tool) this.#own = { id: answer.tool, name: answer.name };
      if (answer.error && !answer.models.length) this.modelsError = answer.error;
      else this.models = answer;
    } catch (error) {
      if (!late()) this.modelsError = (error as Error).message;
    }
  }

  /**
   * From the next turn on, for this chat only. Another CLI takes the chat over in a new session. When it did not happen, the
   * window stays open with what is picked. True: the session is the same and the window is closed.
   */
  async setModel(model: string, effort: string): Promise<boolean> {
    const { sid, pickedHarness: tool } = this;
    if (this.modelSaving || !sid) return false;
    const bound = this.#bound;
    this.modelSaving = true;
    const move = tool ? { tool, ...(this.#task ? { task: this.#task } : {}) } : {};
    const failure = tool ? T("Чат не перешёл в другой харнесс: ", "The chat did not move to the other harness: ") : T("Модель не изменена: ", "The model was not changed: ");
    const done = await this.#post({ action: "session_model", value: { sid, ...move, model, effort } }, failure);
    if (this.#bound !== bound) return false;
    this.modelSaving = false;
    if (!done || this.phase === "stopped") return false;
    if (done.sid && done.sid !== sid) {
      this.#onmoved(done.sid);
      this.wantsFocus = true; // the button of the window is gone until the new session is here
      return false;
    }
    if (tool) {
      // no new session: the demo did not run the move
      toastError(failure + (done.notice ?? T("новой сессии нет", "there is no new session")));
      return false;
    }
    if (this.status) {
      const changed = (this.status.model ?? "") !== model || (this.status.effort ?? "") !== effort;
      const wasWaiting = changed && (this.status.status === "waiting" || !!this.pending);
      this.status = {
        ...this.status,
        model,
        effort,
        model_source: "session",
        ...(wasWaiting ? { status: "idle", waiting_for: null, live: false } : {}),
      };
      if (wasWaiting) this.#keepDrafts();
    }
    this.modelOpen = false;
    return true;
  }

  async #act(request: SessionRequest, failure: string): Promise<boolean> {
    const { sid } = this;
    this.sending = true;
    const done = await this.#post(request, failure);
    if (this.sid === sid) {
      this.sending = false;
      this.#keepDrafts();
    }
    return !!done;
  }

  /** Null: the service refused it, and the user knows why. */
  async #post(request: SessionRequest, failure: string): Promise<ActionResult | null> {
    if (this.readOnly) return null;
    try {
      return await this.#panel.api.action(this.#addressed(request));
    } catch (error) {
      if (!isSilent(error)) toastError(failure + (error as Error).message);
      return null;
    }
  }

  #addressed<T extends ActionRequest>(request: T): T {
    return this.#project === HOME ? request : { ...request, project: this.#project };
  }
}
