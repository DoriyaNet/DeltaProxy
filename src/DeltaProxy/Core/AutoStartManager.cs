using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DeltaProxy.Core;

/// <summary>基于 Windows 任务计划程序的管理员权限开机自启管理（免 UAC 弹窗）。</summary>
public static class AutoStartManager
{
    public const string TaskName = "DeltaProxy";
    private const string LegacyTaskName = "HarnessProxy";
    public const string AutoStartArg = "--autostart";

    private const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private const int CpOemcp = 1;

    private sealed class Utf16StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.Unicode;
    }

    public static string? GetCurrentExecutablePath()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        if (string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
            return null;

        return path;
    }

    public static string BuildTaskXml(
        string exePath,
        string principalUserId,
        string? triggerUserId = null,
        string arguments = AutoStartArg)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            throw new ArgumentException("可执行文件路径不能为空", nameof(exePath));
        if (string.IsNullOrWhiteSpace(principalUserId))
            throw new ArgumentException("用户标识不能为空", nameof(principalUserId));

        XNamespace ns = TaskNamespace;

        var logonTrigger = new XElement(ns + "LogonTrigger",
            new XElement(ns + "Enabled", "true"));
        if (!string.IsNullOrWhiteSpace(triggerUserId))
            logonTrigger.Add(new XElement(ns + "UserId", triggerUserId));

        var exec = new XElement(ns + "Exec",
            new XElement(ns + "Command", $"\"{exePath}\""));
        if (!string.IsNullOrWhiteSpace(arguments))
            exec.Add(new XElement(ns + "Arguments", arguments));

        var workingDir = Path.GetDirectoryName(exePath);
        if (!string.IsNullOrWhiteSpace(workingDir))
            exec.Add(new XElement(ns + "WorkingDirectory", workingDir));

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(ns + "Task",
                new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Description", "DeltaProxy 开机自动启动")),
                new XElement(ns + "Triggers", logonTrigger),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(ns + "UserId", principalUserId),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "AllowHardTerminate", "false"),
                    new XElement(ns + "StartWhenAvailable", "false"),
                    new XElement(ns + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(ns + "IdleSettings",
                        new XElement(ns + "StopOnIdleEnd", "false"),
                        new XElement(ns + "RestartOnIdle", "false")),
                    new XElement(ns + "AllowStartOnDemand", "true"),
                    new XElement(ns + "Enabled", "true"),
                    new XElement(ns + "Hidden", "false"),
                    new XElement(ns + "RunOnlyIfIdle", "false"),
                    new XElement(ns + "WakeToRun", "false"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(ns + "Priority", "7")),
                new XElement(ns + "Actions",
                    new XAttribute("Context", "Author"),
                    exec)));

        using var sw = new Utf16StringWriter();
        using (var xw = XmlWriter.Create(sw, new XmlWriterSettings
        {
            Indent = true,
            Encoding = Encoding.Unicode,
        }))
        {
            doc.Save(xw);
        }
        return sw.ToString();
    }

    public static (bool IsEnabled, string? CommandPath) ParseTaskXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return (false, null);

        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root is null)
                return (false, null);

            var ns = root.Name.Namespace;
            var settingsEnabledText = root.Element(ns + "Settings")?.Element(ns + "Enabled")?.Value?.Trim();
            bool taskEnabled = !string.Equals(settingsEnabledText, "false", StringComparison.OrdinalIgnoreCase);

            var logonTriggers = root.Element(ns + "Triggers")?.Elements(ns + "LogonTrigger");
            bool hasEnabledLogonTrigger = logonTriggers?.Any(t =>
            {
                var triggerEnabledText = t.Element(ns + "Enabled")?.Value?.Trim();
                return !string.Equals(triggerEnabledText, "false", StringComparison.OrdinalIgnoreCase);
            }) ?? false;

            var commandRaw = root.Element(ns + "Actions")?
                .Element(ns + "Exec")?
                .Element(ns + "Command")?
                .Value;
            var commandPath = string.IsNullOrWhiteSpace(commandRaw)
                ? null
                : commandRaw.Trim().Trim('"');

            return (taskEnabled && hasEnabledLogonTrigger, commandPath);
        }
        catch
        {
            return (false, null);
        }
    }

    public static (bool IsEnabled, string? CommandPath) QueryState(string taskName = TaskName)
    {
        var (exitCode, stdout, _) = RunSchTasks("/Query", "/TN", taskName, "/XML");
        if (exitCode != 0)
            return (false, null);

        return ParseTaskXml(stdout);
    }

    public static bool IsEnabled(string taskName = TaskName) => QueryState(taskName).IsEnabled;

    public static void Enable(string? exePath = null, string taskName = TaskName)
    {
        exePath ??= GetCurrentExecutablePath();
        if (string.IsNullOrWhiteSpace(exePath))
            throw new InvalidOperationException("无法定位 DeltaProxy 可执行文件路径");

        using var id = WindowsIdentity.GetCurrent();
        var principalUserId = id.User?.Value ?? id.Name;
        var triggerUserId = id.Name;

        var xml = BuildTaskXml(exePath, principalUserId, triggerUserId);
        var tempFile = Path.Combine(Path.GetTempPath(), $"DeltaProxy_AutoStart_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempFile, xml, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
            var (exitCode, stdout, stderr) = RunSchTasks("/Create", "/TN", taskName, "/XML", tempFile, "/F");
            if (exitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                throw new InvalidOperationException($"注册开机自启任务失败：{detail.Trim()}");
            }
            TryDeleteLegacyTask(taskName);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    public static void Disable(string taskName = TaskName)
    {
        TryDeleteLegacyTask(taskName);

        var (exitCode, stdout, stderr) = RunSchTasks("/Delete", "/TN", taskName, "/F");
        if (exitCode != 0)
        {
            var (queryCode, _, _) = RunSchTasks("/Query", "/TN", taskName);
            if (queryCode != 0)
                return;

            var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new InvalidOperationException($"删除开机自启任务失败：{detail.Trim()}");
        }
    }

    public static bool SyncExecutablePathIfEnabled(string? exePath = null, string taskName = TaskName)
    {
        var (isEnabled, commandPath) = QueryState(taskName);
        if (!isEnabled)
        {
            if (string.Equals(taskName, TaskName, StringComparison.OrdinalIgnoreCase))
            {
                var (legacyEnabled, _) = QueryState(LegacyTaskName);
                if (legacyEnabled)
                {
                    exePath ??= GetCurrentExecutablePath();
                    if (!string.IsNullOrWhiteSpace(exePath))
                    {
                        Enable(exePath, taskName);
                        Log.Info("已将开机自启任务迁移至 DeltaProxy");
                        return true;
                    }
                }
            }
            return false;
        }

        exePath ??= GetCurrentExecutablePath();
        if (!string.IsNullOrWhiteSpace(exePath) &&
            !string.Equals(commandPath, exePath, StringComparison.OrdinalIgnoreCase))
        {
            Enable(exePath, taskName);
            Log.Info("检测到程序路径变更，已更新开机自启任务路径");
        }
        return true;
    }

    private static void TryDeleteLegacyTask(string currentTaskName)
    {
        if (string.Equals(currentTaskName, LegacyTaskName, StringComparison.OrdinalIgnoreCase))
            return;
        try { RunSchTasks("/Delete", "/TN", LegacyTaskName, "/F"); } catch { }
    }

    private static (int ExitCode, string Stdout, string Stderr) RunSchTasks(params string[] args)
    {
        var schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
        var psi = new ProcessStartInfo(schtasks)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("无法启动 schtasks.exe");

        var outStream = new MemoryStream();
        var errStream = new MemoryStream();
        var outTask = proc.StandardOutput.BaseStream.CopyToAsync(outStream);
        var errTask = proc.StandardError.BaseStream.CopyToAsync(errStream);

        if (!proc.WaitForExit(10000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("执行 schtasks.exe 超时");
        }

        Task.WaitAll(outTask, errTask);
        return (
            proc.ExitCode,
            DecodeConsoleOutput(outStream.ToArray()),
            DecodeConsoleOutput(errStream.ToArray()));
    }

    internal static string DecodeConsoleOutput(byte[] bytes)
    {
        if (bytes.Length == 0)
            return "";

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            int charCount = MultiByteToWideChar(CpOemcp, 0, bytes, bytes.Length, null, 0);
            if (charCount <= 0)
                return Encoding.UTF8.GetString(bytes);

            var chars = new char[charCount];
            int decoded = MultiByteToWideChar(CpOemcp, 0, bytes, bytes.Length, chars, charCount);
            return decoded > 0 ? new string(chars, 0, decoded) : Encoding.UTF8.GetString(bytes);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int MultiByteToWideChar(
        uint codePage,
        uint dwFlags,
        byte[] lpMultiByteStr,
        int cbMultiByte,
        [Out] char[]? lpWideCharStr,
        int cchWideChar);
}
