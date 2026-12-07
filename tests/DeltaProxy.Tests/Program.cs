using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using DeltaProxy;
using DeltaProxy.Controls;
using DeltaProxy.Core;
using DeltaProxy.ViewModels;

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

await Test("DomainCatalog services, categories, and hosts are valid and unique", () =>
{
    Assert(DomainCatalog.Categories.Count >= 3, "Expected at least 3 categories");
    Assert(DomainCatalog.Services.Count >= 3, "Expected at least 3 services");

    var categoryIds = DomainCatalog.Categories.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
    Assert(categoryIds.Contains("all") && categoryIds.Contains("ai") && categoryIds.Contains("dev"), "Missing expected categories");

    var serviceIds = DomainCatalog.Services.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
    Assert(serviceIds.Contains("antigravity"), "Missing antigravity service");
    Assert(serviceIds.Contains("codex"), "Missing codex service");
    Assert(serviceIds.Contains("github"), "Missing github service");

    var groupIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var svc in DomainCatalog.Services)
    {
        Assert(categoryIds.Contains(svc.CategoryId), $"Unknown category {svc.CategoryId} on service {svc.Id}");
        Assert(svc.Groups.Count >= 3, $"Service {svc.Id} expected >= 3 groups, got {svc.Groups.Count}");
        foreach (var grp in svc.Groups)
        {
            Assert(groupIds.Add(grp.Id), $"Duplicate group id: {grp.Id}");
            Assert(grp.Hosts.Count > 0, $"Empty hosts list in group {grp.Id}");
            foreach (var host in grp.Hosts)
                Assert(!string.IsNullOrWhiteSpace(host) && DomainCatalog.IsValidHost(host), $"Invalid host '{host}' in group {grp.Id}");
        }
    }

    foreach (var legacyId in new[] { "auth", "agent", "cloud", "update" })
        Assert(groupIds.Contains(legacyId), $"Legacy Antigravity group id missing: {legacyId}");

    Assert(DomainCatalog.Groups.Count == groupIds.Count, "DomainCatalog.Groups count mismatch");
    return Task.CompletedTask;
});

byte[] EncodeVarint(ulong value)
{
    var bytes = new List<byte>();
    while (value >= 0x80)
    {
        bytes.Add((byte)((value & 0x7F) | 0x80));
        value >>= 7;
    }
    bytes.Add((byte)value);
    return bytes.ToArray();
}

byte[] EncodeTag(int field, int wireType) => EncodeVarint((ulong)((field << 3) | wireType));

byte[] EncodeLengthDelimited(int field, ReadOnlySpan<byte> payload)
{
    var res = new List<byte>();
    res.AddRange(EncodeTag(field, 2));
    res.AddRange(EncodeVarint((ulong)payload.Length));
    res.AddRange(payload.ToArray());
    return res.ToArray();
}

byte[] EncodeString(int field, string text) => EncodeLengthDelimited(field, Encoding.UTF8.GetBytes(text));

byte[] EncodeGeoDomain(GeoSiteDomainType type, string value, params string[] attrs)
{
    var buf = new List<byte>();
    buf.AddRange(EncodeTag(1, 0));
    buf.AddRange(EncodeVarint((ulong)type));
    buf.AddRange(EncodeString(2, value));
    foreach (var attr in attrs)
    {
        var ab = new List<byte>();
        ab.AddRange(EncodeString(1, attr));
        ab.AddRange(EncodeTag(2, 0));
        ab.AddRange(EncodeVarint(1)); // bool_value = true
        buf.AddRange(EncodeLengthDelimited(3, ab.ToArray()));
    }
    // Unknown varint field (field 9, wireType 0) to verify skipping
    buf.AddRange(EncodeTag(9, 0));
    buf.AddRange(EncodeVarint(42));
    return buf.ToArray();
}

