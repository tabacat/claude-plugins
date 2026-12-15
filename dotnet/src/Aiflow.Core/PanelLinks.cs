using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// What the panel state needs of the running aiflow service: the address of its panel and whether this installation
/// opens <c>aiflow://</c> addresses. Tests give their own answers.
/// </summary>
public interface IPanelLinks
{
    /// <summary><c>panel_url</c>: <c>http://127.0.0.1:{port}/</c> of the running service, or <c>""</c>.</summary>
    string PanelUrl();

    /// <summary><c>protocol_registered</c>: <c>aiflow://</c> addresses are opened by this installation.</summary>
    bool ProtocolRegistered();
}

/// <summary>
/// The links of the panel (<c>project_key</c>, <c>info</c>, <c>panel_url</c>, <c>task_open_url</c> and
/// <c>protocol_registered</c> of <c>aiflow_service.py</c>).
/// </summary>
public static class PanelLinks
{
    /// <summary><c>APP_SCHEME</c>: the scheme of the addresses the service opens.</summary>
    public const string AppScheme = "aiflow";

    /// <summary><c>PROTOCOL_KEY</c>: the key of the <c>aiflow://</c> scheme in <c>HKCU</c>.</summary>
    public const string ProtocolKey = @"Software\Classes\aiflow";

    /// <summary>
    /// <c>project_key</c>: the first 10 hex digits of SHA-1 over the resolved root, with the case and separators of the
    /// system (<c>os.path.normcase</c>: on Windows lower case and backslashes).
    /// </summary>
    public static string ProjectKey(string root)
    {
        var path = PyPath.Resolve(root);
        if (OperatingSystem.IsWindows())
        {
            path = path.Replace('/', '\\').ToLowerInvariant();
        }

        return Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(path)))[..10];
    }

    /// <summary>
    /// <c>info</c>: the running service: the body of <c>service.lock</c> while its owner is alive, over
    /// <c>service.json</c> when that file has the same pid; <c>null</c> when no service runs.
    /// </summary>
    public static JsonObject? ServiceInfo()
    {
        var home = AiflowPaths.Home();
        var data = new FileLock(Path.Combine(home, "service.lock"), staleMinutes: 0).Data();
        if (data is null || data.Count == 0)
        {
            return null;
        }

        var extra = Py.Or(PyJson.Read(Path.Combine(home, "service.json")), null) as JsonObject ?? [];
        if ((Py.Int(Py.Or(extra["pid"], 0)) ?? 0) != (Py.Int(data["pid"]) ?? 0))
        {
            return data;
        }

        var merged = (JsonObject)extra.DeepClone();
        foreach (var (key, value) in data)
        {
            merged[key] = value?.DeepClone();
        }

        return merged;
    }

    /// <summary><c>panel_url</c>: the address of the panel in <paramref name="info"/>, or <c>""</c> without a port.</summary>
    public static string PanelUrl(JsonObject? info)
    {
        var port = info?["port"];
        return Py.Truthy(port) ? $"http://127.0.0.1:{Py.Str(port)}/" : string.Empty;
    }

    /// <summary>
    /// <c>task_open_url</c>: the link that opens the session of a task. <c>""</c> when the service has no panel port.
    /// With <paramref name="app"/> the service opens it (<c>aiflow://open?…</c>), otherwise the panel (<c>#open=…</c>).
    /// </summary>
    public static string TaskOpenUrl(string key, string tid, string panelUrl, bool app)
    {
        if (panelUrl.Length == 0)
        {
            return string.Empty;
        }

        return app
            ? $"{AppScheme}://open?id={QuotePlus(tid)}&project={QuotePlus(key)}"
            : $"{panelUrl}#open={QuotePlus(tid)}&project={QuotePlus(key)}";
    }

    /// <summary>
    /// <c>protocol_command</c>: what the system runs for an <c>aiflow://</c> address: the windowless Python with
    /// <c>launcher.py</c> of the home and <c>url "%1"</c>. Null when no Python is found.
    /// </summary>
    public static string? ProtocolCommand(string? python = null, string? home = null)
    {
        python ??= PythonLauncher.Current();
        if (python is null)
        {
            return null;
        }

        var launcher = Path.Combine(home ?? AiflowPaths.Home(), "launcher.py");
        return $"\"{PythonLauncher.Windowless(python, OperatingSystem.IsWindows())}\" \"{launcher}\" url \"%1\"";
    }

    /// <summary>The command of <c>aiflow://</c> in <c>HKCU</c> under <paramref name="key"/>, or null. Windows only.</summary>
    public static string? RegisteredCommand(string key = ProtocolKey)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var command = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key + @"\shell\open\command");
            return command?.GetValue(string.Empty) as string;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>protocol_registered</c>: the command of <c>aiflow://</c> in <c>HKCU</c> is <paramref name="expectedCommand"/>.
    /// Windows only; <c>false</c> without a command to compare with.
    /// </summary>
    public static bool ProtocolRegistered(string? expectedCommand) =>
        !string.IsNullOrEmpty(expectedCommand) && RegisteredCommand() == expectedCommand;

    // urllib.parse.quote_plus: letters, digits and "_.-~" stay, a space is "+", the rest is %XX of UTF-8
    private static string QuotePlus(string s)
    {
        var output = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(s))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' or '~')
            {
                output.Append(c);
            }
            else if (c == ' ')
            {
                output.Append('+');
            }
            else
            {
                output.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        return output.ToString();
    }
}

/// <summary>
/// The links of the running service on this machine. <paramref name="expectedCommand"/> is the command the service
/// registers for <c>aiflow://</c>; null: <see cref="DesktopCommands.ExpectedProtocolCommand"/> of this machine (the
/// binary's with the <c>dotnet</c> engine, else the Python launcher's), looked up only when the registry has a command
/// at all (the Python lookup runs a program).
/// </summary>
public sealed class PanelLinksProvider(string? expectedCommand = null) : IPanelLinks
{
    public string PanelUrl() => PanelLinks.PanelUrl(PanelLinks.ServiceInfo());

    public bool ProtocolRegistered() =>
        PanelLinks.RegisteredCommand() is { } registered && registered == (expectedCommand ?? DesktopCommands.ExpectedProtocolCommand());
}
