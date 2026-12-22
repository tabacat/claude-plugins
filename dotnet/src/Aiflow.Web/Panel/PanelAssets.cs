using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Aiflow.Server.Panel;

/// <summary>
/// The panel page and its files (the build of <c>panel/</c> in the root of the repository, embedded by
/// <c>Panel.targets</c>), and the icons and manifests of the installed app (<c>Panel/web/</c> of this project). They are
/// checked once at startup.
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

    private static readonly string[] Languages = ["ru", "en"];

    private readonly IReadOnlyDictionary<string, byte[]> _manifests;

    private PanelAssets(string template, IReadOnlyDictionary<string, byte[]> assets, IReadOnlyDictionary<string, byte[]> licenses,
        byte[] manifest, IReadOnlyDictionary<string, byte[]> manifests, byte[] icon192, byte[] icon512)
    {
        Template = template;
        Assets = assets;
        Licenses = licenses;
        Manifest = manifest;
        _manifests = manifests;
        Icon192 = icon192;
        Icon512 = icon512;
    }

    public string Template { get; }

    /// <summary>The scripts, styles and fonts of the page by file name (exact, ordinal). A name has a hash of the content.</summary>
    public IReadOnlyDictionary<string, byte[]> Assets { get; }

    /// <summary>The licence texts of the fonts and packages in the page by file name (exact, ordinal).</summary>
    public IReadOnlyDictionary<string, byte[]> Licenses { get; }

    /// <summary>The manifest of the language given at load (the hub: the language of its options).</summary>
    public byte[] Manifest { get; }

    /// <summary>
    /// The manifest in <paramref name="lang"/>: the local panel follows a language change of the service. A language without its own file gets <see cref="Manifest"/>.
    /// </summary>
    public byte[] ManifestOf(string lang) => _manifests.TryGetValue(lang, out var bytes) ? bytes : Manifest;

    public byte[] Icon192 { get; }

    public byte[] Icon512 { get; }

    /// <summary>Loads the embedded files for <paramref name="lang"/>; throws when <see cref="Check"/> finds a problem.</summary>
    public static PanelAssets Load(string lang)
    {
        var assembly = typeof(PanelAssets).Assembly;
        var manifests = Languages.ToDictionary(lg => lg, lg => Read(assembly, $"panel/web/manifest.{lg}.webmanifest"), StringComparer.Ordinal);
        var template = Encoding.UTF8.GetString(Read(assembly, "panel/index.html"));
        var assets = Folder(assembly, "panel/assets/");
        Check(template, assets);
        return new PanelAssets(
            template,
            assets,
            Folder(assembly, "panel/licenses/"),
            manifests.TryGetValue(lang, out var own) ? own : Read(assembly, $"panel/web/manifest.{lang}.webmanifest"),
            manifests,
            Read(assembly, "panel/web/icon-192.png"),
            Read(assembly, "panel/web/icon-512.png"));
    }

    /// <summary>
    /// Throws when the page lacks a placeholder, or when the page, a script or a style refers to a file of
    /// <c>/assets/</c> that is not in <paramref name="assets"/>: in the browser such a page would stay empty without a word.
    /// </summary>
    public static void Check(string template, IReadOnlyDictionary<string, byte[]> assets)
    {
        foreach (var placeholder in Placeholders)
        {
            if (!template.Contains(placeholder, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The panel page (index.html) has no {placeholder} placeholder.");
            }
        }

        var texts = assets.Where(asset => Path.GetExtension(asset.Key) is ".js" or ".css")
            .Select(asset => (asset.Key, Text: Encoding.UTF8.GetString(asset.Value)))
            .Prepend((Key: "index.html", Text: template));
        var missing = texts
            .SelectMany(file => AssetReference().Matches(file.Text).Select(match => (file.Key, Asset: match.Groups[1].Value)))
            .Where(reference => !assets.ContainsKey(reference.Asset))
            .Select(reference => $"{reference.Asset} ({reference.Key})")
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException($"Panel files referenced but not embedded: {string.Join(", ", missing)}.");
        }
    }

    /// <summary>
    /// An asset as the build writes it: <c>/assets/x</c> in the page and the styles, <c>"assets/x"</c> in the list of files
    /// that a script loads later, <c>import("./x.js")</c> in the script.
    /// </summary>
    [GeneratedRegex("""(?:["'(/]assets/|import\(["'`]\./)([\w.-]+)""")]
    private static partial Regex AssetReference();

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