await Test("GeoSiteParser parses binary dlc.dat protobuf format with attributes", () =>
{
    var gs = new List<byte>();
    gs.AddRange(EncodeString(1, "Anthropic"));
    gs.AddRange(EncodeLengthDelimited(2, EncodeGeoDomain(GeoSiteDomainType.Full, "claude.ai")));
    gs.AddRange(EncodeLengthDelimited(2, EncodeGeoDomain(GeoSiteDomainType.Domain, "anthropic.com", "cn")));
    gs.AddRange(EncodeLengthDelimited(2, EncodeGeoDomain(GeoSiteDomainType.Plain, "anthropic")));
    gs.AddRange(EncodeLengthDelimited(2, EncodeGeoDomain(GeoSiteDomainType.Regex, "^claude-.*\\.example\\.com$")));
    gs.AddRange(EncodeLengthDelimited(2, EncodeGeoDomain(GeoSiteDomainType.Domain, "ads.anthropic.com", "ads")));

    var listBytes = new List<byte>();
    listBytes.AddRange(EncodeLengthDelimited(1, gs.ToArray()));
    // Unknown fixed32 field on GeoSiteList (field 8, wireType 5)
    listBytes.AddRange(EncodeTag(8, 5));
    listBytes.AddRange(new byte[] { 1, 2, 3, 4 });

    var entries = GeoSiteParser.ParseDat(listBytes.ToArray());
    Assert(entries.Count == 1, $"Expected 1 entry, got {entries.Count}");
    var entry = entries[0];
    Assert(entry.Tag == "anthropic", $"Expected tag anthropic, got {entry.Tag}");
    Assert(entry.Rules.Count == 5, $"Expected 5 rules, got {entry.Rules.Count}");
    Assert(entry.Rules[0].Type == GeoSiteDomainType.Full && entry.Rules[0].Value == "claude.ai", "Full rule mismatch");
    Assert(entry.Rules[1].Type == GeoSiteDomainType.Domain && entry.Rules[1].Attributes.Contains("cn"), "@cn attribute missing");
    Assert(entry.Rules[2].Type == GeoSiteDomainType.Plain, "Plain rule mismatch");
    Assert(entry.Rules[3].Type == GeoSiteDomainType.Regex, "Regex rule mismatch");
    Assert(entry.Rules[4].Attributes.Contains("ads"), "@ads attribute missing");
    return Task.CompletedTask;
});

await Test("GeoSiteParser parses v2fly domain-list-community text format with includes", () =>
{
    var mainText = """
        # comment line
        full:api.example.com
        domain:example.org @cn
        bare.example.net # inline comment
        keyword:example
        regexp:^sub[0-9]+\.example\.com$
        ads.example.com @ads
        include:shared
        include:main
        """;

    var sharedText = """
        shared.example.com
        include:shared
        include:main
        """;

    var entry = GeoSiteParser.ParseText("main", mainText, tag => tag == "shared" ? sharedText : null);
    Assert(entry.Tag == "main", $"Tag mismatch: {entry.Tag}");
    Assert(entry.Rules.Any(r => r.Type == GeoSiteDomainType.Full && r.Value == "api.example.com"), "Missing full rule");
    Assert(entry.Rules.Any(r => r.Type == GeoSiteDomainType.Domain && r.Value == "example.org" && r.Attributes.Contains("cn")), "Missing @cn rule");
    Assert(entry.Rules.Any(r => r.Type == GeoSiteDomainType.Domain && r.Value == "bare.example.net"), "Missing bare domain rule");
    Assert(entry.Rules.Any(r => r.Type == GeoSiteDomainType.Plain && r.Value == "example"), "Missing keyword rule");
    Assert(entry.Rules.Any(r => r.Type == GeoSiteDomainType.Regex), "Missing regexp rule");
    Assert(entry.Rules.Any(r => r.Type == GeoSiteDomainType.Domain && r.Value == "shared.example.com"), "Missing included rule");
    return Task.CompletedTask;
});

await Test("GeoSiteCatalog search, Chinese aliases, and UserServiceConfig conversion", () =>
{
    var catalog = new GeoSiteCatalog();
    catalog.LoadFromCacheOrBuiltIn();

    var (twItems, _) = catalog.Search("推特");
    Assert(twItems.Any(m => m.Entry.Tag == "twitter"), "Chinese alias search '推特' should match twitter");

    var (hfItems, _) = catalog.Search("huggingface.co");
    Assert(hfItems.Any(m => m.Entry.Tag == "huggingface"), "Domain search 'huggingface.co' should match huggingface");

    var (clItems, _) = catalog.Search("claude");
    Assert(clItems.Any(m => m.Entry.Tag == "anthropic"), "Alias search 'claude' should match anthropic");

    var synthetic = new GeoSiteEntry("demo", new[]
    {
        new GeoSiteDomainRule(GeoSiteDomainType.Domain, "example.org", Array.Empty<string>()),
        new GeoSiteDomainRule(GeoSiteDomainType.Full, "api.example.org", Array.Empty<string>()),
        new GeoSiteDomainRule(GeoSiteDomainType.Domain, "cn.example.org", new[] { "cn" }),
        new GeoSiteDomainRule(GeoSiteDomainType.Domain, "tracker.example.org", new[] { "ads" }),
        new GeoSiteDomainRule(GeoSiteDomainType.Plain, "example", Array.Empty<string>()),
        new GeoSiteDomainRule(GeoSiteDomainType.Regex, "^x\\.example\\.org$", Array.Empty<string>()),
    });

    var svc = GeoSiteCatalog.BuildUserService(synthetic);
    var core = svc.Groups.FirstOrDefault(g => g.Id == "geosite.demo.core");
    var www = svc.Groups.FirstOrDefault(g => g.Id == "geosite.demo.www");
    var cn = svc.Groups.FirstOrDefault(g => g.Id == "geosite.demo.cn");

    Assert(core is not null && core.DefaultEnabled, "Core group missing or not default enabled");
    Assert(core!.Hosts.Contains("example.org") && core.Hosts.Contains("api.example.org"), "Core hosts missing");
    Assert(!core.Hosts.Contains("tracker.example.org"), "@ads host should be filtered");
    Assert(www is not null && www.DefaultEnabled && www.Hosts.Contains("www.example.org"), "www supplement missing");
    Assert(cn is not null && !cn.DefaultEnabled && cn.Hosts.Contains("cn.example.org"), "@cn group should exist and default to disabled");

    foreach (var h in svc.Groups.SelectMany(g => g.Hosts))
        Assert(DomainCatalog.IsValidHost(h), $"Exported host invalid: {h}");

    return Task.CompletedTask;
});

