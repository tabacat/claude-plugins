using System.ComponentModel;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Service.Desktop;

/// <summary>
/// <c>_Models</c> of <c>aiflow_ui.py</c>: the models of <c>opencode models</c> in the project folder, cached for
/// <see cref="Ttl"/> seconds (the command runs several seconds). The program, its run and the clock come from
/// <paramref name="seams"/>.
/// </summary>
public sealed partial class OpencodeModels(string root, ServiceSeams seams)
{
    /// <summary><c>MODELS_TTL</c>: seconds the list is kept.</summary>
    public const int Ttl = 600;

    private readonly Lock _gate = new();
    private List<string> _items = [];
    private string _error = string.Empty;
    private DateTimeOffset? _at;

    /// <summary>
    /// <c>get</c>: the sorted models and the error of the last load (empty when it went through). Loads when there is no
    /// list yet, it is older than <see cref="Ttl"/>, or <paramref name="refresh"/>.
    /// </summary>
    public (List<string> Items, string Error) Get(bool refresh = false)
    {
        lock (_gate)
        {
            var now = seams.Clock.GetUtcNow();
            if (refresh || _at is null || (now - _at.Value).TotalSeconds > Ttl)
            {
                (_items, _error) = Load();
                _at = now;
            }

            return ([.. _items], _error);
        }
    }

    /// <summary>
    /// <c>MODEL_RE</c>: <c>provider/model</c>, as <c>opencode models</c> prints it; an empty value is the default model of
    /// the opencode config.
    /// </summary>
    [GeneratedRegex(@"^[A-Za-z0-9][\w.\-]*/[\w.:@+\-/]+$")]
    public static partial Regex ModelRegex();

    private (List<string>, string) Load()
    {
        var exe = seams.OpencodeExe();
        if (string.IsNullOrEmpty(exe))
        {
            return ([], Lang.L("opencode не найден", "opencode is not found"));
        }

        ProcessResult p;
        try
        {
            p = seams.Run([exe, "models"], root, 90, null);
        }
        catch (Exception e) when (e is AiflowError or FileNotFoundException or RunTimeoutException or Win32Exception)
        {
            return ([], e.Message);
        }

        var lines = TextTools.SplitLines(p.Stdout ?? string.Empty).Select(x => AnsiRegex().Replace(x, string.Empty).Trim());
        var items = lines.Where(x => ModelRegex().IsMatch(x)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (p.ExitCode != 0 && items.Count == 0)
        {
            var text = AnsiRegex().Replace((string.IsNullOrEmpty(p.Stderr) ? p.Stdout ?? string.Empty : p.Stderr).Trim(), string.Empty);
            var tail = text.Length > 300 ? text[^300..] : text;
            return ([], Lang.L($"opencode models завершился с ошибкой: {tail}", $"opencode models failed: {tail}"));
        }

        return (items, string.Empty);
    }

    /// <summary><c>ANSI_RE</c>: the colour codes of a terminal.</summary>
    [GeneratedRegex(@"\x1b\[[0-9;]*m")]
    private static partial Regex AnsiRegex();
}
