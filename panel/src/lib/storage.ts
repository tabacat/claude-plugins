// localStorage that is not available, or has a broken value, gives the default.

export function readText(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

export function parseJson(text: string | null): unknown {
  try {
    return text === null ? null : JSON.parse(text);
  } catch {
    return null;
  }
}

export const readJson = (key: string): unknown => parseJson(readText(key));

export function writeText(key: string, value: string | null): void {
  try {
    if (value === null) localStorage.removeItem(key);
    else localStorage.setItem(key, value);
  } catch {
    // The choice lives until the page closes.
  }
}

export const writeJson = (key: string, value: unknown): void => writeText(key, JSON.stringify(value));
