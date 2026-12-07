using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace DeltaProxy.Core;

/// <summary>
/// 管理系统 hosts 文件，所有改动都包裹在标记块中，停止/退出/崩溃后重启时自动清理。
/// </summary>
public static class HostsManager
{
    private const string BeginMarker = "# >>> DeltaProxy BEGIN (自动生成，请勿手动修改) >>>";
    private const string EndMarker = "# <<< DeltaProxy END <<<";
    private const string LegacyBeginMarker = "# >>> HarnessProxy BEGIN (自动生成，请勿手动修改) >>>";
    private const string LegacyEndMarker = "# <<< HarnessProxy END <<<";

    public static string HostsPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    public static void Apply(IEnumerable<string> hosts, bool includeIPv6 = true)
    {
        var list = hosts.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var lines = ReadLines();
        var cleaned = ApplyToLines(lines, list, includeIPv6);
        Write(cleaned);
        FlushDns();
        Log.Info($"已写入 hosts：{list.Count} 个域名");
    }

    internal static List<string> ApplyToLines(List<string> lines, IReadOnlyList<string> hosts, bool includeIPv6 = true)
    {
        var cleaned = Strip(lines);

        // 去掉末尾多余空行
        while (cleaned.Count > 0 && string.IsNullOrWhiteSpace(cleaned[^1])) cleaned.RemoveAt(cleaned.Count - 1);

        cleaned.Add("");
        cleaned.Add(BeginMarker);
        foreach (var h in hosts)
        {
            cleaned.Add($"127.0.0.1 {h}");
            if (includeIPv6) cleaned.Add($"::1 {h}");
        }
        cleaned.Add(EndMarker);
        return cleaned;
    }

    public static bool Restore()
    {
        var lines = ReadLines();
        if (!lines.Any(l => IsBeginMarker(l.Trim()))) return false;
        var cleaned = Strip(lines);
        while (cleaned.Count > 0 && string.IsNullOrWhiteSpace(cleaned[^1])) cleaned.RemoveAt(cleaned.Count - 1);
        Write(cleaned);
        FlushDns();
        Log.Info("已还原 hosts 文件");
        return true;
    }

    public static bool HasEntries() => ReadLines().Any(l => IsBeginMarker(l.Trim()));

    /// <summary>查找 hosts 中（标记块之外）与加速域名冲突的条目。</summary>
    public static List<string> FindConflicts(IEnumerable<string> hosts)
    {
        var set = new HashSet<string>(hosts, StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var line in Strip(ReadLines()))
        {
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            var parts = t.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Skip(1).Any(p => set.Contains(p))) result.Add(t);
        }
        return result;
    }

    private static bool IsBeginMarker(string trimmedLine) =>
        trimmedLine == BeginMarker || trimmedLine == LegacyBeginMarker;

    private static bool IsEndMarker(string trimmedLine) =>
        trimmedLine == EndMarker || trimmedLine == LegacyEndMarker;

    internal static List<string> Strip(List<string> lines)
    {
        var result = new List<string>();
        bool inBlock = false;
        foreach (var l in lines)
        {
            var t = l.Trim();
            if (IsBeginMarker(t)) { inBlock = true; continue; }
            if (IsEndMarker(t)) { inBlock = false; continue; }
            if (!inBlock) result.Add(l);
        }
        // 去除我们插入的前导空行
        return result;
    }

    private static List<string> ReadLines()
    {
        if (!File.Exists(HostsPath)) return new List<string>();
        return File.ReadAllLines(HostsPath, Encoding.UTF8).ToList();
    }

    private static void Write(List<string> lines)
    {
        var path = HostsPath;
        var attrs = File.Exists(path) ? File.GetAttributes(path) : FileAttributes.Normal;
        if (attrs.HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);

        try
        {
            var backup = Path.Combine(AppPaths.DataDirectory, "hosts.backup");
            if (!File.Exists(backup) && File.Exists(path)) File.Copy(path, backup);

            // hosts 不能带 BOM
            File.WriteAllText(path, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false));
        }
        catch (UnauthorizedAccessException)
        {
            throw new IOException("没有权限写入 hosts 文件。请以管理员身份运行，或检查杀毒软件是否锁定了 hosts。");
        }
        catch (IOException ex)
        {
            throw new IOException($"写入 hosts 文件失败（可能被杀毒软件拦截）：{ex.Message}", ex);
        }
        finally
        {
            if (attrs.HasFlag(FileAttributes.ReadOnly))
                try { File.SetAttributes(path, attrs); } catch { }
        }
    }

    [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
    private static extern bool DnsFlushResolverCache();

    public static void FlushDns()
    {
        try { DnsFlushResolverCache(); } catch { }
    }
}

public static class PortOwner
{
    /// <summary>描述当前占用端口的进程（解析 netstat -ano）。</summary>
    public static string Describe(int port)
    {
        try
        {
            var psi = new ProcessStartInfo("netstat", "-ano -p TCP")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.Default,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);

            foreach (var line in output.Split('\n'))
            {
                var parts = line.Split((char[])[' ', '\t', '\r'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 5 || parts[0] != "TCP" || parts[3] != "LISTENING") continue;
                if (!parts[1].EndsWith(":" + port)) continue;
                if (!int.TryParse(parts[4], out var pid)) continue;
                string name;
                try { name = pid == 4 ? "System (HTTP.sys / IIS)" : Process.GetProcessById(pid).ProcessName; }
                catch { name = "未知进程"; }
                return $"端口 {port} 已被 {name} (PID {pid}) 占用，请关闭它（例如 Steam++ 的加速、IIS、VMware 共享等）后重试。";
            }
        }
        catch { }
        return $"端口 {port} 可能被其他程序占用。";
    }
}
