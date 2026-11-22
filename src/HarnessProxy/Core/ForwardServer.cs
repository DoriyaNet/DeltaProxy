using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace HarnessProxy.Core;

public sealed class HostStat
{
    public string Host { get; init; } = "";
    public long Connections;
    public long BytesUp;
    public long BytesDown;
    public DateTime LastSeen;
    public string? LastError;
}

/// <summary>
/// 本地转发服务：监听 127.0.0.1:443 / [::1]:443（以及可选的 80），
/// 根据 TLS SNI（或 HTTP Host）识别目标域名，通过上游代理原样转发。
/// 不做 TLS 解密，无需安装任何证书。
/// </summary>
public sealed class ForwardServer : IDisposable
{
    private readonly List<TcpListener> _listeners = new();
    private readonly ConcurrentDictionary<string, byte> _inflightHello = new();
    private readonly ConcurrentDictionary<TcpClient, byte> _clients = new();
    private CancellationTokenSource? _cts;
    private HashSet<string> _allowed = new(StringComparer.OrdinalIgnoreCase);
    private ProxySettings _proxy = new();

    public long BytesUp;
    public long BytesDown;
    public long TotalConnections;
    public int ActiveConnections => _clients.Count;
    public bool IsRunning => _cts is not null;
    public bool IsIPv6Listening { get; private set; }
    public int BoundTlsPort { get; private set; }
    public int BoundHttpPort { get; private set; }

    public ConcurrentDictionary<string, HostStat> HostStats { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Update(ProxySettings proxy, IEnumerable<string> hosts)
    {
        _proxy = proxy.Clone();
        _allowed = new HashSet<string>(hosts, StringComparer.OrdinalIgnoreCase);
    }

    public void Start(ProxySettings proxy, IEnumerable<string> hosts, bool listenHttp, int tlsPort = 443, int httpPort = 80, int targetTlsPort = 443, int targetHttpPort = 80)
    {
        if (IsRunning) Stop();
        Update(proxy, hosts);
        _cts = new CancellationTokenSource();
        IsIPv6Listening = false;
        BoundTlsPort = 0;
        BoundHttpPort = 0;

        var endpoints = new List<(IPEndPoint Ep, bool Tls, int TargetPort)>
        {
            (new IPEndPoint(IPAddress.Loopback, tlsPort), true, targetTlsPort),
            (new IPEndPoint(IPAddress.IPv6Loopback, tlsPort), true, targetTlsPort),
        };
        if (listenHttp)
        {
            endpoints.Add((new IPEndPoint(IPAddress.Loopback, httpPort), false, targetHttpPort));
            endpoints.Add((new IPEndPoint(IPAddress.IPv6Loopback, httpPort), false, targetHttpPort));
        }

        try
        {
            foreach (var (ep, tls, targetPort) in endpoints)
            {
                var l = new TcpListener(ep);
                try
                {
                    l.Server.ExclusiveAddressUse = false;
                    l.Start(512);
                }
                catch (SocketException ex) when (!tls)
                {
                    // 80 端口失败不致命
                    Log.Warn($"无法监听 {Format(ep)}（{ex.SocketErrorCode}），HTTP 明文转发不可用：{PortOwner.Describe(ep.Port)}");
                    continue;
                }
                catch (SocketException ex) when (ep.AddressFamily == AddressFamily.InterNetworkV6 && ex.SocketErrorCode == SocketError.AddressFamilyNotSupported)
                {
                    continue;
                }
                catch (SocketException ex)
                {
                    throw new IOException($"无法监听 {Format(ep)}：{ex.SocketErrorCode}。{PortOwner.Describe(ep.Port)}", ex);
                }
                var localEp = (IPEndPoint)l.LocalEndpoint;
                if (tls && ep.AddressFamily == AddressFamily.InterNetwork) BoundTlsPort = localEp.Port;
                if (!tls && ep.AddressFamily == AddressFamily.InterNetwork) BoundHttpPort = localEp.Port;
                if (tls && ep.AddressFamily == AddressFamily.InterNetworkV6) IsIPv6Listening = true;
                _listeners.Add(l);
                _ = AcceptLoopAsync(l, tls, targetPort, _cts.Token);
                Log.Info($"本地转发已监听 {Format(localEp)}");
            }
        }
        catch
        {
            Stop();
            throw;
        }
    }

    private static string Format(IPEndPoint ep) =>
        ep.AddressFamily == AddressFamily.InterNetworkV6 ? $"[{ep.Address}]:{ep.Port}" : ep.ToString();

    public void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        foreach (var l in _listeners)
        {
            try { l.Stop(); } catch { }
        }
        _listeners.Clear();
        foreach (var c in _clients.Keys)
        {
            try { c.Dispose(); } catch { }
        }
        _clients.Clear();
        _inflightHello.Clear();
    }

    private async Task AcceptLoopAsync(TcpListener listener, bool tls, int targetPort, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; continue; }