await Test("GeoSiteCatalog pre-indexed search scales to 1500+ entries and supports cancellation", () =>
{
    var listBytes = new List<byte>();
    for (int i = 0; i < 1500; i++)
    {
        var gs = new List<byte>();
        gs.AddRange(EncodeString(1, $"service-{i:D4}"));
        for (int j = 0; j < 20; j++)
            gs.AddRange(EncodeLengthDelimited(2, EncodeGeoDomain(GeoSiteDomainType.Domain, $"sub{j}.site{i:D4}.example.com")));
        listBytes.AddRange(EncodeLengthDelimited(1, gs.ToArray()));
    }

    var parsed = GeoSiteParser.ParseDat(listBytes.ToArray());
    Assert(parsed.Count == 1500, $"Expected 1500 parsed entries, got {parsed.Count}");

    var catalog = new GeoSiteCatalog();
    catalog.LoadFromEntries(parsed);
    Assert(catalog.EntryCount >= 1500 && catalog.TotalRuleCount >= 30000, "Catalog counts mismatch");

    var sw = System.Diagnostics.Stopwatch.StartNew();
    var (emptyRes, emptyTotal) = catalog.Search("", limit: 40);
    var (prefixRes, _) = catalog.Search("service-12", limit: 40);
    var (aliasRes, _) = catalog.Search("油管", limit: 40);
    var (hostRes, _) = catalog.Search("site0999.example.com", limit: 40);
    var (subRes, _) = catalog.Search("example.com", limit: 40);
    sw.Stop();

    Assert(emptyRes.Count == 40 && emptyTotal >= 1500, "Empty query limit mismatch");
    Assert(prefixRes.Any(m => m.Entry.Tag == "service-1200"), "Prefix search missed service-1200");
    Assert(aliasRes.Any(m => m.Entry.Tag == "youtube"), "Chinese alias search missed youtube");
    Assert(hostRes.Any(m => m.Entry.Tag == "service-0999"), "Host reverse lookup missed service-0999");
    Assert(subRes.Count == 40, "Broad host query should cap at limit 40");
    Assert(sw.ElapsedMilliseconds < 2000, $"Pre-indexed search took too long: {sw.ElapsedMilliseconds} ms");

    using var canceledCts = new CancellationTokenSource();
    canceledCts.Cancel();
    bool canceled = false;
    try { catalog.Search("service", limit: 40, canceledCts.Token); }
    catch (OperationCanceledException) { canceled = true; }
    Assert(canceled, "Search should throw OperationCanceledException when token is canceled");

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

    var withLegacy = new List<string>(orig)
    {
        "# >>> HarnessProxy BEGIN (自动生成，请勿手动修改) >>>",
        "127.0.0.1 oauth2.googleapis.com",
        "# <<< HarnessProxy END <<<"
    };
    var strippedLegacy = HostsManager.Strip(withLegacy);
    Assert(strippedLegacy.SequenceEqual(orig), "Legacy HarnessProxy hosts block should also be stripped");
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

// 5. AutoStartManager XML generation and parsing tests
await Test("AutoStartManager.BuildTaskXml generates valid Task Scheduler 1.2 XML with escaping", () =>
{
    var exePath = @"D:\My Tools & Apps\中文目录\DeltaProxy.exe";
    var xml = AutoStartManager.BuildTaskXml(exePath, "S-1-5-21-1000", @"PC\User");

    Assert(xml.Contains("encoding=\"utf-16\"", StringComparison.OrdinalIgnoreCase), "Missing UTF-16 declaration");

    var doc = XDocument.Parse(xml);
    var ns = doc.Root!.Name.Namespace;
    Assert(ns.NamespaceName == "http://schemas.microsoft.com/windows/2004/02/mit/task", "Unexpected XML namespace");
    Assert(doc.Root.Attribute("version")?.Value == "1.2", "Expected Task version 1.2");

    var principal = doc.Root.Element(ns + "Principals")!.Element(ns + "Principal")!;
    Assert(principal.Element(ns + "UserId")?.Value == "S-1-5-21-1000", "Principal UserId mismatch");
    Assert(principal.Element(ns + "LogonType")?.Value == "InteractiveToken", "LogonType mismatch");
    Assert(principal.Element(ns + "RunLevel")?.Value == "HighestAvailable", "RunLevel mismatch");

    var logon = doc.Root.Element(ns + "Triggers")!.Element(ns + "LogonTrigger")!;
    Assert(logon.Element(ns + "Enabled")?.Value == "true", "LogonTrigger Enabled mismatch");
    Assert(logon.Element(ns + "UserId")?.Value == @"PC\User", "LogonTrigger UserId mismatch");

    var settings = doc.Root.Element(ns + "Settings")!;
    Assert(settings.Element(ns + "DisallowStartIfOnBatteries")?.Value == "false", "DisallowStartIfOnBatteries mismatch");
    Assert(settings.Element(ns + "StopIfGoingOnBatteries")?.Value == "false", "StopIfGoingOnBatteries mismatch");
    Assert(settings.Element(ns + "ExecutionTimeLimit")?.Value == "PT0S", "ExecutionTimeLimit mismatch");

    var exec = doc.Root.Element(ns + "Actions")!.Element(ns + "Exec")!;
    Assert(exec.Element(ns + "Command")?.Value == $"\"{exePath}\"", "Quoted Command mismatch");
    Assert(exec.Element(ns + "Arguments")?.Value == AutoStartManager.AutoStartArg, "Arguments mismatch");
    Assert(exec.Element(ns + "WorkingDirectory")?.Value == Path.GetDirectoryName(exePath), "WorkingDirectory mismatch");

    var (enabled, parsedCmd) = AutoStartManager.ParseTaskXml(xml);
    Assert(enabled, "Round-trip parsed task should be enabled");
    Assert(parsedCmd == exePath, $"Round-trip CommandPath mismatch: {parsedCmd}");
    return Task.CompletedTask;
});

await Test("AutoStartManager.ParseTaskXml handles enabled, implicit, disabled, and malformed XML", () =>
{
    var implicitEnabledXml = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers>
            <LogonTrigger>
              <UserId>PC\User</UserId>
            </LogonTrigger>
          </Triggers>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>"C:\Program Files\DeltaProxy\DeltaProxy.exe"</Command>
            </Exec>
          </Actions>
        </Task>
        """;
    var (impEnabled, impCmd) = AutoStartManager.ParseTaskXml(implicitEnabledXml);
    Assert(impEnabled, "Task omitting <Enabled> tags should default to enabled");
    Assert(impCmd == @"C:\Program Files\DeltaProxy\DeltaProxy.exe", $"Unquoted command mismatch: {impCmd}");

    var settingsDisabledXml = """
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>
          <Settings><Enabled>false</Enabled></Settings>
          <Actions><Exec><Command>D:\DeltaProxy.exe</Command></Exec></Actions>
        </Task>
        """;
    var (setDisEnabled, setDisCmd) = AutoStartManager.ParseTaskXml(settingsDisabledXml);
    Assert(!setDisEnabled, "Settings/Enabled=false should report disabled");
    Assert(setDisCmd == @"D:\DeltaProxy.exe", "Command should still be parsed when disabled");

    var triggerDisabledXml = """
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers><LogonTrigger><Enabled>false</Enabled></LogonTrigger></Triggers>
          <Settings><Enabled>true</Enabled></Settings>
          <Actions><Exec><Command>"D:\DeltaProxy.exe"</Command></Exec></Actions>
        </Task>
        """;
    var (trigDisEnabled, _) = AutoStartManager.ParseTaskXml(triggerDisabledXml);
    Assert(!trigDisEnabled, "LogonTrigger/Enabled=false should report disabled");

    var (emptyEnabled, emptyCmd) = AutoStartManager.ParseTaskXml("");
    Assert(!emptyEnabled && emptyCmd is null, "Empty XML should return (false, null)");

    var (badEnabled, badCmd) = AutoStartManager.ParseTaskXml("<not-valid-xml");
    Assert(!badEnabled && badCmd is null, "Malformed XML should return (false, null)");
    return Task.CompletedTask;
});

// 6. UI motion controls, converters, and theme dictionaries tests
await Test("TruthyToBoolConverter handles bool, int, string, and null", () =>
{
    var conv = new TruthyToBoolConverter();
    Assert(conv.Convert(true, typeof(bool), null, CultureInfo.InvariantCulture) is true, "bool true failed");
    Assert(conv.Convert(false, typeof(bool), null, CultureInfo.InvariantCulture) is false, "bool false failed");
    Assert(conv.Convert(3, typeof(bool), null, CultureInfo.InvariantCulture) is true, "positive int failed");
    Assert(conv.Convert(0, typeof(bool), null, CultureInfo.InvariantCulture) is false, "zero int failed");
    Assert(conv.Convert("ok", typeof(bool), null, CultureInfo.InvariantCulture) is true, "non-empty string failed");
    Assert(conv.Convert("", typeof(bool), null, CultureInfo.InvariantCulture) is false, "empty string failed");
    Assert(conv.Convert(null, typeof(bool), null, CultureInfo.InvariantCulture) is false, "null failed");
    return Task.CompletedTask;
});

Task RunOnStaAsync(Action action)
{
    var tcs = new TaskCompletionSource();
    var thread = new Thread(() =>
    {
        try
        {
            action();
            tcs.SetResult();
        }
        catch (Exception ex)
        {
            tcs.SetException(ex);
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    return tcs.Task;
}

await Test("AnimatedDrawer measures proportionally to RevealProgress and tracks Visibility", () => RunOnStaAsync(() =>
{
    var child = new Border { Width = 200, Height = 100 };
    var drawer = new AnimatedDrawer { Child = child };

    Assert(drawer.Visibility == Visibility.Collapsed, "Closed drawer should start Collapsed");
    drawer.Measure(new Size(240, 400));
    Assert(drawer.DesiredSize.Height == 0, $"Closed drawer should measure 0 height, got {drawer.DesiredSize.Height}");

    drawer.IsOpen = true;
    Assert(drawer.Visibility == Visibility.Visible, "Open drawer should be Visible");
    drawer.Measure(new Size(240, 400));
    Assert(Math.Abs(drawer.DesiredSize.Height - 100) < 0.1, $"Open drawer should measure 100 height, got {drawer.DesiredSize.Height}");

    drawer.RevealProgress = 0.5;
    drawer.Measure(new Size(240, 400));
    Assert(Math.Abs(drawer.DesiredSize.Height - 50) < 0.1, $"Half-open drawer should measure 50 height, got {drawer.DesiredSize.Height}");

    drawer.IsOpen = false;
    Assert(drawer.Visibility == Visibility.Collapsed, "Re-closed unloaded drawer should return Collapsed");
}));

await Test("Dark, Light, and Theme XAML resource dictionaries load cleanly", () => RunOnStaAsync(() =>
{
    if (Application.Current is null)
        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

    var dark = new ResourceDictionary { Source = new Uri("pack://application:,,,/DeltaProxy;component/Themes/Dark.xaml", UriKind.Absolute) };
    var light = new ResourceDictionary { Source = new Uri("pack://application:,,,/DeltaProxy;component/Themes/Light.xaml", UriKind.Absolute) };
    var theme = new ResourceDictionary { Source = new Uri("pack://application:,,,/DeltaProxy;component/Themes/Theme.xaml", UriKind.Absolute) };

    Assert(dark.Count > 0 && light.Count > 0 && theme.Count > 0, "Theme resource dictionaries should not be empty");
    Assert(dark.Contains("WarnBorder") && light.Contains("WarnBorder"), "Both Dark and Light themes must define WarnBorder");
    Assert(dark.Contains("AppLogoImage") && light.Contains("AppLogoImage"), "Both Dark and Light themes must define AppLogoImage");

    string[] chartKeys =
    {
        "ChartCardBg", "ChartCardBorder", "ChartPlotBg", "ChartGridLine",
        "ChartAxisLine", "ChartAxisText", "ChartTitleText",
        "ChartDownStroke", "ChartDownFillTop", "ChartDownFillBottom",
        "ChartUpStroke", "ChartUpFillTop", "ChartUpFillBottom",
        "ChartHoverGuide", "ChartTooltipBg", "ChartTooltipBorder"
    };
    foreach (var key in chartKeys)
    {
        Assert(dark.Contains(key), $"Dark theme missing {key}");
        Assert(light.Contains(key), $"Light theme missing {key}");
    }

    var darkCard = ((SolidColorBrush)dark["ChartCardBg"]).Color;
    var darkStroke = ((SolidColorBrush)dark["ChartDownStroke"]).Color;
    Assert(darkCard.R < 30 && darkCard.G < 30 && darkCard.B < 30, "Dark ChartCardBg should be near-black");
    Assert(darkStroke.G > darkStroke.R && darkStroke.G > darkStroke.B, "Dark ChartDownStroke should be green-dominant");

    var lightCard = ((SolidColorBrush)light["ChartCardBg"]).Color;
    var lightStroke = ((SolidColorBrush)light["ChartDownStroke"]).Color;
    Assert(lightCard.R > 240 && lightCard.G > 240 && lightCard.B > 240, "Light ChartCardBg should be white");
    Assert(lightStroke.R > lightStroke.G && lightStroke.B > lightStroke.G, "Light ChartDownStroke should be pink/rose");

    Assert(theme.Contains("SlidingSegmentButton"), "Theme.xaml missing SlidingSegmentButton style");
    Assert(theme.Contains("ToggleSwitch"), "Theme.xaml missing ToggleSwitch style");
}));

await Test("DomainServiceViewModel PickProbeHost and Ping state transitions work as expected", () =>
{
    var svcDef = DomainCatalog.Services[0];
    var groups = svcDef.Groups.Select(g => new DomainGroupViewModel(null!, g, g.DefaultEnabled)).ToList();
    var svc = new DomainServiceViewModel(null!, svcDef, groups);

    // 默认存在已启用分组时应优先从中取合法域名
    var enabledHost = svc.Groups.Where(g => g.IsEnabled).SelectMany(g => g.Hosts).First(DomainCatalog.IsValidHost);
    Assert(svc.PickProbeHost() == enabledHost, $"Expected {enabledHost}, got {svc.PickProbeHost()}");

    // 全部禁用时回退取全部分组中的首个合法域名
    foreach (var g in svc.Groups) g.SetEnabledSilent(false);
    var fallbackHost = svc.Groups.SelectMany(g => g.Hosts).First(DomainCatalog.IsValidHost);
    Assert(svc.PickProbeHost() == fallbackHost, $"Expected fallback {fallbackHost}, got {svc.PickProbeHost()}");

    svc.SetPingTesting(fallbackHost);
    Assert(svc.HasPingBadge && svc.PingState == ServicePingState.Testing && svc.PingLevel == "testing" && svc.PingText == "", "Testing state mismatch");

    Assert(svc.IsVisibleInCategory, "Service should default to visible in category");
    svc.IsVisibleInCategory = false;
    Assert(!svc.IsVisibleInCategory, "Service category visibility toggle failed");

    svc.SetPingSuccess(fallbackHost, 120, "OK");
    Assert(svc.PingState == ServicePingState.Success && svc.PingLevel == "good" && svc.PingText == "120 ms", "Good latency state mismatch");

    svc.SetPingSuccess(fallbackHost, 450, "OK");
    Assert(svc.PingLevel == "warn" && svc.PingText == "450 ms", "Warn latency state mismatch");

    svc.SetPingSuccess(fallbackHost, 920, "OK");
    Assert(svc.PingLevel == "bad" && svc.PingText == "920 ms", "High latency state mismatch");

    svc.SetPingFailed(fallbackHost, "连接超时", isTimeout: true);
    Assert(svc.PingState == ServicePingState.Failed && svc.PingLevel == "bad" && svc.PingText == "超时", "Timeout state mismatch");

    svc.ClearPing();
    Assert(!svc.HasPingBadge && svc.PingState == ServicePingState.None && svc.PingLevel == "none", "ClearPing failed");
    return Task.CompletedTask;
});

await Test("Motion.PingBadgeState safely handles frozen ScaleTransform and ItemsControl DataTemplate rebuild after Ping", () => RunOnStaAsync(() =>
{
    var frozenTransform = new ScaleTransform(1, 1);
    frozenTransform.Freeze();
    var badge = new Border { RenderTransform = frozenTransform };
    Motion.SetPingBadgeState(badge, "good");
    Assert(badge.RenderTransform is ScaleTransform mutable && !mutable.IsFrozen, "Frozen ScaleTransform should be replaced by mutable instance");

    var icXaml = """
        <ItemsControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                      xmlns:ctrl="clr-namespace:DeltaProxy.Controls;assembly=DeltaProxy">
            <ItemsControl.Template>
                <ControlTemplate TargetType="ItemsControl">
                    <ItemsPresenter />
                </ControlTemplate>
            </ItemsControl.Template>
            <ItemsControl.ItemTemplate>
                <DataTemplate>
                    <Border Padding="8" Height="42">
                        <Border ctrl:Motion.PingBadgeState="{Binding PingLevel}" CornerRadius="10" Padding="6,2">
                            <TextBlock Text="{Binding PingText}" />
                        </Border>
                    </Border>
                </DataTemplate>
            </ItemsControl.ItemTemplate>
        </ItemsControl>
        """;

    var services = DomainCatalog.Services.Select(svcDef =>
    {
        var groups = svcDef.Groups.Select(g => new DomainGroupViewModel(null!, g, g.DefaultEnabled)).ToList();
        return new DomainServiceViewModel(null!, svcDef, groups);
    }).ToList();

    services[0].SetPingSuccess("oauth2.googleapis.com", 120, "OK");
    services[1].SetPingSuccess("api.openai.com", 480, "OK");
    services[2].SetPingTesting("github.com");

    var ic = (ItemsControl)XamlReader.Parse(icXaml);
    ic.ItemsSource = services;
    ic.Measure(new Size(600, 800));
    ic.Arrange(new Rect(0, 0, 600, 800));
    ic.UpdateLayout();
    Assert(ic.DesiredSize.Height > 0, $"Expected non-zero ItemsControl height after Ping, got {ic.DesiredSize.Height}");

    // 模拟点完 Ping 后切换服务分类重建模板项
    ic.ItemsSource = services.Where(s => s.CategoryId == "ai").ToList();
    ic.Measure(new Size(600, 800));
    ic.Arrange(new Rect(0, 0, 600, 800));
    ic.UpdateLayout();
    Assert(ic.DesiredSize.Height > 0, $"Expected non-zero ItemsControl height after category switch, got {ic.DesiredSize.Height}");

    // 验证 ToggleSwitch + Motion.AnimatedToggle 样式应用与开关切换无异常
    var theme = new ResourceDictionary { Source = new Uri("pack://application:,,,/DeltaProxy;component/Themes/Theme.xaml", UriKind.Absolute) };
    var toggle = new CheckBox
    {
        Style = (Style)theme["ToggleSwitch"],
        IsChecked = true
    };
    toggle.ApplyTemplate();
    toggle.IsChecked = false;
    toggle.IsChecked = true;

    // 验证 Loaded 状态下 PingBadgeState 从 testing 切换到 good 时会清理圆点 Fill 本地值
    var dot = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9 };
    var dotBadge = new Border { Child = dot };
    var hostWin = new Window
    {
        Width = 100,
        Height = 60,
        Left = -10000,
        Top = -10000,
        ShowInTaskbar = false,
        ShowActivated = false,
        WindowStyle = WindowStyle.None,
        AllowsTransparency = true,
        Background = Brushes.Transparent,
        Content = dotBadge
    };
    Exception? dotEx = null;
    var frame = new System.Windows.Threading.DispatcherFrame();
    dotBadge.Loaded += (_, _) =>
    {
        try
        {
            Motion.SetPingBadgeState(dotBadge, "testing");
            Assert(dot.ReadLocalValue(System.Windows.Shapes.Shape.FillProperty) != DependencyProperty.UnsetValue, "Testing state should apply breathing brush on Ellipse");
            Motion.SetPingBadgeState(dotBadge, "good");
            Assert(dot.ReadLocalValue(System.Windows.Shapes.Shape.FillProperty) == DependencyProperty.UnsetValue, "Result state should clear local Fill on Ellipse");
        }
        catch (Exception ex)
        {
            dotEx = ex;
        }
        finally
        {
            frame.Continue = false;
        }
    };
    hostWin.Show();
    try
    {
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        if (dotEx is not null)
            throw new Exception(dotEx.Message, dotEx);
    }
    finally
    {
        hostWin.Close();
    }
}));

await Test("App startup and manual reopen rules respect StartMinimized and ShowWindowOnManualLaunch", () =>
{
    // 未勾选启动最小化时，始终显示界面
    Assert(App.ShouldShowWindowOnStartup(startMinimized: false, showWindowOnManualLaunch: false, isAutoStart: false), "Non-minimized manual launch should show");
    Assert(App.ShouldShowWindowOnStartup(startMinimized: false, showWindowOnManualLaunch: false, isAutoStart: true), "Non-minimized autostart should show");

    // 勾选启动最小化时，开机自启始终保持托盘静默
    Assert(!App.ShouldShowWindowOnStartup(startMinimized: true, showWindowOnManualLaunch: true, isAutoStart: true), "Autostart with StartMinimized should stay in tray");
    Assert(!App.ShouldShowWindowOnStartup(startMinimized: true, showWindowOnManualLaunch: false, isAutoStart: true), "Autostart with StartMinimized should stay in tray");

    // 勾选启动最小化时，手动打开程序取决于 ShowWindowOnManualLaunch
    Assert(App.ShouldShowWindowOnStartup(startMinimized: true, showWindowOnManualLaunch: true, isAutoStart: false), "Manual cold launch with ShowWindowOnManualLaunch=true should show");
    Assert(!App.ShouldShowWindowOnStartup(startMinimized: true, showWindowOnManualLaunch: false, isAutoStart: false), "Manual cold launch with ShowWindowOnManualLaunch=false should stay in tray");

    // 已在托盘运行且手动再次打开程序时的唤醒判断
    Assert(App.ShouldShowWindowOnManualReopen(startMinimized: false, showWindowOnManualLaunch: false), "Reopen when StartMinimized=false should show");
    Assert(App.ShouldShowWindowOnManualReopen(startMinimized: true, showWindowOnManualLaunch: true), "Reopen when ShowWindowOnManualLaunch=true should show");
    Assert(!App.ShouldShowWindowOnManualReopen(startMinimized: true, showWindowOnManualLaunch: false), "Reopen when StartMinimized=true and ShowWindowOnManualLaunch=false should stay in tray");
    return Task.CompletedTask;
});

await Test("TrafficChart computes nice Y bounds and renders inside AnimatedDrawer cleanly", () => RunOnStaAsync(() =>
{
    Assert(TrafficChart.ComputeNiceMaxY(0) == 10 * 1024, $"Expected 10 KB/s min ceiling, got {TrafficChart.ComputeNiceMaxY(0)}");
    Assert(TrafficChart.ComputeNiceMaxY(15000) >= 15000, "NiceMaxY should exceed raw value");
    Assert(TrafficChart.ComputeNiceMaxY(2 * 1024 * 1024) > 2 * 1024 * 1024, "NiceMaxY should add headroom above 2 MB/s");
    Assert(TrafficChart.FormatAxisSpeed(0) == "0", $"Expected '0', got '{TrafficChart.FormatAxisSpeed(0)}'");
    Assert(TrafficChart.FormatAxisSpeed(10 * 1024).Contains("KB/s"), "Expected KB/s formatting");

    var dark = new ResourceDictionary { Source = new Uri("pack://application:,,,/DeltaProxy;component/Themes/Dark.xaml", UriKind.Absolute) };
    var light = new ResourceDictionary { Source = new Uri("pack://application:,,,/DeltaProxy;component/Themes/Light.xaml", UriKind.Absolute) };

    var chart = new TrafficChart { Width = 600, Height = 148 };
    var drawer = new AnimatedDrawer { Child = chart, Width = 600 };

    Assert(drawer.Visibility == Visibility.Collapsed, "Chart drawer should start Collapsed");
    drawer.Measure(new Size(600, 300));
    Assert(drawer.DesiredSize.Height == 0, "Closed chart drawer should measure 0 height");

    drawer.IsOpen = true;
    Assert(drawer.Visibility == Visibility.Visible, "Open chart drawer should be Visible");
    drawer.Measure(new Size(600, 300));
    Assert(Math.Abs(drawer.DesiredSize.Height - 148) < 0.1, $"Expected 148 height, got {drawer.DesiredSize.Height}");

    void ApplyThemeBrushes(ResourceDictionary dict)
    {
        chart.PlotBackground = (Brush)dict["ChartPlotBg"];
        chart.GridBrush = (Brush)dict["ChartGridLine"];
        chart.AxisBrush = (Brush)dict["ChartAxisLine"];
        chart.AxisTextBrush = (Brush)dict["ChartAxisText"];
        chart.DownStrokeBrush = (Brush)dict["ChartDownStroke"];
        chart.DownFillTopBrush = (Brush)dict["ChartDownFillTop"];
        chart.DownFillBottomBrush = (Brush)dict["ChartDownFillBottom"];
        chart.UpStrokeBrush = (Brush)dict["ChartUpStroke"];
        chart.UpFillTopBrush = (Brush)dict["ChartUpFillTop"];
        chart.UpFillBottomBrush = (Brush)dict["ChartUpFillBottom"];
        chart.HoverGuideBrush = (Brush)dict["ChartHoverGuide"];
        chart.TooltipBackground = (Brush)dict["ChartTooltipBg"];
        chart.TooltipBorderBrush = (Brush)dict["ChartTooltipBorder"];
    }

    var sampleSets = new List<IReadOnlyList<TrafficSample>>
    {
        Array.Empty<TrafficSample>(),
        new[] { new TrafficSample(DateTime.Now, 4096, 1024) },
        Enumerable.Range(0, 60)
            .Select(i => new TrafficSample(DateTime.Now.AddSeconds(i - 59), (i % 15) * 120_000L, (i % 9) * 32_000L))
            .ToList()
    };

    var rtb = new RenderTargetBitmap(600, 160, 96, 96, PixelFormats.Pbgra32);
    foreach (var dict in new[] { dark, light })
    {
        ApplyThemeBrushes(dict);
        for (int idx = 0; idx < sampleSets.Count; idx++)
        {
            chart.Samples = sampleSets[idx];
            chart.Version = idx + 1;
            drawer.Measure(new Size(600, 300));
            drawer.Arrange(new Rect(0, 0, 600, 148));
            drawer.UpdateLayout();
            rtb.Render(drawer);
        }
    }
}));

Console.WriteLine($"\nResult: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;
