using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Aiflow.Server.Panel;

/// <summary>
/// The panel page template, its styles and modules, and the PWA files (embedded from <c>Panel/</c> of this project).
/// The template and the files it references are checked once at startup.
/// </summary>
public sealed partial class PanelAssets
{
    public const string Mode = "__AIFLOW_MODE__";

    public const string Token = "__AIFLOW_TOKEN__";

    public const string Lang = "__AIFLOW_LANG__";

    public const string Nonce = "__AIFLOW_NONCE__";

    /// <summary>The terminal id of a torn-off console window (<c>/terminal/{id}</c>); empty on every other page.</summary>
    public const string Terminal = "__AIFLOW_TERMINAL__";

    private static readonly string[] Placeholders = [Mode, Token, Lang, Nonce, Terminal];

    private const string FontsPrefix = "panel/web/fonts/";

    private const string VendorPrefix = "panel/web/vendor/";

    private const string CssPrefix = "panel/web/css/";

    private const string JsPrefix = "panel/web/js/";

    private static readonly string[] Languages = ["ru", "en"];

    private readonly IReadOnlyDictionary<string, byte[]> _manifests;

    private PanelAssets(string template, byte[] manifest, byte[] icon192, byte[] icon512, IReadOnlyDictionary<string, byte[]> fonts,
        IReadOnlyDictionary<string, byte[]> manifests, IReadOnlyDictionary<string, byte[]> vendor,
        IReadOnlyDictionary<string, byte[]> css, IReadOnlyDictionary<string, byte[]> js)
    {
        Template = template;
        Manifest = manifest;
        Icon192 = icon192;
        Icon512 = icon512;
        Fonts = fonts;
        Vendor = vendor;
        Css = Tagged(css);
        Js = Tagged(js);
        _manifests = manifests;
    }

    /// <summary>A style or module file of the page and its strong ETag (a hash of the content).</summary>
    public sealed record PageFile(byte[] Bytes, string ETag);

    /// <summary>The files of the plugin fonts folder by file name (exact, ordinal). Empty when the folder has none.</summary>
    public IReadOnlyDictionary<string, byte[]> Fonts { get; }

    /// <summary>
    /// The third-party scripts and styles of the panel (<c>Panel/web/vendor/</c>: xterm.js, its fit and WebGL addons, their
    /// licences) by file name (exact, ordinal).
    /// </summary>
    public IReadOnlyDictionary<string, byte[]> Vendor { get; }

    /// <summary>The styles of the page (<c>Panel/web/css/</c>) by file name (exact, ordinal).</summary>
    public IReadOnlyDictionary<string, PageFile> Css { get; }

    /// <summary>The ES modules of the page (<c>Panel/web/js/</c>, entry <c>main.js</c>) by file name (exact, ordinal).</summary>
    public IReadOnlyDictionary<string, PageFile> Js { get; }

    public string Template { get; }

    /// <summary>The manifest of the language given at load (the hub: the language of its options).</summary>
    public byte[] Manifest { get; }

    /// <summary>
    /// The manifest in <paramref name="lang"/> (<c>manifest_json(lang)</c>): the local panel follows a language change
    /// of the service. A language without its own file gets <see cref="Manifest"/>.
    /// </summary>
    public byte[] ManifestOf(string lang) => _manifests.TryGetValue(lang, out var bytes) ? bytes : Manifest;

    public byte[] Icon192 { get; }

    public byte[] Icon512 { get; }

    /// <summary>
    /// Loads the embedded files for <paramref name="lang"/>; throws when the template lacks a placeholder or a style or
    /// module that the template or a module references is not embedded.
    /// </summary>
    public static PanelAssets Load(string lang)
    {
        var assembly = typeof(PanelAssets).Assembly;
        var manifests = Languages.ToDictionary(lg => lg, lg => Read(assembly, $"panel/web/manifest.{lg}.webmanifest"), StringComparer.Ordinal);
        return Create(
            Encoding.UTF8.GetString(Read(assembly, "panel/ui.html")),
            manifests.TryGetValue(lang, out var own) ? own : Read(assembly, $"panel/web/manifest.{lang}.webmanifest"),
            Read(assembly, "panel/web/icon-192.png"),
            Read(assembly, "panel/web/icon-512.png"),
            Folder(assembly, FontsPrefix),
            manifests,
            Folder(assembly, VendorPrefix),
            Folder(assembly, CssPrefix),
            Folder(assembly, JsPrefix));
    }

