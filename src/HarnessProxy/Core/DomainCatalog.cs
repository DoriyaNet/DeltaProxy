namespace HarnessProxy.Core;

public sealed record DomainGroupDefinition(
    string Id,
    string Name,
    string Description,
    string Glyph,
    string Color,
    bool DefaultEnabled,
    IReadOnlyList<string> Hosts);

/// <summary>
/// Antigravity 用到的域名（从 language_server.exe 与 app.asar 中提取）。
/// </summary>
public static class DomainCatalog
{
    public static readonly IReadOnlyList<DomainGroupDefinition> Groups = new List<DomainGroupDefinition>
    {
        new("auth", "账号登录 / Token 刷新",
            "Google OAuth 登录、access_token 刷新、用户信息",
            "\uE8D7", "#F59E0B", true,
            new[]
            {
                "oauth2.googleapis.com",
                "accounts.google.com",
                "www.googleapis.com",
                "openidconnect.googleapis.com",
                "auth.cloud.goog",
            }),

        new("agent", "Agent / 模型服务",
            "Cloud Code 后端：对话、补全、Agent 任务",
            "\uE945", "#3B82F6", true,
            new[]
            {
                "cloudcode-pa.googleapis.com",
                "daily-cloudcode-pa.googleapis.com",
                "generativelanguage.googleapis.com",
                "aicode.googleapis.com",
            }),

        new("cloud", "Google Cloud 扩展",
            "Vertex AI、IAM 凭据等（使用 GCP 项目时需要）",
            "\uE753", "#10B981", false,
            new[]
            {
                "aiplatform.googleapis.com",
                "iamcredentials.googleapis.com",
                "cloudresourcemanager.googleapis.com",
                "serviceusage.googleapis.com",
            }),

        new("update", "自动更新 / 静态资源",
            "客户端更新检查、字体与静态资源",
            "\uE896", "#A855F7", false,
            new[]
            {
                "antigravity-hub-auto-updater-974169037036.us-central1.run.app",
                "storage.googleapis.com",
                "antigravity.goog",
                "fonts.googleapis.com",
                "fonts.gstatic.com",
                "www.gstatic.com",
            }),
    };

    public static bool IsValidHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253) return false;
        if (host.Contains('*') || host.Contains('/') || host.Contains(':')) return false;
        return Uri.CheckHostName(host) == UriHostNameType.Dns && host.Contains('.');
    }

    public static string NormalizeHost(string line)
    {
        var h = line.Trim();
        var hash = h.IndexOf('#');
        if (hash >= 0) h = h[..hash].Trim();
        if (h.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) h = h[7..];
        if (h.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) h = h[8..];
        var slash = h.IndexOf('/');
        if (slash >= 0) h = h[..slash];
        return h.Trim().TrimEnd('.').ToLowerInvariant();
    }
}
