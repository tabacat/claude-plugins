import type { AcpDialect } from "./acp";

/** Qwen Code (`qwen --acp`): plain ACP; its login is a stored one or an API key of its settings. */
export function qwen(): AcpDialect {
  return {
    name: "Qwen Code",
    loginHint: "start `qwen` in a terminal and choose a login with /auth, or set the API key in its settings",
    // the API key needs nobody; the browser login only reads its stored token here (the wait for a person is cut off)
    authMethod: (methods) => (methods.find((m) => m.id === "openai") ?? methods[0])?.id ?? null,
  };
}