    /// <summary>
    /// Builds the assets from given files. Throws when the template lacks a placeholder. When <paramref name="css"/> or
    /// <paramref name="js"/> is given, also throws when a <c>css/…</c> or <c>js/…</c> file that the template references, or a
    /// module that a module imports, is not among them.
    /// </summary>
    public static PanelAssets Create(
        string template, byte[] manifest, byte[] icon192, byte[] icon512, IReadOnlyDictionary<string, byte[]>? fonts = null,
        IReadOnlyDictionary<string, byte[]>? manifests = null, IReadOnlyDictionary<string, byte[]>? vendor = null,
        IReadOnlyDictionary<string, byte[]>? css = null, IReadOnlyDictionary<string, byte[]>? js = null)
    {
        foreach (var placeholder in Placeholders)
        {
            if (!template.Contains(placeholder, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The panel page (ui.html) has no {placeholder} placeholder.");
            }
        }

        var empty = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (css is not null || js is not null)
        {
            CheckReferences(template, css ?? empty, js ?? empty);
        }

        return new PanelAssets(
            template, manifest, icon192, icon512, fonts ?? empty, manifests ?? empty, vendor ?? empty, css ?? empty, js ?? empty);
    }

    /// <summary>The <c>css/…</c> and <c>js/…</c> files of the page: in <c>href</c> and <c>src</c> attributes of the template.</summary>
    [GeneratedRegex("""(?:href|src)="(css|js)/([^"]+)"[^>]*>""")]
    private static partial Regex TemplateReference();

    /// <summary>The static imports of a module: <c>import … from "./x.js"</c> and <c>import "./x.js"</c>.</summary>
    [GeneratedRegex("""^\s*(?:import|export)\b[^;"]*?(?:from\s*)?"\./([^"]+)";""", RegexOptions.Multiline)]
    private static partial Regex ModuleImport();

    // a page that loads a missing module fails silently in the browser: the service refuses to start instead
    private static void CheckReferences(string template, IReadOnlyDictionary<string, byte[]> css, IReadOnlyDictionary<string, byte[]> js)
    {
        var missing = new List<string>();
        foreach (Match m in TemplateReference().Matches(template))
        {
            var (folder, file) = (m.Groups[1].Value, m.Groups[2].Value);
            if (!(folder == "css" ? css : js).ContainsKey(file))
            {
                missing.Add($"{folder}/{file} (ui.html)");
            }
        }

        foreach (var (name, bytes) in js)
        {
            foreach (Match m in ModuleImport().Matches(Encoding.UTF8.GetString(bytes)))
            {
                if (!js.ContainsKey(m.Groups[1].Value))
                {
                    missing.Add($"js/{m.Groups[1].Value} (js/{name})");
                }
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"Panel files referenced but not embedded: {string.Join(", ", missing)}.");
        }
    }

    private static Dictionary<string, PageFile> Tagged(IReadOnlyDictionary<string, byte[]> files) => files.ToDictionary(
        f => f.Key, f => new PageFile(f.Value, $"\"{Convert.ToHexStringLower(SHA256.HashData(f.Value))[..32]}\""), StringComparer.Ordinal);

    // the embedded files under one folder, by file name
    private static Dictionary<string, byte[]> Folder(Assembly assembly, string prefix) => assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
        .ToDictionary(name => name[prefix.Length..], name => Read(assembly, name), StringComparer.Ordinal);

    private static byte[] Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded panel file '{name}' is missing.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
