namespace HarnessProxy.Core;

public sealed record DomainCategoryDefinition(
    string Id,
    string Name,
    string Glyph);

public sealed record DomainGroupDefinition(
    string Id,
    string Name,
    string Description,
    string Glyph,
    string Color,
    bool DefaultEnabled,
    IReadOnlyList<string> Hosts);

public sealed record DomainServiceDefinition(
    string Id,
    string CategoryId,
    string Name,
    string Badge,
    string Description,
    string Glyph,
    string Color,
    bool DefaultExpanded,
    IReadOnlyList<DomainGroupDefinition> Groups);

/// <summary>
/// 加速服务与域名目录（支持 Antigravity、Codex、GitHub 的分类与多级加速规则）。
/// </summary>
public static class DomainCatalog
{
    public static readonly IReadOnlyList<DomainCategoryDefinition> Categories = new List<DomainCategoryDefinition>
    {
        new("all", "全部服务", "\uE71D"),
        new("ai", "AI 编程", "\uE945"),
        new("dev", "代码平台", "\uE943"),
        new("community", "规则库", "\uE8F1"),
    };

    public static readonly IReadOnlyList<DomainServiceDefinition> Services = new List<DomainServiceDefinition>
    {
        new("antigravity", "ai", "Antigravity", "AI IDE",
            "Google Antigravity IDE 登录认证、Cloud Code 模型对话与更新服务",
            "\uE945", "#3B82F6", true,
            new List<DomainGroupDefinition>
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
            }),

        new("codex", "ai", "Codex (OpenAI)", "AI Agent",
            "OpenAI Codex CLI / IDE 扩展、ChatGPT 登录认证与 API 模型服务",
            "\uE756", "#10B981", false,
            new List<DomainGroupDefinition>
            {
                new("codex.auth", "账号登录 / OAuth 认证",
                    "ChatGPT 账号登录、OAuth 授权与 API 控制台",
                    "\uE8D7", "#F59E0B", true,
                    new[]
                    {
                        "auth.openai.com",
                        "auth0.openai.com",
                        "platform.openai.com",
                        "auth.api.openai.org",
                        "platform.api.openai.org",
                    }),

                new("codex.api", "Codex / 模型与云端 Agent",
                    "OpenAI Responses / Chat API、Codex CLI 与云端任务通信",
                    "\uE945", "#10B981", true,
                    new[]
                    {
                        "api.openai.com",
                        "api.openai.org",
                        "chatgpt.com",
                        "chat.openai.com",
                        "codex-cloud-backend.chatgpt.com",
                        "ab.chatgpt.com",
                    }),

                new("codex.static", "文档门户 / 静态资源",
                    "OpenAI 官网、开发者文档与前端静态资源",
                    "\uE896", "#64748B", false,
                    new[]
                    {
                        "openai.com",
                        "www.openai.com",
                        "developers.openai.com",
                        "help.openai.com",
                        "community.openai.com",
                        "learn.chatgpt.com",
                        "cdn.oaistatic.com",
                        "persistent.oaistatic.com",
                        "files.oaiusercontent.com",
                    }),
            }),

        new("github", "dev", "GitHub", "Git & Dev",
            "GitHub 网页浏览、Git 仓库克隆推送、Release/Raw 下载与 Copilot 服务",
            "\uE943", "#A855F7", false,
            new List<DomainGroupDefinition>
            {
                new("github.web", "主站网页 / REST & GraphQL API",
                    "GitHub 主站访问、账号登录、Gist 与 API 接口",
                    "\uE774", "#A855F7", true,
                    new[]
                    {
                        "github.com",
                        "www.github.com",
                        "api.github.com",
                        "gist.github.com",
                        "uploads.github.com",
                        "collector.github.com",
                        "alive.github.com",
                        "githubstatus.com",
                        "www.githubstatus.com",
                    }),

                new("github.raw", "Raw / Release / 源码包下载",
                    "仓库文件直链、Release 附件、Archive 下载与 Git LFS 对象",
                    "\uE896", "#3B82F6", true,
                    new[]
                    {
                        "raw.githubusercontent.com",
                        "codeload.github.com",
                        "objects.githubusercontent.com",
                        "release-assets.githubusercontent.com",
                        "github-releases.githubusercontent.com",
                        "gist.githubusercontent.com",
                        "cloud.githubusercontent.com",
                        "github-cloud.s3.amazonaws.com",
                    }),

                new("github.assets", "前端静态资源 / 头像与图片",
                    "页面样式脚本、用户头像、Issue/PR 贴图与 Camo 代理",
                    "\uEB9F", "#10B981", true,
                    new[]
                    {
                        "github.githubassets.com",
                        "opengraph.githubassets.com",
                        "avatars.githubusercontent.com",
                        "camo.githubusercontent.com",
                        "user-images.githubusercontent.com",
                        "private-user-images.githubusercontent.com",
                        "favicons.githubusercontent.com",
                        "media.githubusercontent.com",
                        "desktop.githubusercontent.com",
                    }),

                new("github.copilot", "GitHub Copilot & Packages",
                    "Copilot 代码补全/对话接口、Container/NPM/NuGet 软件包仓库",
                    "\uE945", "#F59E0B", false,
                    new[]
                    {
                        "api.githubcopilot.com",
                        "copilot-proxy.githubusercontent.com",
                        "api.individual.githubcopilot.com",
                        "api.business.githubcopilot.com",
                        "copilot-telemetry.githubusercontent.com",
                        "ghcr.io",
                        "pkg-containers.githubusercontent.com",
                        "npm.pkg.github.com",
                        "nuget.pkg.github.com",
                        "github.io",
                    }),
            }),
    };

    public static readonly IReadOnlyList<DomainGroupDefinition> Groups =
        Services.SelectMany(s => s.Groups).ToList();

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
