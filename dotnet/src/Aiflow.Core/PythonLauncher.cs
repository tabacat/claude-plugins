using System.Globalization;
using System.Text;

namespace Aiflow.Core;

/// <summary>
/// The Python of the launchers in <c>~/.aiflow</c> (<c>launcher.py</c>, <c>mcp_launcher.py</c>): the autostart, the
/// <c>aiflow://</c> addresses and the terminal command start them with it. Python's service takes its own interpreter
/// (<c>sys.executable</c>); the .NET service looks one up. Also the two helpers that write those files the same as
/// Python: a <c>repr</c> literal of a string and <c>str.format</c> of the templates.
/// </summary>
public static class PythonLauncher
{
    /// <summary>The oldest Python the launchers run on.</summary>
    public static readonly Version Minimum = new(3, 9);

    // prints the interpreter path when it is new enough, else nothing
    private const string Probe = "import sys; print(sys.executable if sys.version_info >= (3, 9) else '')";

    private static readonly Lazy<string?> Found = new(() => Find(ProcessRunner.Default, ProcessRunner.Which, OperatingSystem.IsWindows()));

    /// <summary>The Python of this machine (found once per process), or null.</summary>
    public static string? Current() => Found.Value;

    /// <summary>
    /// The interpreter (<c>python.exe</c> on Windows): on Windows <c>py -3</c> (its <c>sys.executable</c>), else
    /// <c>python</c> on PATH; elsewhere <c>python3</c>, then <c>python</c>. Each must be Python 3.9 or newer. Null: none.
    /// </summary>
    public static string? Find(RunProcess run, Func<string, string?> which, bool windows)
    {
        IEnumerable<string[]> candidates = windows ? [["py", "-3"], ["python"]] : [["python3"], ["python"]];
        foreach (var candidate in candidates)
        {
            if (which(candidate[0]) is not { } exe)
            {
                continue;
            }

            try
            {
                var result = run([exe, .. candidate[1..], "-c", Probe], null, 20, null);
                var path = result.Stdout.Trim();
                if (result.ExitCode == 0 && path.Length > 0 && File.Exists(path))
                {
                    return path;
                }
            }
            // ProcessRunner.Default turns a missing file and a timeout into AiflowError
            catch (Exception e) when (e is AiflowError or IOException or RunTimeoutException or InvalidOperationException
                or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {
                // this one does not run: the next
            }
        }

        return null;
    }

    /// <summary><c>_python(windowless=True)</c>: on Windows <c>pythonw.exe</c> next to <paramref name="python"/> when it exists.</summary>
    public static string Windowless(string python, bool windows)
    {
        var pythonw = Path.Combine(Path.GetDirectoryName(python) ?? string.Empty, "pythonw.exe");
        return windows && File.Exists(pythonw) ? pythonw : python;
    }

    /// <summary><c>_console_python</c>: <c>python.exe</c> next to a <c>pythonw.exe</c> when it exists.</summary>
    public static string Console(string python)
    {
        var console = Path.Combine(Path.GetDirectoryName(python) ?? string.Empty, "python.exe");
        return string.Equals(Path.GetFileName(python), "pythonw.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(console)
            ? console
            : python;
    }

    /// <summary>The error when no Python is found (autostart, <c>aiflow app</c>, the address registration).</summary>
    public static AiflowError Missing() => new(Lang.L(
        "не найден Python 3.9 или новее: запускалка aiflow в ~/.aiflow работает на нём (python.org)",
        "Python 3.9 or newer is not found: the aiflow launcher in ~/.aiflow runs on it (python.org)"));

    /// <summary>
    /// <c>repr(str)</c> of Python 3: single quotes unless the text has a single quote and no double one; backslash, the
    /// quote, <c>\n</c>, <c>\r</c>, <c>\t</c> escaped; characters that Python does not print as they are (controls,
    /// format characters, separators other than the space, unassigned and private ones) as <c>\xNN</c>, <c>\uNNNN</c> or
    /// <c>\UNNNNNNNN</c>.
    /// </summary>
    public static string Repr(string value)
    {
        var quote = value.Contains('\'', StringComparison.Ordinal) && !value.Contains('"', StringComparison.Ordinal) ? '"' : '\'';
        var output = new StringBuilder().Append(quote);
        foreach (var rune in value.EnumerateRunes())
        {
            var code = rune.Value;
            if (code == quote || code == '\\')
            {
                output.Append('\\').Append((char)code);
            }
            else if (code == '\n')
            {
                output.Append("\\n");
            }
            else if (code == '\r')
            {
                output.Append("\\r");
            }
            else if (code == '\t')
            {
                output.Append("\\t");
            }
            else if (Printable(rune))
            {
                output.Append(rune.ToString());
            }
            else if (code < 0x100)
            {
                output.Append("\\x").Append(code.ToString("x2", CultureInfo.InvariantCulture));
            }
            else if (code < 0x10000)
            {
                output.Append("\\u").Append(code.ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                output.Append("\\U").Append(code.ToString("x8", CultureInfo.InvariantCulture));
            }
        }

        return output.Append(quote).ToString();
    }

    /// <summary>
    /// <c>str.format</c> of the launcher templates: <c>{{</c> and <c>}}</c> are braces, <c>{name!r}</c> is
    /// <see cref="Repr"/> of the value and <c>{name}</c> the value itself. A name without a value throws.
    /// </summary>
    public static string Format(string template, IReadOnlyDictionary<string, string> values)
    {
        var output = new StringBuilder(template.Length);
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c is '{' or '}' && i + 1 < template.Length && template[i + 1] == c)
            {
                output.Append(c);
                i++;
                continue;
            }

            if (c == '}')
            {
                throw new FormatException("single '}' in the template");
            }

            if (c != '{')
            {
                output.Append(c);
                continue;
            }

            var end = template.IndexOf('}', i + 1);
            if (end < 0)
            {
                throw new FormatException("single '{' in the template");
            }

            var field = template[(i + 1)..end];
            var repr = field.EndsWith("!r", StringComparison.Ordinal);
            var name = repr ? field[..^2] : field;
            if (!values.TryGetValue(name, out var value))
            {
                throw new KeyNotFoundException($"no value for {{{name}}} in the template");
            }

            output.Append(repr ? Repr(value) : value);
            i = end;
        }

        return output.ToString();
    }

    // str.isprintable of one character: not Other (Cc, Cf, Cs, Co, Cn) and not a separator except the ASCII space
    private static bool Printable(Rune rune)
    {
        if (rune.Value == ' ')
        {
            return true;
        }

        return Rune.GetUnicodeCategory(rune) switch
        {
            UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator => false,
            _ => true,
        };
    }
}
