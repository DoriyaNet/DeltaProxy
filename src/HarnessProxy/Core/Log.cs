using System.IO;
using System.Text;

namespace HarnessProxy.Core;

public enum LogLevel { Info, Success, Warn, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss");
    public string LevelText => Level switch
    {
        LogLevel.Success => "成功",
        LogLevel.Warn => "警告",
        LogLevel.Error => "错误",
        _ => "信息",
    };
}

/// <summary>全局日志：同时推送给界面并写入 %APPDATA%\HarnessProxy\logs。</summary>
public static class Log
{
    private static readonly object FileLock = new();

    public static event Action<LogEntry>? Written;

    public static string LogDirectory => Path.Combine(AppPaths.DataDirectory, "logs");

    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Success(string message) => Write(LogLevel.Success, message);
    public static void Warn(string message) => Write(LogLevel.Warn, message);
    public static void Error(string message) => Write(LogLevel.Error, message);

    public static void Write(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, message);
        try { Written?.Invoke(entry); } catch { /* UI 不可用时忽略 */ }

        try
        {
            lock (FileLock)
            {
                Directory.CreateDirectory(LogDirectory);
                var file = Path.Combine(LogDirectory, $"{entry.Time:yyyyMMdd}.log");
                File.AppendAllText(file, $"{entry.Time:yyyy-MM-dd HH:mm:ss} [{entry.Level}] {message}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // 日志写入失败不影响主流程
        }
    }
}
