using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Node;

/// <summary><c>NetError</c>: the server cannot be reached (network, TLS, timeout).</summary>
public sealed class NetError(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The HTTP part of the node (<c>_loopback</c>, <c>normalize_origin</c>, <c>ssl_context</c>, <c>request</c>,
/// <c>_error_text</c> of <c>aiflow_node.py</c>). TLS always checks the certificate and the host name; a private root
/// is given by <c>SSL_CERT_FILE</c> or <c>SSL_CERT_DIR</c>, and the check cannot be turned off.
/// </summary>
public static class NodeHttp
{
    /// <summary><c>PROTOCOL</c>: the version of the node protocol.</summary>
    public const string Protocol = "1";

    private static readonly ConcurrentDictionary<(string?, string?), HttpClient> Clients = new();

    /// <summary><c>_loopback</c>: <c>localhost</c> or a loopback IP address.</summary>
    public static bool Loopback(string host) =>
        host == "localhost" || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));

    /// <summary>
    /// <c>normalize_origin</c>: <c>scheme://host[:port]</c> without a path; the host in lower case, an IPv6 host in
    /// brackets, the default port dropped. https is needed; http only for an address of this machine.
    /// </summary>
    public static string NormalizeOrigin(string? text)
    {
        var value = (text ?? string.Empty).Trim();
        var cut = value.IndexOf("://", StringComparison.Ordinal);
        var scheme = cut > 0 ? value[..cut].ToLowerInvariant() : string.Empty;
        var rest = cut > 0 ? value[(cut + 3)..] : string.Empty;
        if (scheme is not ("https" or "http") || rest.Length == 0 || rest[0] is '/' or '?' or '#')
        {
            throw new AiflowError(L("адрес сервера: нужен https://хост[:порт]", "server address: https://host[:port] is needed"));
        }

        Uri uri;
        try
        {
            uri = new Uri(value, UriKind.Absolute);
        }
        catch (UriFormatException e)
        {
            throw new AiflowError(L($"адрес сервера: {e.Message}", $"server address: {e.Message}"));
        }

        var host = uri.Host.Trim('[', ']').ToLowerInvariant();
        if (host.Length == 0)
        {
            throw new AiflowError(L("адрес сервера: нужен https://хост[:порт]", "server address: https://host[:port] is needed"));
        }

        if (scheme == "http" && !Loopback(host))
        {
            throw new AiflowError(L("адрес сервера: http — только для этой машины (localhost), иначе https",
                "server address: http only for this machine (localhost), https otherwise"));
        }

        if (host.Contains(':', StringComparison.Ordinal))
        {
            host = $"[{host}]";
        }

        if (uri.Port > 0 && uri.Port != (scheme == "https" ? 443 : 80))
        {
            host = $"{host}:{uri.Port}";
        }

        return $"{scheme}://{host}";
    }

    /// <summary>
    /// <c>request</c>: → (the HTTP status, the parsed JSON, <c>{"raw": …}</c> for a body that is not JSON, or null for
    /// no body). Any status is an answer; the network, TLS and a timeout throw <see cref="NetError"/>.
    /// </summary>
    public static (int Code, JsonNode? Data) Request(
        string method, string origin, string path, JsonNode? body = null, string? token = null, bool compress = false,
        double timeout = 30)
    {
        HttpRequestMessage request;
        try
        {
            request = new HttpRequestMessage(new HttpMethod(method), origin + path);
        }
        catch (Exception e) when (e is UriFormatException or InvalidOperationException or ArgumentException)
        {
            // urllib's ValueError of a bad address is a NetError too
            throw new NetError(e.Message, e);
        }

        using var owned = request;
        request.Headers.TryAddWithoutValidation("X-Aiflow-Protocol", Protocol);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Headers.TryAddWithoutValidation("User-Agent", $"aiflow/{BuildInfo.Current}");
        if (body is not null)
        {
            var data = Encoding.UTF8.GetBytes(AiflowJson.Line(body));
            if (compress)
            {
                using var buffer = new MemoryStream();
                using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal, leaveOpen: true))
                {
                    gzip.Write(data);
                }

                data = buffer.ToArray();
            }

            request.Content = new ByteArrayContent(data);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            if (compress)
            {
                request.Content.Headers.ContentEncoding.Add("gzip");
            }
        }

        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        try
        {
            using var response = Client().Send(request, HttpCompletionOption.ResponseContentRead, cts.Token);
            using var stream = response.Content.ReadAsStream(cts.Token);
            using var raw = new MemoryStream();
            stream.CopyTo(raw);
            return ((int)response.StatusCode, Parse(raw.ToArray()));
        }
        catch (OperationCanceledException e)
        {
            throw new NetError("timed out", e);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or AuthenticationException
            or InvalidOperationException or UriFormatException)
        {
            throw new NetError(Reason(e), e);
        }
    }

    /// <summary><c>_error_text</c>: <c>HTTP 400: invalid_challenge message</c>, or <c>HTTP 400</c>.</summary>
    public static string ErrorText(int code, JsonNode? data)
    {
        if (data is not JsonObject o)
        {
            return $"HTTP {code}";
        }

        var error = JsonRead.Truthy(o["error"]) ? JsonRead.Str(o["error"]) : string.Empty;
        var detail = JsonRead.Or(o["message"], o["raw"]) is { } d && JsonRead.Truthy(d) ? JsonRead.Str(d) : string.Empty;
        return $"HTTP {code}: {error} {detail}".Trim();
    }

    /// <summary>
    /// The certificate check of <c>ssl.create_default_context()</c>: the system roots, and the certificates of
    /// <c>SSL_CERT_FILE</c> and <c>SSL_CERT_DIR</c> as more roots. A wrong host name is never accepted.
    /// </summary>
    public static bool CertificateOk(X509Certificate2? certificate, SslPolicyErrors errors, X509Certificate2Collection roots)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is null || roots.Count == 0)
        {
            return false;
        }

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(certificate);
    }

    /// <summary>The certificates of <c>SSL_CERT_FILE</c> and of the files in <c>SSL_CERT_DIR</c>; unreadable ones are skipped.</summary>
    public static X509Certificate2Collection ExtraRoots(string? file, string? dir)
    {
        var roots = new X509Certificate2Collection();
        var files = new List<string>();
        if (!string.IsNullOrEmpty(file))
        {
            files.Add(file);
        }

        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            files.AddRange(Directory.GetFiles(dir));
        }

        foreach (var path in files)
        {
            try
            {
                roots.ImportFromPemFile(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException
                or ArgumentException)
            {
            }
        }

        return roots;
    }

    private static HttpClient Client()
    {
        var key = (Environment.GetEnvironmentVariable("SSL_CERT_FILE"), Environment.GetEnvironmentVariable("SSL_CERT_DIR"));
        return Clients.GetOrAdd(key, k =>
        {
            var roots = ExtraRoots(k.Item1, k.Item2);
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseProxy = true,
                SslOptions = new SslClientAuthenticationOptions
                {
                    RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                        CertificateOk(certificate as X509Certificate2, errors, roots),
                },
            };
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        });
    }

    private static JsonNode? Parse(byte[] raw)
    {
        if (raw.Length == 0)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(raw);
        try
        {
            return AiflowJson.Parse(text);
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            return new JsonObject { ["raw"] = NodeFiles.Cut(text, 300) };
        }
    }

    private static string Reason(Exception e)
    {
        var inner = e;
        while (inner.InnerException is { } next)
        {
            inner = next;
        }

        return inner == e || string.IsNullOrEmpty(inner.Message) ? e.Message : $"{e.Message} ({inner.Message})";
    }
}
