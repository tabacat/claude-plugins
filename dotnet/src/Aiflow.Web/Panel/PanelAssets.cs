using System.Reflection;
using System.Text;

namespace Aiflow.Server.Panel;

/// <summary>
/// The panel page template and the PWA files (embedded from <c>Panel/</c> of this project).
/// The template is checked once at startup.
/// </summary>
public sealed class PanelAssets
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

    private static readonly string[] Languages = ["ru", "en"];

    private readonly IReadOnlyDictionary<string, byte[]> _manifests;

    private PanelAssets(string template, byte[] manifest, byte[] icon192, byte[] icon512, IReadOnlyDictionary<string, byte[]> fonts,
        IReadOnlyDictionary<string, byte[]> manifests, IReadOnlyDictionary<string, byte[]> vendor)
    {
        Template = template;
        Manifest = manifest;
        Icon192 = icon192;
        Icon512 = icon512;
        Fonts = fonts;
        Vendor = vendor;
        _manifests = manifests;
    }

    /// <summary>The files of the plugin fonts folder by file name (exact, ordinal). Empty when the folder has none.</summary>
    public IReadOnlyDictionary<string, byte[]> Fonts { get; }

    /// <summary>
    /// The third-party scripts and styles of the panel (<c>Panel/web/vendor/</c>: xterm.js, its fit and WebGL addons, their
    /// licences) by file name (exact, ordinal).
    /// </summary>
    public IReadOnlyDictionary<string, byte[]> Vendor { get; }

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

    /// <summary>Loads the embedded files for <paramref name="lang"/>; throws when the template lacks a placeholder.</summary>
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
            Folder(assembly, VendorPrefix));
    }

    public static PanelAssets Create(
        string template, byte[] manifest, byte[] icon192, byte[] icon512, IReadOnlyDictionary<string, byte[]>? fonts = null,
        IReadOnlyDictionary<string, byte[]>? manifests = null, IReadOnlyDictionary<string, byte[]>? vendor = null)
    {
        foreach (var placeholder in Placeholders)
        {
            if (!template.Contains(placeholder, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The panel page (ui.html) has no {placeholder} placeholder.");
            }
        }

        return new PanelAssets(
            template, manifest, icon192, icon512, fonts ?? new Dictionary<string, byte[]>(StringComparer.Ordinal),
            manifests ?? new Dictionary<string, byte[]>(StringComparer.Ordinal),
            vendor ?? new Dictionary<string, byte[]>(StringComparer.Ordinal));
    }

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
