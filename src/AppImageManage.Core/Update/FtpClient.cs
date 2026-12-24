using System.Buffers;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using AppImageManage.Core.Models;
using AppImageManage.Core.Services;

namespace AppImageManage.Core.Update;

/// <summary>
/// Minimal RFC 959 FTP client supporting anonymous login, binary transfers, passive mode and
/// optional HTTP CONNECT / SOCKS5 proxy tunneling. Implemented on TcpClient so it stays NativeAOT
/// friendly and does not depend on the obsolete FtpWebRequest.
/// </summary>
public sealed class FtpClient : IDisposable
{
    private readonly string _host;
    private readonly int _port;
    private readonly Uri _uri;
    private readonly ProxyConfig _proxy;
    private TcpClient? _control;
    private NetworkStream? _controlStream;
    private StreamReader? _reader;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FtpClient(Uri uri, ProxyConfig proxy)
    {
        _uri = uri;
        _host = uri.Host;
        _port = uri.Port > 0 ? uri.Port : 21;
        _proxy = proxy;
    }

    public async Task ConnectAsync(CancellationToken ct)
    {
        var user = string.IsNullOrEmpty(_uri.UserInfo) ? "anonymous" : Uri.UnescapeDataString(_uri.UserInfo.Split(':')[0]);
        var password = "anonymous@";

        _control = await TcpTunnel.ConnectAsync(_host, _port, _proxy, ct);
        _controlStream = _control.GetStream();
        _reader = new StreamReader(_controlStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

        var (code, _) = await ReadResponseAsync(ct);
        if (code != 220) throw new IOException("Unexpected FTP greeting: " + code);

        var (loginCode, _) = await CommandAsync($"USER {user}", ct);
        if (loginCode == 331)
        {
            var (passCode, msg) = await CommandAsync($"PASS {password}", ct);
            if (passCode != 230) throw new IOException($"FTP login failed: {passCode} {msg}");
        }
        else if (loginCode != 230)
        {
            throw new IOException($"FTP login failed: {loginCode}");
        }

        var (typeCode, _) = await CommandAsync("TYPE I", ct);
        if (typeCode != 200) throw new IOException("FTP TYPE I failed: " + typeCode);
    }

    private async Task<(int code, string message)> ReadResponseAsync(CancellationToken ct)
    {
        if (_reader is null) throw new IOException("FTP not connected");
        var first = await _reader.ReadLineAsync(ct) ?? throw new IOException("FTP connection closed");
        if (first.Length < 3 || !int.TryParse(first.AsSpan(0, 3), out var code))
            throw new IOException("Invalid FTP response: " + first);

        var sb = new StringBuilder(first);
        if (first.Length > 3 && first[3] == '-')
        {
            var terminator = code.ToString() + " ";
            while (true)
            {
                var line = await _reader.ReadLineAsync(ct) ?? throw new IOException("FTP connection closed");
                sb.Append('\n').Append(line);
                if (line.StartsWith(terminator, StringComparison.Ordinal)) break;
            }
        }
        return (code, sb.ToString());
    }

    private async Task<(int code, string message)> CommandAsync(string command, CancellationToken ct)
    {
        if (_controlStream is null) throw new IOException("FTP not connected");
        var bytes = Encoding.UTF8.GetBytes(command + "\r\n");
        await _controlStream.WriteAsync(bytes, ct);
        await _controlStream.FlushAsync(ct);
        return await ReadResponseAsync(ct);
    }

    private async Task<TcpClient> OpenPassiveAsync(CancellationToken ct)
    {
        var (epsvCode, epsvMsg) = await CommandAsync("EPSV", ct);
        if (epsvCode == 229)
        {
            var match = Regex.Match(epsvMsg, @"\(\|\|\|(\d+)\|\)");
            if (match.Success)
            {
                var port = int.Parse(match.Groups[1].Value);
                return await TcpTunnel.ConnectAsync(_host, port, _proxy, ct);
            }
        }

        var (pasvCode, pasvMsg) = await CommandAsync("PASV", ct);
        if (pasvCode != 227) throw new IOException("FTP PASV failed: " + pasvMsg);
        var m = Regex.Match(pasvMsg, @"(\d+),(\d+),(\d+),(\d+),(\d+),(\d+)");
        if (!m.Success) throw new IOException("Could not parse PASV response: " + pasvMsg);
        var port2 = int.Parse(m.Groups[5].Value) * 256 + int.Parse(m.Groups[6].Value);
        // Connect back to the control host so NATed servers and proxy tunnels work reliably.
        return await TcpTunnel.ConnectAsync(_host, port2, _proxy, ct);
    }

    public async Task<List<FtpEntry>> ListDirectoryAsync(string path, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var (cwdCode, _) = await CommandAsync("CWD " + path, ct);
            if (cwdCode != 250 && cwdCode != 200) return new List<FtpEntry>();

            using var data = await OpenPassiveAsync(ct);
            var (listCode, _) = await CommandAsync("LIST", ct);
            if (listCode != 150 && listCode != 125)
                throw new IOException("FTP LIST failed: " + listCode);

            using var ms = new MemoryStream();
            var dataStream = data.GetStream();
            await dataStream.CopyToAsync(ms, ct);
            data.Close();
            var (finishCode, finishMsg) = await ReadResponseAsync(ct);
            if (finishCode != 226 && finishCode != 250)
                throw new IOException("FTP LIST transfer failed: " + finishMsg);

            var text = Encoding.UTF8.GetString(ms.ToArray());
            return ParseList(text, path);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static List<FtpEntry> ParseList(string text, string directory)
    {
        var result = new List<FtpEntry>();
        var basePath = "/" + directory.Trim('/');
        if (basePath == "/") basePath = "";

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith("total ", StringComparison.OrdinalIgnoreCase)) continue;

            // Unix style: perms links owner group size month day time/year name...
            var parts = line.Split(' ', 9, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 9) continue;
            var perms = parts[0];
            if (perms.Length < 10) continue;
            if (!long.TryParse(parts[4], out var size)) size = 0;
            var name = parts[8];
            var arrow = name.IndexOf(" -> ", StringComparison.Ordinal);
            if (arrow >= 0) name = name[..arrow];
            var isDir = perms[0] == 'd';
            var isLink = perms[0] == 'l';
            var full = basePath + "/" + name;
            result.Add(new FtpEntry
            {
                Name = name,
                FullPath = full,
                IsDirectory = isDir,
                IsFile = !isDir && !isLink,
                IsSymlink = isLink,
                Size = size,
            });
        }
        return result;
    }

