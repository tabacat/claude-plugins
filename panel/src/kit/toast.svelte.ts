// The one notification of the page: a new one replaces the shown one. Page-wide, like the language.

export interface ToastUndo {
  label: string;
  run: () => void;
}

const UNDO_MS = 15_000;
const ERROR_MS = 6_000;
const PLAIN_MS = 2_600;

class Toasts {
  text = $state("");
  error = $state(false);
  undo = $state<ToastUndo | null>(null);
  shown = $state(false);
  #timer: ReturnType<typeof setTimeout> | undefined;

  show(text: string, { undo = null, error = false }: { undo?: ToastUndo | null; error?: boolean } = {}): void {
    clearTimeout(this.#timer);
    this.text = text;
    this.undo = undo;
    this.error = error;
    this.shown = true;
    this.#timer = setTimeout(() => this.hide(), undo ? UNDO_MS : error ? ERROR_MS : PLAIN_MS);
  }

  hide(): void {
    clearTimeout(this.#timer);
    this.shown = false;
    this.undo = null;
  }
}

export const toasts = new Toasts();
export const toast = (text: string, undo?: ToastUndo | null): void => toasts.show(text, { undo });
export const toastError = (text: string): void => toasts.show(text, { error: true });
