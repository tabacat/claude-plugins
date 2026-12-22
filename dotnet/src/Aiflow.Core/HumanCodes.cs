namespace Aiflow.Core;

/// <summary>
/// "Needs a human": what happened and what to do (<c>WHAT_TO_DO</c>, <c>REVIEW_ACTIONS</c>, <c>HUMAN_CODES</c>,
/// <c>HUMAN_CODE_WORDS</c>, <c>short_reason</c> of <c>aiflow_core.py</c>).
/// </summary>
public static class HumanCodes
{
    /// <summary><c>WHAT_TO_DO</c>: what exactly the person must do, by the reason code. The reason says what happened.</summary>
    public static readonly LDict<string> WhatToDo = new()
    {
        {
            "tool",
            "Это сбой инструмента, а не кода. Нажмите «Повторить»; если повторится — проверьте opencode и модель "
            + "ревьюера (раздел «Настройки»).",
            "This is a tool failure, not a code problem. Press Retry; if it happens again, check opencode and the "
            + "reviewer model (Settings)."
        },
        {
            "rounds",
            "Ревьюер и исполнитель не договорились за отведённые раунды. Откройте PR и решите спор: комментарий "
            + "уйдёт исполнителю и ревьюеру, затем «Повторить» — он даёт ещё раунды ревью (retry_rounds); либо смержите "
            + "PR или снимите задачу сами.",
            "The reviewer and the worker did not agree within the allowed review rounds. Open the PR and settle "
            + "it: your comment goes to the worker and the reviewer, then press Retry — it gives more review rounds "
            + "(retry_rounds). Or merge the PR or cancel the task yourself."
        },
        {
            "ci",
            "CI не удаётся починить. Посмотрите упавшие проверки в PR; подскажите комментарием, что делать, и "
            + "нажмите «Повторить»: счёт попыток начнётся заново.",
            "CI cannot be fixed. Look at the failed checks in the PR, say in a comment what to do and press Retry: "
            + "the attempt count starts over."
        },
        {
            "session",
            "Сессия остановилась и сама не продолжила. «Повторить» возобновит её с того же места; «Открыть "
            + "сессию» покажет, на чём она встала.",
            "The session stopped and did not continue on its own. Retry resumes it where it stopped; Open "
            + "session shows where it got stuck."
        },
        {
            "silent",
            "Сессия закончила ход и не сообщила результат. «Открыть сессию» — прочитайте её последний ответ и "
            + "ответьте ей; либо «Повторить», чтобы она продолжила.",
            "The session ended its turn without reporting a result. Open session, read its last reply and answer "
            + "it; or press Retry so it continues."
        },
        {
            "asks",
            "Сессия просит вашего решения. «Открыть сессию» и ответьте ей в чате: задача продолжится сама, "
            + "«Повторить» не нужен.",
            "The session asks for your decision. Open session and answer it in the chat: the task continues on its "
            + "own, no need to press Retry."
        },
        {
            "goal_rounds",
            "Посмотрите итог цели: смерженные задачи и заметки её сессии («Открыть сессию»). «Повторить» даст "
            + "ещё кругов; дополнение к цели скажет её сессии, куда двигаться; «Снять» закончит цель.",
            "Look at the result of the goal: the merged tasks and the notes of its session (Open session). "
            + "Retry gives more rounds; an addition to the goal tells its session where to go; Cancel ends the "
            + "goal."
        },
        {
            "merge",
            "Смержите PR сами либо проверьте автомерж и требования защиты ветки. После мержа задача закроется сама.",
            "Merge the PR yourself, or check auto-merge and the branch protection rules. Once merged, the task "
            + "closes on its own."
        },
        {
            "changes_requested",
            "Тот, кто запросил изменения, одобряет PR на GitHub или отклоняет своё ревью (Dismiss review). Потом нажмите "
            + "«Повторить»: PR смержится без второго ревью, если код не менялся.",
            "The person who requested changes approves the PR on GitHub or dismisses that review. Then press Retry: the PR "
            + "is merged without a second review if the code stays the same."
        },
        {
            "report",
            "Сессия называет не тот PR. «Открыть сессию» и поправьте её; либо «Повторить».",
            "The session names the wrong PR. Open session and correct it; or press Retry."
        },
        {
            "deps",
            "Почините то, от чего задача зависит, и нажмите «Повторить». Либо уберите зависимость: "
            + "aiflow after <задача> <зависимость> --remove. Либо «Снять» эту задачу.",
            "Fix what the task depends on and press Retry. Or remove the dependency: "
            + "aiflow after <task> <dependency> --remove. Or cancel this task."
        },
        {
            "label",
            "На PR стоит метка needs-human. Разберитесь в PR и нажмите «Повторить» — метка снимется.",
            "The PR has the needs-human label. Sort it out in the PR and press Retry — the label is removed."
        },
        {
            "closed",
            "PR уже закрыт. Если задача не нужна — «Снять»; если нужна — откройте PR заново и «Повторить».",
            "The PR is already closed. If the task is not needed, cancel it; if it is, reopen the PR and press "
            + "Retry."
        },
        {
            "stall",
            "Сессия числится занятой, но ревью давно не двигается: скорее всего, зависла её команда. «Открыть "
            + "сессию», остановите команду (Esc) и напишите «продолжай»; либо «Повторить».",
            "The session is marked busy, but the review has not moved for a long time: most likely its command "
            + "hung. Open session, stop the command (Esc) and write \"continue\"; or press Retry."
        },
        {
            "noci",
            "Проверки CI на PR так и не появились. Посмотрите вкладку Actions: работает ли раннер и запускается ли "
            + "workflow на pull_request для этих файлов. Когда проверки появятся — «Повторить». Если CI для этого "
            + "репозитория не нужен — require_ci: false в .aiflow/config.json.",
            "CI checks never appeared on the PR. Check the Actions tab: is the runner up, and does the workflow run "
            + "on pull_request for these files? Once the checks appear, press Retry. If this repository does not "
            + "need CI, set require_ci: false in .aiflow/config.json."
        },
        {
            "paths",
            "Задаче нужен защищённый путь: «Разрешить пути…», либо попросите убрать эту правку комментарием в PR.",
            "The task needs a protected path: press Allow paths…, or ask in a PR comment to drop this change."
        },
        {
            "denied",
            "Claude Code не дал сессии выполнить действие (классификатор автоматического режима или правило "
            + "разрешений), и разрешение пути в aiflow тут не поможет. «Открыть сессию» и сделайте этот шаг сами "
            + "или разрешите его; либо уберите шаг из задачи («Дополнить»), затем «Повторить».",
            "Claude Code did not let the session do an action (the auto mode classifier or a permission rule), "
            + "and allowing a path in aiflow does not help. Open session and do this step yourself or allow it; or "
            + "drop the step from the task (Amend), then press Retry."
        },
    };

