using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Aiflow.Server.Modes;

/// <summary>
/// The sign-in of a browser to the local panel: a one-time link (<see cref="Link"/>) gives the browser a cookie, and the
/// page and the read routes ask for it (<see cref="LocalAuth"/>). Everything is made of the panel token, so any process
/// of the user can make a link: the service, <c>aiflow ui</c>, the panel of one project. Neither the code nor the cookie
/// holds the token. A new token ends every sign-in.
/// </summary>
/// <param name="token">The panel token.</param>
/// <param name="clock">The clock of the codes; null: the system one.</param>
/// <param name="used">The used codes; null: those of this process (<see cref="UsedCodes.Shared"/>).</param>
public sealed class PanelSignIn(string token, TimeProvider? clock = null, UsedCodes? used = null)
{
    /// <summary>The address of the sign-in: <c>/signin?code=…</c>.</summary>
    public const string Path = "/signin";

    /// <summary>How long a link works.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>How long a browser stays signed in after it last loaded the panel (the longest a browser keeps a cookie).</summary>
    public static readonly TimeSpan CookieAge = TimeSpan.FromDays(400);

    private readonly byte[] _key = Encoding.UTF8.GetBytes(token);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly UsedCodes _used = used ?? UsedCodes.Shared;

    /// <summary>The cookie of this token: the panels of two aiflow homes keep their own one, a new port keeps the sign-in.</summary>
    public string CookieName { get; } =
        "aiflow_panel_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..8];

    /// <summary>
    /// A new one-time code for the panel on <paramref name="port"/>: <c>&lt;expiry&gt;.&lt;nonce&gt;.&lt;signature&gt;</c>,
    /// the expiry in Unix milliseconds.
    /// </summary>
    public string Code(int port)
    {
        // + 1: rounded up, a code is never older than the moment it was made
        var expiry = (_clock.GetUtcNow() + Lifetime).ToUnixTimeMilliseconds() + 1;
        var body = $"{expiry.ToString(CultureInfo.InvariantCulture)}.{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16))}";
        return $"{body}.{Sign(port, body)}";
    }

    /// <summary>Uses a code on the panel of <paramref name="port"/>: true once, for a code of this panel that is not out of date.</summary>
    public bool TryUse(string code, int port)
    {
        var parts = code.Split('.');
        if (parts.Length != 3 || !Same(parts[2], Sign(port, $"{parts[0]}.{parts[1]}"))
            || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var expiry))
        {
            return false;
        }

        var expires = DateTimeOffset.FromUnixTimeMilliseconds(expiry);
        return _used.TryUse(parts[1], expires - Lifetime, expires);
    }

    /// <summary>
    /// The sign-in link of a panel page <c>http://127.0.0.1:&lt;port&gt;/</c>, its <c>#…</c> kept at the end. Any other
    /// address, a ready link too, comes back unchanged.
    /// </summary>
    public string Link(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttp || !LocalAuth.HostOk(u.Host)
            || u.AbsolutePath != "/" || u.Query.Length > 0 || u.UserInfo.Length > 0)
        {
            return url;
        }

        var hash = url.IndexOf('#', StringComparison.Ordinal);
        return $"http://{IPAddress.Loopback}:{u.Port}{Path}?code={Code(u.Port)}{(hash < 0 ? string.Empty : url[hash..])}";
    }

    /// <summary>The address is a ready sign-in link.</summary>
    public static bool IsLink(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.AbsolutePath == Path;

    /// <summary>The request carries the cookie of a signed-in browser.</summary>
    public bool SignedIn(HttpRequest request) => request.Cookies[CookieName] is { } given && Same(given, CookieValue());

    /// <summary>Signs the browser in, or keeps its sign-in for the next <see cref="CookieAge"/>.</summary>
    public void SetCookie(HttpResponse response) => response.Cookies.Append(CookieName, CookieValue(), new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        MaxAge = CookieAge,
    });

    private string CookieValue() => Mac("aiflow panel cookie");

    private string Sign(int port, string body) => Mac($"aiflow panel sign-in\n{port.ToString(CultureInfo.InvariantCulture)}\n{body}");

    private string Mac(string text) => Base64Url.EncodeToString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(text)));

    private static bool Same(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
}

/// <summary>
/// The sign-in codes that a process has used, in memory until it ends: a few bytes for each sign-in, and a clock of the
/// machine that is set back changes nothing. The list starts with the process: a code made before that is refused,
/// because nobody remembers whether it was used.
/// </summary>
public sealed class UsedCodes(TimeProvider? clock = null)
{
    // a code of the future: the clock of the machine was set back after it was made
    private static readonly TimeSpan Ahead = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly long _started = (clock ?? TimeProvider.System).GetTimestamp();
    private readonly HashSet<string> _nonces = new(StringComparer.Ordinal);

    /// <summary>The codes used in this process, for all its panels and across a change of the port.</summary>
    public static UsedCodes Shared { get; } = new();

    /// <summary>Marks the code as used; false: used already, out of date or made before the start of this list.</summary>
    public bool TryUse(string nonce, DateTimeOffset made, DateTimeOffset expires)
    {
        lock (_nonces)
        {
            var now = _clock.GetUtcNow();
            // the age against the monotonic time since the start: a changed clock of the machine does not matter
            return now < expires && made - now <= Ahead && now - made <= _clock.GetElapsedTime(_started) && _nonces.Add(nonce);
        }
    }
}
