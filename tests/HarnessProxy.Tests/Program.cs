using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using HarnessProxy.Core;

int passed = 0, failed = 0;

async Task Test(string name, Func<Task> body)
{
    try
    {
        await body();
        passed++;
        Console.WriteLine($"[PASS] {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"[FAIL] {name}: {ex.Message}");
    }
}

void Assert(bool cond, string msg) { if (!cond) throw new Exception(msg); }

byte[] BuildClientHello(string? sni, byte[]? random = null, bool splitTwoRecords = false)
{
    random ??= Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    var body = new List<byte>();
    body.AddRange(new byte[] { 0x03, 0x03 }); // TLS 1.2
    body.AddRange(random);
    body.Add(0); // session_id len
    body.AddRange(new byte[] { 0x00, 0x02, 0x13, 0x01 }); // cipher_suites
    body.AddRange(new byte[] { 0x01, 0x00 }); // compression_methods

    if (sni is not null)
    {
        var nameBytes = Encoding.ASCII.GetBytes(sni);
        var ext = new List<byte>();
        // server_name_list length
        ext.Add((byte)((nameBytes.Length + 3) >> 8));
        ext.Add((byte)((nameBytes.Length + 3) & 0xFF));
        ext.Add(0x00); // host_name
        ext.Add((byte)(nameBytes.Length >> 8));
        ext.Add((byte)(nameBytes.Length & 0xFF));
        ext.AddRange(nameBytes);

        // extensions total length = 2 (type) + 2 (len) + ext.Count
        int extTotal = 4 + ext.Count;
        body.Add((byte)(extTotal >> 8));
        body.Add((byte)(extTotal & 0xFF));
        body.AddRange(new byte[] { 0x00, 0x00 }); // SNI type
        body.Add((byte)(ext.Count >> 8));
        body.Add((byte)(ext.Count & 0xFF));
        body.AddRange(ext);
    }

    // Handshake header
    var hs = new List<byte>
    {
        0x01,
        (byte)((body.Count >> 16) & 0xFF),
        (byte)((body.Count >> 8) & 0xFF),
        (byte)(body.Count & 0xFF),
    };
    hs.AddRange(body);

    var raw = new List<byte>();
    if (!splitTwoRecords)
    {
        raw.AddRange(new byte[] { 0x16, 0x03, 0x01, (byte)(hs.Count >> 8), (byte)(hs.Count & 0xFF) });
        raw.AddRange(hs);
    }
    else
    {
        int mid = hs.Count / 2;
        raw.AddRange(new byte[] { 0x16, 0x03, 0x01, (byte)(mid >> 8), (byte)(mid & 0xFF) });
        raw.AddRange(hs.Take(mid));
        int rem = hs.Count - mid;
        raw.AddRange(new byte[] { 0x16, 0x03, 0x01, (byte)(rem >> 8), (byte)(rem & 0xFF) });
        raw.AddRange(hs.Skip(mid));
    }
    return raw.ToArray();
}

// 1. TlsSniParser tests
await Test("TlsSniParser extracts SNI and random from ClientHello", async () =>
{
    var rand = Enumerable.Range(10, 32).Select(i => (byte)i).ToArray();
    var bytes = BuildClientHello("OAuth2.GoogleAPIs.com", rand);
    using var ms = new MemoryStream(bytes);
    var info = await TlsSniParser.ReadClientHelloAsync(ms, CancellationToken.None);
    Assert(info.ServerName == "oauth2.googleapis.com", $"Expected oauth2.googleapis.com, got {info.ServerName}");
    Assert(info.RandomKey == Convert.ToHexString(rand), "Random mismatch");
    Assert(info.RawBytes.SequenceEqual(bytes), "RawBytes mismatch");
});

await Test("TlsSniParser handles ClientHello fragmented across two TLS records", async () =>
{
    var bytes = BuildClientHello("cloudcode-pa.googleapis.com", splitTwoRecords: true);
    using var ms = new MemoryStream(bytes);
    var info = await TlsSniParser.ReadClientHelloAsync(ms, CancellationToken.None);
    Assert(info.ServerName == "cloudcode-pa.googleapis.com", $"Got {info.ServerName}");
    Assert(info.RawBytes.SequenceEqual(bytes), "RawBytes mismatch");
});

await Test("TlsSniParser returns null SNI when extension absent", async () =>
{
    var bytes = BuildClientHello(null);
    using var ms = new MemoryStream(bytes);
    var info = await TlsSniParser.ReadClientHelloAsync(ms, CancellationToken.None);
    Assert(info.ServerName is null, $"Expected null, got {info.ServerName}");
});

await Test("TlsSniParser rejects plaintext HTTP", async () =>
{
    using var ms = new MemoryStream(Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: a.com\r\n\r\n"));
    bool threw = false;
    try { await TlsSniParser.ReadClientHelloAsync(ms, CancellationToken.None); }
    catch (InvalidDataException) { threw = true; }
    Assert(threw, "Expected InvalidDataException");
});

// 2. DomainCatalog & HostsManager tests
await Test("DomainCatalog normalizes and validates hostnames", () =>
{
    Assert(DomainCatalog.NormalizeHost("  https://OAuth2.GoogleAPIs.com/token # comment ") == "oauth2.googleapis.com", "Normalize failed");
    Assert(DomainCatalog.IsValidHost("oauth2.googleapis.com"), "Valid host rejected");
    Assert(!DomainCatalog.IsValidHost("*.googleapis.com"), "Wildcard should be rejected");
    Assert(!DomainCatalog.IsValidHost("localhost"), "Single-label host should be rejected");
    return Task.CompletedTask;
});

await Test("HostsManager ApplyToLines and Strip are idempotent and preserve user lines", () =>
{
    var orig = new List<string> { "# system hosts", "127.0.0.1 my.local" };
    var applied = HostsManager.ApplyToLines(orig, new[] { "oauth2.googleapis.com" }, includeIPv6: true);
    Assert(applied.Contains("127.0.0.1 oauth2.googleapis.com"), "Missing IPv4 entry");
    Assert(applied.Contains("::1 oauth2.googleapis.com"), "Missing IPv6 entry");

    var appliedV4Only = HostsManager.ApplyToLines(applied, new[] { "oauth2.googleapis.com" }, includeIPv6: false);
    Assert(appliedV4Only.Contains("127.0.0.1 oauth2.googleapis.com"), "Missing IPv4 entry");
    Assert(!appliedV4Only.Contains("::1 oauth2.googleapis.com"), "Unexpected IPv6 entry");

    var stripped = HostsManager.Strip(appliedV4Only);
    while (stripped.Count > 0 && string.IsNullOrWhiteSpace(stripped[^1])) stripped.RemoveAt(stripped.Count - 1);
    Assert(stripped.SequenceEqual(orig), "Stripped lines do not match original");
    return Task.CompletedTask;
});

// Helper: Mock SOCKS5 proxy that records requested target host:port and echoes payload prefixed with "ECHO:"
(TcpListener Listener, int Port, Func<(string Host, int Port)> LastTarget, Task Loop) StartMockSocks5(
    string? expectedUser, string? expectedPass, CancellationToken ct)
{
    var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    int port = ((IPEndPoint)l.LocalEndpoint).Port;
    string lastHost = "";
    int lastPort = 0;

    var loop = Task.Run(async () =>
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(async () =>
            {
                using (c)
                {
                    var s = c.GetStream();
                    var g = new byte[2];
                    await s.ReadExactlyAsync(g, ct);
                    var methods = new byte[g[1]];
                    await s.ReadExactlyAsync(methods, ct);

                    if (expectedUser is not null)
                    {
                        await s.WriteAsync(new byte[] { 5, 2 }, ct);
                        var ver = new byte[2];
                        await s.ReadExactlyAsync(ver, ct);
                        var u = new byte[ver[1]];
                        await s.ReadExactlyAsync(u, ct);
                        var plen = new byte[1];
                        await s.ReadExactlyAsync(plen, ct);
                        var p = new byte[plen[0]];
                        await s.ReadExactlyAsync(p, ct);
                        bool ok = Encoding.UTF8.GetString(u) == expectedUser && Encoding.UTF8.GetString(p) == expectedPass;
                        await s.WriteAsync(new byte[] { 1, (byte)(ok ? 0 : 1) }, ct);
                        if (!ok) return;
                    }
                    else
                    {
                        await s.WriteAsync(new byte[] { 5, 0 }, ct);
                    }

                    var head = new byte[4];
                    await s.ReadExactlyAsync(head, ct);
                    if (head[3] != 3) throw new Exception("Expected ATYP=3 domain name");
                    var len = new byte[1];
                    await s.ReadExactlyAsync(len, ct);
                    var hb = new byte[len[0]];
                    await s.ReadExactlyAsync(hb, ct);
                    var pb = new byte[2];
                    await s.ReadExactlyAsync(pb, ct);
                    lastHost = Encoding.ASCII.GetString(hb);
                    lastPort = BinaryPrimitives.ReadUInt16BigEndian(pb);

                    await s.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 }, ct);

                    // Echo whatever arrives back with "OK:" prefix
                    var buf = new byte[4096];
                    int n = await s.ReadAsync(buf, ct);
                    if (n > 0)
                    {
                        var prefix = Encoding.ASCII.GetBytes("OK:");
                        await s.WriteAsync(prefix, ct);
                        await s.WriteAsync(buf.AsMemory(0, n), ct);
                    }
                }
            }, ct);
        }
    }, ct);

    return (l, port, () => (lastHost, lastPort), loop);
}