    /// <summary><c>REVIEW_ACTIONS</c>: the reason code of an <c>aiflow review</c> status.</summary>
    public static readonly IReadOnlyDictionary<string, string> ReviewActions = new Dictionary<string, string>
    {
        ["error"] = "tool",
        ["no_ci"] = "noci",
        ["limit_reached"] = "rounds",
        ["already_closed"] = "closed",
        ["blocked"] = "asks",
    };

    /// <summary>
    /// <c>HUMAN_CODES</c>: the same keys as <see cref="WhatToDo"/> (and more) — the reason codes in the task history
    /// (<c>history[].code</c>) and the rows of the statistics: what broke.
    /// </summary>
    public static readonly LDict<string> Codes = new()
    {
        { "tool", "сбой инструмента: ревьюер, opencode, сеть", "tool failure: reviewer, opencode, network" },
        {
            "rounds", "ревьюер и исполнитель не договорились за отведённые раунды",
            "reviewer and worker did not agree within the review rounds"
        },
        { "ci", "CI не удалось починить", "CI could not be fixed" },
        { "noci", "проверки CI не появились", "CI checks did not appear" },
        { "paths", "защищённые пути", "protected paths" },
        { "denied", "Claude Code запретил действие", "Claude Code denied an action" },
        { "session", "сессия остановилась и не продолжила", "session stopped and did not continue" },
        { "silent", "сессия закончила ход без отчёта", "session ended its turn without a report" },
        { "asks", "сессия просит решения", "session asks for a decision" },
        { "stall", "ревью зависло", "review got stuck" },
        { "merge", "одобренный PR не мержится", "approved PR does not merge" },
        { "changes_requested", "человек запросил изменения в PR", "a person requested changes on the PR" },
        { "report", "отчёт сессии не принят", "session report rejected" },
        { "deps", "сломана зависимость", "dependency broken" },
        { "goal_rounds", "цель прошла все круги", "goal used all its rounds" },
        { "label", "метка needs-human на PR", "needs-human label on the PR" },
        { "closed", "PR закрыт", "PR closed" },
        { "other", "прочее", "other" },
    };

    /// <summary>
    /// <c>HUMAN_CODE_WORDS</c>: transitions written before the codes have only a text; the code is found by its words,
    /// the first match wins.
    /// </summary>
    public static readonly IReadOnlyList<(string Code, IReadOnlyList<string> Words)> CodeWords =
    [
        ("denied", ["classifier denied", "classifier blocked", "auto-mode classifier", "permission denied by"]),
        ("paths", ["защищ", "protected"]),
        ("noci", ["ни одной проверки", "проверки ci так и не"]),
        ("rounds", ["лимит раундов"]),
        ("ci", ["ci красный", "упал ci", "ci не "]),
        ("tool", ["json", "opencode", "ревьюер", "таймаут", "tls", "http ", "gh pr ", "gh api", "не ответил"]),
        ("merge", ["не смержен"]),
        ("label", ["needs-human"]),
        ("deps", ["зависим"]),
        ("report", ["отчёт", "без номера pr"]),
        ("stall", ["не двигается"]),
        ("silent", ["закончил ход", "не доведя"]),
        ("session", ["сесси"]),
        ("closed", ["закрыт"]),
    ];

    /// <summary><c>short_reason</c>: the first non-empty line, cut to <paramref name="limit"/> characters with "…".</summary>
    public static string ShortReason(string? text, int limit = 220)
    {
        var line = TextTools.SplitLines(text ?? string.Empty).Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0)
            ?? string.Empty;
        return line.Length <= limit ? line : line[..(limit - 1)].TrimEnd() + "…";
    }
}
