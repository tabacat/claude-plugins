using System.Reflection;
using System.Text;

namespace Aiflow.Server.Panel;

/// <summary>
/// The panel page template and the PWA files of the plugin (embedded from <c>plugins/aiflow/</c> of the same commit).
/// The template is checked once at startup.
/// </summary>
public sealed class PanelAssets
{
    public const string Mode = "__AIFLOW_MODE__";

    public const string Token = "__AIFLOW_TOKEN__";

    public const string Lang = "__AIFLOW_LANG__";

    public const string Nonce = "__AIFLOW_NONCE__";

    private static readonly string[] Placeholders = [Mode, Token, Lang, Nonce];

    private const string FontsPrefix = "panel/web/fonts/";

    private PanelAssets(string template, byte[] manifest, byte[] icon192, byte[] icon512, IReadOnlyDictionary<string, byte[]> fonts)
    {
        Template = template;
        Manifest = manifest;
        Icon192 = icon192;
        Icon512 = icon512;
        Fonts = fonts;
    }

    /// <summary>The files of the plugin fonts folder by file name (exact, ordinal). Empty when the folder has none.</summary>
    public IReadOnlyDictionary<string, byte[]> Fonts { get; }

    public string Template { get; }

    /// <summary>The manifest of the service language.</summary>
    public byte[] Manifest { get; }

    public byte[] Icon192 { get; }

    public byte[] Icon512 { get; }

    /// <summary>Loads the embedded files for <paramref name="lang"/>; throws when the template lacks a placeholder.</summary>
    public static PanelAssets Load(string lang)
    {
        var assembly = typeof(PanelAssets).Assembly;
        return Create(
            Encoding.UTF8.GetString(Read(assembly, "panel/ui.html")),
            Read(assembly, $"panel/web/manifest.{lang}.webmanifest"),
            Read(assembly, "panel/web/icon-192.png"),
            Read(assembly, "panel/web/icon-512.png"),
            assembly.GetManifestResourceNames()
                .Where(name => name.StartsWith(FontsPrefix, StringComparison.Ordinal))
                .ToDictionary(name => name[FontsPrefix.Length..], name => Read(assembly, name), StringComparer.Ordinal));
    }

    public static PanelAssets Create(
        string template, byte[] manifest, byte[] icon192, byte[] icon512, IReadOnlyDictionary<string, byte[]>? fonts = null)
    {
        foreach (var placeholder in Placeholders)
        {
            if (!template.Contains(placeholder, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"The panel page (ui.html) has no {placeholder} placeholder.");
            }
        }

        return new PanelAssets(
            template, manifest, icon192, icon512, fonts ?? new Dictionary<string, byte[]>(StringComparer.Ordinal));
    }

    private static byte[] Read(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded panel file '{name}' is missing.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