// Helper: Mock HTTP CONNECT proxy
(TcpListener Listener, int Port, Func<(string Target, string? Auth)> LastReq, Task Loop) StartMockHttpProxy(CancellationToken ct)
{
    var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    int port = ((IPEndPoint)l.LocalEndpoint).Port;
    string lastTarget = "";
    string? lastAuth = null;

    var loop = Task.Run(async () =>
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await l.AcceptTcpClientAsync(ct); }
            catch { break; }
            _ = Task.Run(async () =>
            {
                using (c)
                {
                    var s = c.GetStream();
                    var mem = new List<byte>();
                    var one = new byte[1];
                    while (true)
                    {
                        int n = await s.ReadAsync(one, ct);
                        if (n == 0) return;
                        mem.Add(one[0]);
                        int k = mem.Count;
                        if (k >= 4 && mem[k - 4] == '\r' && mem[k - 3] == '\n' && mem[k - 2] == '\r' && mem[k - 1] == '\n') break;
                    }
                    var req = Encoding.ASCII.GetString(mem.ToArray());
                    var lines = req.Split("\r\n");
                    lastTarget = lines[0].Split(' ')[1];
                    lastAuth = lines.FirstOrDefault(x => x.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase));

                    await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), ct);

                    var buf = new byte[4096];
                    int r = await s.ReadAsync(buf, ct);
                    if (r > 0)
                    {
                        await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP_OK:"), ct);
                        await s.WriteAsync(buf.AsMemory(0, r), ct);
                    }
                }
            }, ct);
        }
    }, ct);

    return (l, port, () => (lastTarget, lastAuth), loop);
}

