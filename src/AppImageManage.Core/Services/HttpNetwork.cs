using System.Net;
using System.Net.Http.Headers;

namespace AppImageManage.Core.Services;

public static class HttpNetwork
{
    public const string UserAgent = "AppImageManage/0.1-beta (Avalonia; AOT)";

    public static HttpClient CreateClient(ProxyConfig proxy)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(3),
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(20),
        };

        if (proxy.IsNone)
        {
            handler.UseProxy = false;
            handler.Proxy = null;
        }
        else if (proxy.IsCustom)
        {
            try
            {
                var uri = NormalizeProxyUri(proxy.Url);
                var webProxy = new WebProxy(uri);
                if (!string.IsNullOrEmpty(uri.UserInfo))
                {
                    var parts = uri.UserInfo.Split(':', 2);
                    webProxy.Credentials = new NetworkCredential(
                        Uri.UnescapeDataString(parts[0]),
                        parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
                }
                handler.UseProxy = true;
                handler.Proxy = webProxy;
            }
            catch (Exception ex)
            {
                Log.Warn($"Invalid proxy URL '{proxy.Url}', falling back to system proxy: {ex.Message}");
                handler.UseProxy = true;
                handler.Proxy = HttpClient.DefaultProxy;
            }
        }
        else
        {
            handler.UseProxy = true;
            handler.Proxy = HttpClient.DefaultProxy;
        }

        var client = new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        return client;
    }

    public static Uri NormalizeProxyUri(string raw)
    {
        var value = raw.Trim();
        if (!value.Contains("://", StringComparison.Ordinal))
            value = "http://" + value;
        var uri = new Uri(value);
        if (uri.Scheme is not ("http" or "https" or "socks4" or "socks4a" or "socks5" or "socks5h"))
            throw new FormatException($"Unsupported proxy scheme: {uri.Scheme}");
        if (uri.Scheme == "socks5h")
        {
            var builder = new UriBuilder(uri) { Scheme = "socks5" };
            uri = builder.Uri;
        }
        return uri;
    }

    public static bool IsValidProxyUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            NormalizeProxyUri(raw);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> CheckInternetAsync(ProxyConfig proxy, CancellationToken ct = default)
    {
        using var client = CreateClient(proxy);
        string[] urls =
        [
            "https://fedoraproject.org/static/hotspot.txt",
            "http://fedoraproject.org/static/hotspot.txt",
        ];
        foreach (var url in urls)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if ((int)response.StatusCode < 400) return true;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Log.Debug("Connectivity probe failed: " + ex.Message);
            }
        }
        Log.Warn("No internet connection detected");
        return false;
    }

    public static async Task<string> GetStringAsync(HttpClient client, string url, CancellationToken ct = default, int timeoutSeconds = 30)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(timeout.Token);
    }

    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpRequestMessage request, CancellationToken ct = default, int timeoutSeconds = 30)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
    }

    public static ProxyConfig FromEnvironmentForDisplay()
    {
        try
        {
            var p = HttpClient.DefaultProxy;
            return new ProxyConfig("system", "");
        }
        catch
        {
            return new ProxyConfig("system", "");
        }
    }
}
