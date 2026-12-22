import type { AcpDialect } from "./acp";

/**
 * Antigravity CLI (`agy acp`): a prompt during a turn steers it, a known session resumes without a replay, and the mode,
 * the model and the effort are settings of the session (its command line has no flags for them).
 */
export function antigravity(): AcpDialect {
  return {
    name: "Antigravity CLI",
    loginHint: "run `agy acp --login` in a terminal",
    // its login methods can open a browser: only the person starts them
    authMethod: () => null,
    steers: true,
    resumes: true,
    settings: ({ mode, model, effort }) => ({ mode, model, effort, names: { xhigh: ["extra", "extra high"] } }),
    advice: (error) =>
      /trust/i.test(error) ? "open this folder once in `agy` in a terminal and confirm that you trust it" : null,
  };
}