// 3. UpstreamConnector & Proxy probe tests
await Test("UpstreamConnector SOCKS5 with auth + remote DNS", async () =>
{
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var (l, port, last, _) = StartMockSocks5("alice", "s3cr3t", cts.Token);
    try
    {
        var proxy = new ProxySettings { Type = ProxyType.Socks5, Host = "127.0.0.1", Port = port, Username = "alice", Password = "s3cr3t" };
        using var c = await UpstreamConnector.ConnectAsync(proxy, "oauth2.googleapis.com", 443, cts.Token);
        var s = c.GetStream();
        await s.WriteAsync(Encoding.ASCII.GetBytes("ping"), cts.Token);
        var resp = new byte[7];
        await s.ReadExactlyAsync(resp, cts.Token);
        Assert(Encoding.ASCII.GetString(resp) == "OK:ping", "Unexpected echo");
        Assert(last() == ("oauth2.googleapis.com", 443), $"Target mismatch: {last()}");
    }
    finally { cts.Cancel(); l.Stop(); }
});

await Test("UpstreamConnector HTTP CONNECT with Basic auth & ProbeProxyTypeAsync", async () =>
{
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var (l, port, last, _) = StartMockHttpProxy(cts.Token);
    try
    {
        var detected = await UpstreamConnector.ProbeProxyTypeAsync("127.0.0.1", port);
        Assert(detected == ProxyType.Http, $"Expected Http probe, got {detected}");

        var proxy = new ProxySettings { Type = ProxyType.Http, Host = "127.0.0.1", Port = port, Username = "bob", Password = "pw" };
        using var c = await UpstreamConnector.ConnectAsync(proxy, "cloudcode-pa.googleapis.com", 443, cts.Token);
        var s = c.GetStream();
        await s.WriteAsync(Encoding.ASCII.GetBytes("hello"), cts.Token);
        var resp = new byte[13];
        await s.ReadExactlyAsync(resp, cts.Token);
        Assert(Encoding.ASCII.GetString(resp) == "HTTP_OK:hello", "Unexpected echo");
        var (t, auth) = last();
        Assert(t == "cloudcode-pa.googleapis.com:443", $"Target mismatch: {t}");
        var expectedAuth = "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("bob:pw"));
        Assert(auth == expectedAuth, $"Auth mismatch: {auth}");
    }
    finally { cts.Cancel(); l.Stop(); }
});