    public async Task<long?> GetSizeAsync(string path, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var (code, message) = await CommandAsync("SIZE " + path, ct);
            if (code != 213) return null;
            var idx = message.IndexOf("213", StringComparison.Ordinal);
            var rest = message[(idx + 3)..].Trim();
            return long.TryParse(rest, out var size) ? size : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DownloadFileAsync(
        string remotePath, string localPath, long totalSize,
        Action<DownloadProgress> progress, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
            using var data = await OpenPassiveAsync(ct);
            var (retrCode, retrMsg) = await CommandAsync("RETR " + remotePath, ct);
            if (retrCode != 150 && retrCode != 125)
                throw new IOException("FTP RETR failed: " + retrMsg);

            var sw = Stopwatch.StartNew();
            var lastReport = TimeSpan.Zero;
            long lastBytes = 0;
            long received = 0;
            var buffer = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                await using var file = new FileStream(localPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                var dataStream = data.GetStream();
                while (true)
                {
                    var read = await dataStream.ReadAsync(buffer.AsMemory(0, 81920), ct);
                    if (read <= 0) break;
                    await file.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    var now = sw.Elapsed;
                    if (now - lastReport >= TimeSpan.FromMilliseconds(100))
                    {
                        var dt = Math.Max((now - lastReport).TotalSeconds, 0.001);
                        var speed = (received - lastBytes) / dt;
                        lastReport = now;
                        lastBytes = received;
                        progress(new DownloadProgress(received, totalSize, speed));
                    }
                }
                await file.FlushAsync(ct);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            data.Close();
            var (finishCode, finishMsg) = await ReadResponseAsync(ct);
            if (finishCode != 226 && finishCode != 250)
                throw new IOException("FTP RETR transfer failed: " + finishMsg);

            if (totalSize > 0 && new FileInfo(localPath).Length < totalSize)
                throw new DownloadInterruptedException();

            progress(new DownloadProgress(received, totalSize, 0));
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        try { _reader?.Dispose(); } catch { /* ignore */ }
        try { _controlStream?.Dispose(); } catch { /* ignore */ }
        try { _control?.Dispose(); } catch { /* ignore */ }
        _control = null;
        _controlStream = null;
        _reader = null;
    }
}

public sealed class FtpEntry
{
    public string Name { get; set; } = "";
    public string FullPath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public bool IsFile { get; set; }
    public bool IsSymlink { get; set; }
    public long Size { get; set; }
}

public static class TcpTunnel
{
    public static async Task<TcpClient> ConnectAsync(string host, int port, ProxyConfig proxy, CancellationToken ct)
    {
        if (!proxy.IsCustom)
        {
            var direct = new TcpClient();
            await direct.ConnectAsync(host, port, ct);
            return direct;
        }

        var proxyUri = HttpNetwork.NormalizeProxyUri(proxy.Url);
        var client = new TcpClient();
        await client.ConnectAsync(proxyUri.Host, proxyUri.Port > 0 ? proxyUri.Port : 1080, ct);
        try
        {
            var stream = client.GetStream();
            if (proxyUri.Scheme == "socks5")
            {
                await Socks5HandshakeAsync(stream, proxyUri, host, port, ct);
            }
            else if (proxyUri.Scheme is "http" or "https")
            {
                await HttpConnectHandshakeAsync(stream, proxyUri, host, port, ct);
            }
            else
            {
                throw new NotSupportedException("FTP proxy supports HTTP CONNECT or SOCKS5 only");
            }
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task Socks5HandshakeAsync(NetworkStream stream, Uri proxyUri, string host, int port, CancellationToken ct)
    {
        var hasAuth = !string.IsNullOrEmpty(proxyUri.UserInfo);
        byte[] greeting = hasAuth ? new byte[] { 5, 2, 0, 2 } : new byte[] { 5, 1, 0 };
        await stream.WriteAsync(greeting, ct);
        var reply = new byte[2];
        await ReadExactAsync(stream, reply, ct);
        if (reply[0] != 5) throw new IOException("Invalid SOCKS5 greeting");
        if (reply[1] == 2)
        {
            if (!hasAuth) throw new IOException("SOCKS5 proxy requires authentication");
            var parts = proxyUri.UserInfo.Split(':', 2);
            var user = Encoding.UTF8.GetBytes(Uri.UnescapeDataString(parts[0]));
            var pass = Encoding.UTF8.GetBytes(parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
            if (user.Length > 255 || pass.Length > 255) throw new IOException("SOCKS5 credentials too long");
            var auth = new byte[3 + user.Length + pass.Length];
            auth[0] = 1;
            auth[1] = (byte)user.Length;
            user.CopyTo(auth, 2);
            auth[2 + user.Length] = (byte)pass.Length;
            pass.CopyTo(auth, 3 + user.Length);
            await stream.WriteAsync(auth, ct);
            var authReply = new byte[2];
            await ReadExactAsync(stream, authReply, ct);
            if (authReply[1] != 0) throw new IOException("SOCKS5 authentication failed");
        }
        else if (reply[1] != 0)
        {
            throw new IOException("SOCKS5 proxy rejected authentication methods");
        }

        var hostBytes = Encoding.UTF8.GetBytes(host);
        var request = new byte[7 + hostBytes.Length];
        request[0] = 5;
        request[1] = 1; // CONNECT
        request[2] = 0;
        request[3] = 3; // domain name
        request[4] = (byte)hostBytes.Length;
        hostBytes.CopyTo(request, 5);
        request[5 + hostBytes.Length] = (byte)(port >> 8);
        request[6 + hostBytes.Length] = (byte)(port & 0xff);
        await stream.WriteAsync(request, ct);

        var header = new byte[4];
        await ReadExactAsync(stream, header, ct);
        if (header[1] != 0) throw new IOException($"SOCKS5 CONNECT failed: {header[1]}");
        var skip = header[3] switch
        {
            1 => 4 + 2,
            3 => 1 + 1 + 2, // length read below
            4 => 16 + 2,
            _ => throw new IOException("Invalid SOCKS5 address type"),
        };
        if (header[3] == 3)
        {
            var len = new byte[1];
            await ReadExactAsync(stream, len, ct);
            skip = len[0] + 2;
        }
        var discard = new byte[skip];
        await ReadExactAsync(stream, discard, ct);
    }

    private static async Task HttpConnectHandshakeAsync(
        NetworkStream stream, Uri proxyUri, string host, int port, CancellationToken ct)
    {
        var target = $"{host}:{port}";
        var sb = new StringBuilder();
        sb.Append($"CONNECT {target} HTTP/1.1\r\nHost: {target}\r\n");
        if (!string.IsNullOrEmpty(proxyUri.UserInfo))
        {
            var creds = Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(proxyUri.UserInfo)));
            sb.Append("Proxy-Authorization: Basic ").Append(creds).Append("\r\n");
        }
        sb.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);

        var buffer = new byte[1];
        var header = new MemoryStream();
        var state = 0;
        while (state < 4)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, 1), ct);
            if (read == 0) throw new IOException("Proxy closed connection");
            var b = buffer[0];
            header.WriteByte(b);
            if (header.Length > 16384) throw new IOException("Proxy response header too large");
            if (state == 0 && b == (byte)'\r') state = 1;
            else if (state == 1 && b == (byte)'\n') state = 2;
            else if (state == 2 && b == (byte)'\r') state = 3;
            else if (state == 3 && b == (byte)'\n') state = 4;
            else state = 0;
        }
        var headerText = Encoding.ASCII.GetString(header.ToArray());
        var statusLine = headerText.Split("\r\n", 2)[0];
        var parts = statusLine.Split(' ', 3);
        if (parts.Length < 2 || !int.TryParse(parts[1], out var status) || status < 200 || status >= 300)
            throw new IOException("HTTP CONNECT failed: " + statusLine);
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read <= 0) throw new IOException("Connection closed");
            offset += read;
        }
    }
}