            client.NoDelay = true;
            _ = Task.Run(() => HandleAsync(client, tls, targetPort, ct), ct);
        }
    }

    private async Task HandleAsync(TcpClient client, bool tls, int targetPort, CancellationToken ct)
    {
        _clients.TryAdd(client, 0);
        Interlocked.Increment(ref TotalConnections);
        string? host = null;
        string? helloKey = null;
        TcpClient? upstream = null;

        try
        {
            var down = client.GetStream();
            byte[] initial;
            int port = targetPort;

            using (var helloCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                helloCts.CancelAfter(TimeSpan.FromSeconds(10));
                if (tls)
                {
                    var hello = await TlsSniParser.ReadClientHelloAsync(down, helloCts.Token);
                    host = hello.ServerName;
                    initial = hello.RawBytes;
                    helloKey = hello.RandomKey;

                    // 回环检测：如果同一个 ClientHello 又回到了本机，说明代理软件把域名按本机 hosts 解析了
                    if (!_inflightHello.TryAdd(helloKey, 0))
                    {
                        helloKey = null;
                        Log.Error($"检测到转发回环：{host}。代理软件使用了系统 hosts 解析该域名（又指回了本机）。" +
                                  "请在代理软件中为该域名走代理节点，或关闭“使用系统 hosts”（Clash/mihomo: dns.use-system-hosts: false）。");
                        return;
                    }
                }
                else
                {
                    (host, initial) = await ReadHttpHostAsync(down, helloCts.Token);
                }
            }

            if (string.IsNullOrEmpty(host))
            {
                Log.Warn("收到未携带 SNI/Host 的连接，已忽略");
                return;
            }

            if (!IsAllowed(host))
            {
                Log.Warn($"拒绝转发未在加速列表中的域名：{host}");
                return;
            }

            var stat = HostStats.GetOrAdd(host, h => new HostStat { Host = h });
            Interlocked.Increment(ref stat.Connections);
            stat.LastSeen = DateTime.Now;

            try
            {
                upstream = await UpstreamConnector.ConnectAsync(_proxy, host, port, ct);
            }
            catch (Exception ex)
            {
                stat.LastError = ex.Message;
                Log.Error($"{host}:{port} 上游连接失败：{ex.Message}");
                return;
            }

            stat.LastError = null;
            var up = upstream.GetStream();
            await up.WriteAsync(initial, ct);
            Interlocked.Add(ref BytesUp, initial.Length);
            Interlocked.Add(ref stat.BytesUp, initial.Length);

            var t1 = PumpAsync(down, up, n => { Interlocked.Add(ref BytesUp, n); Interlocked.Add(ref stat.BytesUp, n); }, upstream.Client, ct);
            var t2 = PumpAsync(up, down, n => { Interlocked.Add(ref BytesDown, n); Interlocked.Add(ref stat.BytesDown, n); }, client.Client, ct);
            await Task.WhenAll(t1, t2);
        }
        catch (OperationCanceledException) { }
        catch (InvalidDataException ex)
        {
            Log.Warn($"无效连接：{ex.Message}");
        }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            Log.Error($"转发 {host} 时发生异常：{ex.Message}");
        }
        finally
        {
            if (helloKey is not null) _inflightHello.TryRemove(helloKey, out _);
            _clients.TryRemove(client, out _);
            try { upstream?.Dispose(); } catch { }
            try { client.Dispose(); } catch { }
        }
    }

    private bool IsAllowed(string host)
    {
        var set = _allowed;
        if (set.Contains(host)) return true;
        return false;
    }

    private static async Task PumpAsync(NetworkStream from, NetworkStream to, Action<int> onBytes, Socket toSocket, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                int n = await from.ReadAsync(buffer, ct);
                if (n == 0) break;
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
                onBytes(n);
            }
        }
        catch { }
        finally
        {
            try { toSocket.Shutdown(SocketShutdown.Send); } catch { }
        }
    }

    private static async Task<(string? Host, byte[] Raw)> ReadHttpHostAsync(NetworkStream s, CancellationToken ct)
    {
        var buf = new MemoryStream();
        var chunk = new byte[4096];
        while (buf.Length < 32 * 1024)
        {
            int n = await s.ReadAsync(chunk, ct);
            if (n == 0) break;
            buf.Write(chunk, 0, n);
            var text = Encoding.ASCII.GetString(buf.GetBuffer(), 0, (int)buf.Length);
            int end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            if (end < 0) continue;

            foreach (var line in text[..end].Split("\r\n"))
            {
                if (line.StartsWith("Host:", StringComparison.OrdinalIgnoreCase))
                {
                    var h = line[5..].Trim();
                    var colon = h.LastIndexOf(':');
                    if (colon > 0 && !h.EndsWith(']')) h = h[..colon];
                    return (h.ToLowerInvariant(), buf.ToArray());
                }
            }
            return (null, buf.ToArray());
        }
        return (null, buf.ToArray());
    }

    public void ResetStats()
    {
        Interlocked.Exchange(ref BytesUp, 0);
        Interlocked.Exchange(ref BytesDown, 0);
        Interlocked.Exchange(ref TotalConnections, 0);
        HostStats.Clear();
    }

    public void Dispose() => Stop();
}