// 4. ForwardServer end-to-end SNI & HTTP passthrough tests
await Test("ForwardServer SNI passthrough -> SOCKS5, stats, and disallowed host rejection", async () =>
{
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var (socks, socksPort, last, _) = StartMockSocks5(null, null, cts.Token);
    using var fwd = new ForwardServer();
    try
    {
        var proxy = new ProxySettings { Type = ProxyType.Socks5, Host = "127.0.0.1", Port = socksPort };
        fwd.Start(proxy, new[] { "oauth2.googleapis.com" }, listenHttp: false, tlsPort: 0);
        Assert(fwd.BoundTlsPort > 0, "ForwardServer did not bind");

        // Allowed host
        var hello = BuildClientHello("oauth2.googleapis.com");
        using (var client = new TcpClient())
        {
            await client.ConnectAsync("127.0.0.1", fwd.BoundTlsPort, cts.Token);
            var s = client.GetStream();
            await s.WriteAsync(hello, cts.Token);
            var resp = new byte[3 + hello.Length];
            await s.ReadExactlyAsync(resp, cts.Token);
            Assert(Encoding.ASCII.GetString(resp, 0, 3) == "OK:", "Did not receive upstream response");
            Assert(resp.AsSpan(3).SequenceEqual(hello), "Forwarded ClientHello bytes were altered");
        }
        for (int i = 0; i < 50 && fwd.ActiveConnections > 0; i++) await Task.Delay(10);
        Assert(fwd.ActiveConnections == 0, $"Expected 0 active connections, got {fwd.ActiveConnections}");
        Assert(last() == ("oauth2.googleapis.com", 443), $"Upstream got {last()}");
        Assert(fwd.HostStats.TryGetValue("oauth2.googleapis.com", out var st) && st.Connections == 1, "Stats missing");
        Assert(fwd.BytesUp >= hello.Length && fwd.BytesDown >= hello.Length + 3, "Byte counters wrong");

        // Disallowed host should be rejected (closed immediately without hitting upstream)
        using (var client2 = new TcpClient())
        {
            await client2.ConnectAsync("127.0.0.1", fwd.BoundTlsPort, cts.Token);
            var s = client2.GetStream();
            await s.WriteAsync(BuildClientHello("evil.example.com"), cts.Token);
            var buf = new byte[16];
            int n = await s.ReadAsync(buf, cts.Token);
            Assert(n == 0, $"Disallowed host should have been closed, read {n} bytes");
            Assert(!fwd.HostStats.ContainsKey("evil.example.com"), "Disallowed host should not appear in stats");
        }
    }
    finally { cts.Cancel(); fwd.Stop(); socks.Stop(); }
});

await Test("ForwardServer HTTP Host passthrough -> HTTP proxy", async () =>
{
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var (hp, hpPort, last, _) = StartMockHttpProxy(cts.Token);
    using var fwd = new ForwardServer();
    try
    {
        var proxy = new ProxySettings { Type = ProxyType.Http, Host = "127.0.0.1", Port = hpPort };
        fwd.Start(proxy, new[] { "accounts.google.com" }, listenHttp: true, tlsPort: 0, httpPort: 0);
        Assert(fwd.BoundHttpPort > 0, "HTTP port did not bind");

        var req = Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: accounts.google.com\r\n\r\n");
        using var client = new TcpClient();
        await client.ConnectAsync("127.0.0.1", fwd.BoundHttpPort, cts.Token);
        var s = client.GetStream();
        await s.WriteAsync(req, cts.Token);
        var resp = new byte[8 + req.Length];
        await s.ReadExactlyAsync(resp, cts.Token);
        Assert(Encoding.ASCII.GetString(resp, 0, 8) == "HTTP_OK:", "Missing HTTP_OK prefix");
        Assert(last().Target == "accounts.google.com:80", $"Expected accounts.google.com:80, got {last().Target}");
    }
    finally { cts.Cancel(); fwd.Stop(); hp.Stop(); }
});

Console.WriteLine($"\nResult: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
