using System.Diagnostics;
using System.IO;
using System.Net.Security;
using System.Text;

namespace HarnessProxy.Core;

public sealed record DetectedProxy(string Name, string Host, int Port, ProxyType Type)
{
    public string Display => $"{Name}  ·  {(Type == ProxyType.Socks5 ? "SOCKS5" : "HTTP")} {Host}:{Port}";
}

public static class ProxyTools
{
    private static readonly (int Port, string Name)[] CommonPorts =
    {
        (7890, "Clash / Mihomo (混合端口)"),
        (7891, "Clash (SOCKS 端口)"),
        (7897, "Clash Verge (混合端口)"),
        (7898, "Clash Verge"),
        (10808, "v2rayN (SOCKS)"),
        (10809, "v2rayN (HTTP)"),
        (1080, "Shadowsocks / 通用 SOCKS5"),
        (1081, "通用 HTTP/SOCKS"),
        (2080, "sing-box / NekoRay"),
        (2081, "NekoRay (HTTP)"),
        (8889, "Qv2ray / 通用 HTTP"),
        (8080, "通用 HTTP"),
        (20171, "v2rayA (HTTP)"),
        (20170, "v2rayA (SOCKS)"),
        (33210, "Surge / ClashX"),
    };

    public static async Task<List<DetectedProxy>> DetectAsync()
    {
        var tasks = CommonPorts.Select(async cp =>
        {
            if (!await UpstreamConnector.IsPortOpenAsync("127.0.0.1", cp.Port)) return null;
            var type = await UpstreamConnector.ProbeProxyTypeAsync("127.0.0.1", cp.Port);
            return type is null ? null : new DetectedProxy(cp.Name, "127.0.0.1", cp.Port, type.Value);
        });
        var results = await Task.WhenAll(tasks);
        return results.Where(r => r is not null).Select(r => r!).ToList();
    }

    /// <summary>通过代理访问目标 HTTPS 站点，返回耗时与 HTTP 状态。</summary>
    public static async Task<(bool Ok, string Message, long Ms)> TestAsync(ProxySettings proxy, string host = "oauth2.googleapis.com")
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var client = await UpstreamConnector.ConnectAsync(proxy, host, 443, cts.Token);
            using var ssl = new SslStream(client.GetStream(), false);
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts.Token);

            var req = $"GET / HTTP/1.1\r\nHost: {host}\r\nUser-Agent: HarnessProxy/1.0\r\nConnection: close\r\n\r\n";
            await ssl.WriteAsync(Encoding.ASCII.GetBytes(req), cts.Token);
            var buf = new byte[256];
            int n = await ssl.ReadAtLeastAsync(buf, 12, false, cts.Token);
            sw.Stop();
            var status = Encoding.ASCII.GetString(buf, 0, n).Split("\r\n")[0];
            return (true, $"连接成功 · {status}", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var msg = ex is OperationCanceledException ? "连接超时（15 秒）" : ex.Message;
            if (ex is System.Security.Authentication.AuthenticationException)
                msg = "TLS 握手失败，代理可能未能正确连接到 Google：" + ex.Message;
            return (false, msg, sw.ElapsedMilliseconds);
        }
    }
}

/// <summary>启动器模式：带代理环境变量重新启动 Antigravity。</summary>
public static class AntigravityLauncher
{
    public static string? FindExecutable(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;

        var running = Process.GetProcessesByName("Antigravity")
            .Select(p => { try { return p.MainModule?.FileName; } catch { return null; } })
            .FirstOrDefault(f => f is not null);
        if (running is not null) return running;

        var candidates = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "antigravity", "Antigravity.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Antigravity", "Antigravity.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Antigravity", "Antigravity.exe"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public static bool IsRunning() => Process.GetProcessesByName("Antigravity").Length > 0;

    public static async Task CloseRunningAsync()
    {
        foreach (var p in Process.GetProcessesByName("Antigravity"))
        {
            try { p.CloseMainWindow(); } catch { }
        }
        for (int i = 0; i < 30 && IsRunning(); i++) await Task.Delay(200);

        foreach (var name in new[] { "Antigravity", "language_server" })
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                try
                {
                    if (name == "language_server" && !(p.MainModule?.FileName?.Contains("antigravity", StringComparison.OrdinalIgnoreCase) ?? false))
                        continue;
                    p.Kill(entireProcessTree: true);
                }
                catch { }
            }
        }
        for (int i = 0; i < 25 && IsRunning(); i++) await Task.Delay(200);
    }

    public static void Launch(string exe, ProxySettings proxy)
    {
        var url = proxy.ToUrl();
        // cmd 中 % 需要转义
        string Esc(string s) => s.Replace("%", "%%").Replace("\"", "");

        // 本程序以管理员身份运行；为避免 Antigravity 也被提权，
        // 生成一个启动脚本并交给 explorer.exe 以普通用户权限执行。
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        foreach (var key in new[] { "HTTPS_PROXY", "HTTP_PROXY", "ALL_PROXY" })
            sb.AppendLine($"set \"{key}={Esc(url)}\"");
        sb.AppendLine("set \"NO_PROXY=localhost,127.0.0.1,::1\"");
        sb.AppendLine($"start \"\" \"{exe}\" --proxy-server={Esc(proxy.ToUrl(includeCredentials: false))} \"--proxy-bypass-list=<local>;127.0.0.1;localhost\"");

        var script = Path.Combine(AppPaths.DataDirectory, "launch-antigravity.cmd");
        File.WriteAllText(script, sb.ToString(), new UTF8Encoding(false));

        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { script }, UseShellExecute = false });
        Log.Success($"已通过启动器模式启动 Antigravity（代理：{proxy.ToUrl(false)}）");
    }
}
