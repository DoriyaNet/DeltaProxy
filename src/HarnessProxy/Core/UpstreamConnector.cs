using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HarnessProxy.Core;

/// <summary>通过上游 SOCKS5 / HTTP 代理建立到目标主机的 TCP 隧道。</summary>
public static class UpstreamConnector
{
    public static async Task<TcpClient> ConnectAsync(ProxySettings proxy, string host, int port, CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));

            try
            {
                await client.ConnectAsync(proxy.Host, proxy.Port, timeout.Token);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                throw new IOException($"无法连接到本地代理 {proxy.Host}:{proxy.Port}，请确认代理软件已启动（{ex.Message}）", ex);
            }

            var stream = client.GetStream();
            if (proxy.Type == ProxyType.Socks5)
                await Socks5HandshakeAsync(stream, proxy, host, port, timeout.Token);
            else
                await HttpConnectAsync(stream, proxy, host, port, timeout.Token);

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>通过上游代理建立流连接（释放流时同步关闭底层 TcpClient）。</summary>
    public static async Task<Stream> ConnectStreamAsync(ProxySettings proxy, string host, int port, CancellationToken ct)
    {
        var client = await ConnectAsync(proxy, host, port, ct);
        return new OwnedTcpStream(client);
    }

    private sealed class OwnedTcpStream : Stream
    {
        private readonly TcpClient _client;
        private readonly NetworkStream _inner;

        public OwnedTcpStream(TcpClient client)
        {
            _client = client;
            _inner = client.GetStream();
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => _inner.CanSeek;
        public override bool CanWrite => _inner.CanWrite;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => _inner.Position = value; }
        public override void Flush() => _inner.Flush();
        public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => _inner.Read(buffer);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.ReadAsync(buffer, offset, count, ct);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) => _inner.ReadAsync(buffer, ct);
        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);
        public override void SetLength(long value) => _inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => _inner.Write(buffer);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => _inner.WriteAsync(buffer, offset, count, ct);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) => _inner.WriteAsync(buffer, ct);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
                _client.Dispose();
            }
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            await _inner.DisposeAsync();
            _client.Dispose();
            await base.DisposeAsync();
        }
    }

    private static async Task Socks5HandshakeAsync(NetworkStream s, ProxySettings proxy, string host, int port, CancellationToken ct)
    {
        // 1. 方法协商
        byte[] greet = proxy.HasCredentials ? new byte[] { 5, 2, 0, 2 } : new byte[] { 5, 1, 0 };
        await s.WriteAsync(greet, ct);
        var resp = await ReadExactAsync(s, 2, ct);
        if (resp[0] != 5) throw new IOException("上游不是 SOCKS5 代理（协议版本不匹配），请检查代理类型");

        if (resp[1] == 2)
        {
            // 2. 用户名/密码认证 (RFC 1929)
            var u = Encoding.UTF8.GetBytes(proxy.Username ?? "");
            var p = Encoding.UTF8.GetBytes(proxy.Password ?? "");
            if (u.Length > 255 || p.Length > 255) throw new IOException("SOCKS5 用户名或密码过长");
            var auth = new byte[3 + u.Length + p.Length];
            auth[0] = 1;
            auth[1] = (byte)u.Length;
            u.CopyTo(auth, 2);
            auth[2 + u.Length] = (byte)p.Length;
            p.CopyTo(auth, 3 + u.Length);
            await s.WriteAsync(auth, ct);
            var ar = await ReadExactAsync(s, 2, ct);
            if (ar[1] != 0) throw new IOException("SOCKS5 认证失败，请检查用户名和密码");
        }
        else if (resp[1] == 0xFF)
        {
            throw new IOException("SOCKS5 代理拒绝了所有认证方式（可能需要用户名密码）");
        }
        else if (resp[1] != 0)
        {
            throw new IOException($"SOCKS5 代理选择了不支持的认证方式 0x{resp[1]:X2}");
        }

        // 3. CONNECT，使用域名方式（ATYP=3），让代理端远程解析 DNS，避免被本机 hosts 劫持
        var hostBytes = Encoding.ASCII.GetBytes(host);
        var req = new byte[7 + hostBytes.Length];
        req[0] = 5; req[1] = 1; req[2] = 0; req[3] = 3;
        req[4] = (byte)hostBytes.Length;
        hostBytes.CopyTo(req, 5);
        BinaryPrimitives.WriteUInt16BigEndian(req.AsSpan(5 + hostBytes.Length), (ushort)port);
        await s.WriteAsync(req, ct);

        var head = await ReadExactAsync(s, 4, ct);
        if (head[1] != 0) throw new IOException($"SOCKS5 连接 {host}:{port} 失败：{Socks5Error(head[1])}");
        int skip = head[3] switch
        {
            1 => 4,
            4 => 16,
            3 => (await ReadExactAsync(s, 1, ct))[0],
            _ => throw new IOException("SOCKS5 响应地址类型无效"),
        };
        await ReadExactAsync(s, skip + 2, ct);
    }

    private static string Socks5Error(byte code) => code switch
    {
        1 => "代理服务器内部错误",
        2 => "规则不允许该连接",
        3 => "网络不可达",
        4 => "主机不可达",
        5 => "连接被拒绝",
        6 => "TTL 过期",
        7 => "不支持的命令",
        8 => "不支持的地址类型",
        _ => $"错误码 0x{code:X2}",
    };

    private static async Task HttpConnectAsync(NetworkStream s, ProxySettings proxy, string host, int port, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"CONNECT {host}:{port} HTTP/1.1\r\n");
        sb.Append($"Host: {host}:{port}\r\n");
        sb.Append("Proxy-Connection: Keep-Alive\r\n");
        sb.Append("User-Agent: HarnessProxy/1.0\r\n");
        if (proxy.HasCredentials)
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{proxy.Username}:{proxy.Password}"));
            sb.Append($"Proxy-Authorization: Basic {token}\r\n");
        }
        sb.Append("\r\n");
        await s.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);

        // 逐字节读取响应头，避免吞掉隧道中的后续数据
        var header = new List<byte>(256);
        var one = new byte[1];
        while (true)
        {
            int n = await s.ReadAsync(one, ct);
            if (n == 0) throw new IOException("HTTP 代理在握手期间关闭了连接");
            header.Add(one[0]);
            int c = header.Count;
            if (c >= 4 && header[c - 4] == '\r' && header[c - 3] == '\n' && header[c - 2] == '\r' && header[c - 1] == '\n') break;
            if (c > 16 * 1024) throw new IOException("HTTP 代理响应头过长");
        }

        var text = Encoding.ASCII.GetString(header.ToArray());
        var statusLine = text.Split("\r\n")[0];
        var parts = statusLine.Split(' ', 3);
        if (parts.Length < 2 || !parts[0].StartsWith("HTTP/", StringComparison.Ordinal))
            throw new IOException("上游不是 HTTP 代理（响应无效），请检查代理类型");
        if (parts[1] == "407") throw new IOException("HTTP 代理需要认证（407），请填写用户名和密码");
        if (parts[1] != "200") throw new IOException($"HTTP 代理 CONNECT 失败：{statusLine}");
    }

    internal static async Task<byte[]> ReadExactAsync(Stream s, int count, CancellationToken ct)
    {
        var buf = new byte[count];
        await s.ReadExactlyAsync(buf, ct);
        return buf;
    }

    /// <summary>检测本机某端口是否在监听。</summary>
    public static async Task<bool> IsPortOpenAsync(string host, int port, int timeoutMs = 400)
    {
        try
        {
            using var c = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            await c.ConnectAsync(host, port, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>探测某端口是 SOCKS5 还是 HTTP 代理。</summary>
    public static async Task<ProxyType?> ProbeProxyTypeAsync(string host, int port)
    {
        // 先试 SOCKS5
        try
        {
            using var c = new TcpClient();
            using var cts = new CancellationTokenSource(800);
            await c.ConnectAsync(host, port, cts.Token);
            var s = c.GetStream();
            await s.WriteAsync(new byte[] { 5, 1, 0 }, cts.Token);
            var r = await ReadExactAsync(s, 2, cts.Token);
            if (r[0] == 5 && (r[1] == 0 || r[1] == 2)) return ProxyType.Socks5;
        }
        catch { }

        // 再试 HTTP
        try
        {
            using var c = new TcpClient();
            using var cts = new CancellationTokenSource(800);
            await c.ConnectAsync(host, port, cts.Token);
            var s = c.GetStream();
            await s.WriteAsync(Encoding.ASCII.GetBytes("CONNECT oauth2.googleapis.com:443 HTTP/1.1\r\nHost: oauth2.googleapis.com:443\r\n\r\n"), cts.Token);
            var buf = new byte[12];
            int n = await s.ReadAtLeastAsync(buf, 5, false, cts.Token);
            if (n >= 5 && Encoding.ASCII.GetString(buf, 0, 5) == "HTTP/") return ProxyType.Http;
        }
        catch { }

        return null;
    }
}
