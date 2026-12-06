using System.Buffers.Binary;
using System.IO;
using System.Net.Http;
using System.Text;

namespace HarnessProxy.Core;

public enum GeoSiteDomainType
{
    Plain = 0,
    Regex = 1,
    Domain = 2,
    Full = 3,
}

public sealed record GeoSiteDomainRule(
    GeoSiteDomainType Type,
    string Value,
    IReadOnlyList<string> Attributes);

public sealed record GeoSiteEntry(
    string Tag,
    IReadOnlyList<GeoSiteDomainRule> Rules,
    bool IsBuiltIn = false);

public sealed record GeoSitePresetMeta(
    string Tag,
    string DisplayName,
    string CategoryId,
    string Badge,
    string Description,
    string Glyph,
    string Color,
    string SearchKeywords);

public sealed record GeoSiteSearchMatch(
    GeoSiteEntry Entry,
    string DisplayName,
    string CategoryId,
    string Badge,
    string Description,
    string SourceLabel,
    int CoreHostCount,
    int WwwHostCount,
    int CnHostCount,
    int SkippedRuleCount,
    IReadOnlyList<string> SampleHosts,
    IReadOnlyList<string> PreviewHosts,
    int TotalUsableHosts);

/// <summary>
/// 纯 C# 解析 v2fly dlc.dat / geosite.dat（Protobuf GeoSiteList）以及 domain-list-community/data 文本规则。
/// </summary>
public static class GeoSiteParser
{
    public static IReadOnlyList<GeoSiteEntry> ParseDat(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) throw new InvalidDataException("GeoSite 数据为空");

        var list = new List<GeoSiteEntry>();
        int pos = 0;
        while (pos < data.Length)
        {
            var (field, wireType) = ReadTag(data, ref pos);
            if (field == 1 && wireType == 2)
            {
                var slice = ReadBytes(data, ref pos);
                var entry = ParseGeoSite(slice);
                if (!string.IsNullOrWhiteSpace(entry.Tag))
                    list.Add(entry);
            }
            else
            {
                SkipField(data, ref pos, wireType);
            }
        }

        if (list.Count == 0)
            throw new InvalidDataException("未在 GeoSite 文件中解析到有效规则条目");

        return list;
    }

    private static GeoSiteEntry ParseGeoSite(ReadOnlySpan<byte> data)
    {
        string tag = "";
        var rules = new List<GeoSiteDomainRule>();
        int pos = 0;
        while (pos < data.Length)
        {
            var (field, wireType) = ReadTag(data, ref pos);
            if (field == 1 && wireType == 2)
            {
                tag = ReadString(data, ref pos).Trim().ToLowerInvariant();
            }
            else if (field == 2 && wireType == 2)
            {
                var slice = ReadBytes(data, ref pos);
                var rule = ParseDomain(slice);
                if (!string.IsNullOrWhiteSpace(rule.Value))
                    rules.Add(rule);
            }
            else
            {
                SkipField(data, ref pos, wireType);
            }
        }
        return new GeoSiteEntry(tag, rules, IsBuiltIn: false);
    }

    private static GeoSiteDomainRule ParseDomain(ReadOnlySpan<byte> data)
    {
        var type = GeoSiteDomainType.Plain;
        string value = "";
        List<string>? attrs = null;
        int pos = 0;
        while (pos < data.Length)
        {
            var (field, wireType) = ReadTag(data, ref pos);
            if (field == 1 && wireType == 0)
            {
                type = (GeoSiteDomainType)(int)ReadVarint(data, ref pos);
            }
            else if (field == 2 && wireType == 2)
            {
                value = ReadString(data, ref pos).Trim();
            }
            else if (field == 3 && wireType == 2)
            {
                var slice = ReadBytes(data, ref pos);
                var attr = ParseAttribute(slice);
                if (!string.IsNullOrEmpty(attr))
                {
                    attrs ??= new List<string>();
                    attrs.Add(attr);
                }
            }
            else
            {
                SkipField(data, ref pos, wireType);
            }
        }

        return new GeoSiteDomainRule(
            type,
            type == GeoSiteDomainType.Regex ? value : value.ToLowerInvariant(),
            (IReadOnlyList<string>?)attrs ?? Array.Empty<string>());
    }

    private static string ParseAttribute(ReadOnlySpan<byte> data)
    {
        string key = "";
        int pos = 0;
        while (pos < data.Length)
        {
            var (field, wireType) = ReadTag(data, ref pos);
            if (field == 1 && wireType == 2)
            {
                key = ReadString(data, ref pos).Trim().ToLowerInvariant();
            }
            else
            {
                SkipField(data, ref pos, wireType);
            }
        }
        return key;
    }

    public static GeoSiteEntry ParseText(string tag, string text, Func<string, string?>? includeResolver = null)
    {
        var cleanTag = string.IsNullOrWhiteSpace(tag) ? "custom" : tag.Trim().ToLowerInvariant();
        var rules = new List<GeoSiteDomainRule>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { cleanTag };
        ParseTextInternal(text, rules, includeResolver, visited);
        return new GeoSiteEntry(cleanTag, rules, IsBuiltIn: false);
    }

    private static void ParseTextInternal(
        string text,
        List<GeoSiteDomainRule> output,
        Func<string, string?>? includeResolver,
        HashSet<string> visited)
    {
        using var reader = new StringReader(text ?? "");
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            var hash = rawLine.IndexOf('#');
            var line = (hash >= 0 ? rawLine[..hash] : rawLine).Trim();
            if (line.Length == 0) continue;

            var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) continue;

            var ruleToken = tokens[0];
            var attrs = new List<string>();
            for (int i = 1; i < tokens.Length; i++)
            {
                if (tokens[i].StartsWith('@') && tokens[i].Length > 1)
                    attrs.Add(tokens[i][1..].ToLowerInvariant());
            }

            if (ruleToken.StartsWith("include:", StringComparison.OrdinalIgnoreCase))
            {
                var incTag = ruleToken[8..].Trim().ToLowerInvariant();
                if (incTag.Length == 0 || includeResolver is null || !visited.Add(incTag))
                    continue;

                var incContent = includeResolver(incTag);
                if (!string.IsNullOrWhiteSpace(incContent))
                {
                    if (attrs.Count == 0)
                    {
                        ParseTextInternal(incContent, output, includeResolver, visited);
                    }
                    else
                    {
                        var temp = new List<GeoSiteDomainRule>();
                        ParseTextInternal(incContent, temp, includeResolver, visited);
                        foreach (var r in temp)
                        {
                            if (MatchesAttributeFilters(r.Attributes, attrs))
                                output.Add(r);
                        }
                    }
                }
                continue;
            }

            GeoSiteDomainType type;
            string value;
            if (ruleToken.StartsWith("full:", StringComparison.OrdinalIgnoreCase))
            {
                type = GeoSiteDomainType.Full;
                value = ruleToken[5..].Trim().ToLowerInvariant();
            }
            else if (ruleToken.StartsWith("domain:", StringComparison.OrdinalIgnoreCase))
            {
                type = GeoSiteDomainType.Domain;
                value = ruleToken[7..].Trim().ToLowerInvariant();
            }
            else if (ruleToken.StartsWith("keyword:", StringComparison.OrdinalIgnoreCase))
            {
                type = GeoSiteDomainType.Plain;
                value = ruleToken[8..].Trim().ToLowerInvariant();
            }
            else if (ruleToken.StartsWith("regexp:", StringComparison.OrdinalIgnoreCase))
            {
                type = GeoSiteDomainType.Regex;
                value = ruleToken[7..].Trim();
            }
            else
            {
                type = GeoSiteDomainType.Domain;
                value = ruleToken.Trim().ToLowerInvariant();
            }

            if (value.Length > 0)
                output.Add(new GeoSiteDomainRule(type, value, attrs));
        }
    }

    private static bool MatchesAttributeFilters(IReadOnlyList<string> ruleAttrs, IReadOnlyList<string> filters)
    {
        foreach (var f in filters)
        {
            if (f.StartsWith('!') || f.StartsWith('-'))
            {
                var neg = f[1..];
                if (ruleAttrs.Contains(neg, StringComparer.OrdinalIgnoreCase))
                    return false;
            }
            else
            {
                if (!ruleAttrs.Contains(f, StringComparer.OrdinalIgnoreCase))
                    return false;
            }
        }
        return true;
    }

    private static (int Field, int WireType) ReadTag(ReadOnlySpan<byte> data, ref int pos)
    {
        var raw = ReadVarint(data, ref pos);
        int field = (int)(raw >> 3);
        int wireType = (int)(raw & 0x7);
        if (field <= 0) throw new InvalidDataException("Protobuf 字段编号无效");
        return (field, wireType);
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int pos)
    {
        ulong result = 0;
        int shift = 0;
        while (pos < data.Length)
        {
            byte b = data[pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return result;
            shift += 7;
            if (shift >= 64) throw new InvalidDataException("Protobuf Varint 过长");
        }
        throw new InvalidDataException("Protobuf 数据意外截断");
    }

    private static ReadOnlySpan<byte> ReadBytes(ReadOnlySpan<byte> data, ref int pos)
    {
        var lenU = ReadVarint(data, ref pos);
        if (lenU > int.MaxValue || pos + (int)lenU > data.Length)
            throw new InvalidDataException("Protobuf 长度字段越界");
        int len = (int)lenU;
        var slice = data.Slice(pos, len);
        pos += len;
        return slice;
    }

    private static string ReadString(ReadOnlySpan<byte> data, ref int pos) =>
        Encoding.UTF8.GetString(ReadBytes(data, ref pos));

    private static void SkipField(ReadOnlySpan<byte> data, ref int pos, int wireType)
    {
        switch (wireType)
        {
            case 0:
                ReadVarint(data, ref pos);
                break;
            case 1:
                if (pos + 8 > data.Length) throw new InvalidDataException("Protobuf Fixed64 越界");
                pos += 8;
                break;
            case 2:
                ReadBytes(data, ref pos);
                break;
            case 5:
                if (pos + 4 > data.Length) throw new InvalidDataException("Protobuf Fixed32 越界");
                pos += 4;
                break;
            default:
                throw new InvalidDataException($"不支持的 Protobuf WireType: {wireType}");
        }
    }
}

/// <summary>
/// v2fly GeoSite 规则库管理器：支持内置精选离线库、完整 dlc.dat 在线更新、本地文件导入、中文别名搜索及一键服务转换。
/// </summary>
public sealed class GeoSiteCatalog
{
    public const int MaxPreviewHosts = 80;
    public const int MaxWwwSupplements = 100;

    public static readonly string[] DefaultQuickTags =
    {
        "anthropic", "cursor", "discord", "steam",
        "docker", "huggingface", "jetbrains", "notion",
        "youtube", "twitter", "telegram", "cloudflare",
    };

    private static readonly string[] ProxyDownloadUrls =
    {
        "https://github.com/v2fly/domain-list-community/releases/latest/download/dlc.dat",
        "https://cdn.jsdelivr.net/gh/Loyalsoldier/v2ray-rules-dat@release/geosite.dat",
    };

    private static readonly string[] DirectDownloadUrls =
    {
        "https://cdn.jsdelivr.net/gh/Loyalsoldier/v2ray-rules-dat@release/geosite.dat",
        "https://github.com/v2fly/domain-list-community/releases/latest/download/dlc.dat",
    };

    public static readonly IReadOnlyList<GeoSitePresetMeta> Presets = new List<GeoSitePresetMeta>
    {
        new("anthropic", "Anthropic (Claude)", "ai", "AI", "Claude 网页、Claude Code 与 Anthropic API 服务", "\uE945", "#D97706", "claude anthropic claude.ai ai 人工智能"),
        new("cursor", "Cursor AI IDE", "ai", "AI IDE", "Cursor 编辑器登录、模型对话、自动补全与扩展服务", "\uE945", "#3B82F6", "cursor ide editor ai 编辑器 编程"),
        new("windsurf", "Windsurf (Codeium)", "ai", "AI IDE", "Windsurf / Codeium AI 编辑器与代码补全服务", "\uE945", "#10B981", "windsurf codeium ide ai 编辑器"),
        new("huggingface", "Hugging Face", "ai", "AI Hub", "模型权重、数据集下载与 Spaces 托管平台", "\uE896", "#F59E0B", "huggingface hf 模型 权重 数据集 ai"),
        new("perplexity", "Perplexity AI", "ai", "AI Search", "Perplexity AI 搜索与对话服务", "\uE721", "#06B6D4", "perplexity pplx ai 搜索"),
        new("xai", "xAI (Grok)", "ai", "AI", "Grok 对话、xAI 控制台与 API 服务", "\uE945", "#A855F7", "xai grok 马斯克 ai"),
        new("openai", "OpenAI (GeoSite)", "ai", "AI", "v2fly 社区维护的完整 OpenAI / ChatGPT 域名集", "\uE756", "#10B981", "openai chatgpt codex sora gpt"),
        new("google-gemini", "Google Gemini", "ai", "AI", "Gemini 网页端与 Google AI Studio 服务", "\uE945", "#3B82F6", "gemini bard aistudio google ai"),
        new("google", "Google 服务全集", "community", "Search", "Google 搜索、账号、YouTube 之外的常用 Google 域名", "\uE774", "#3B82F6", "google 谷歌 搜索 gstatic"),
        new("github", "GitHub (GeoSite)", "dev", "Git & Dev", "v2fly 社区维护的完整 GitHub 相关域名列表", "\uE943", "#A855F7", "github git 仓库 copilot"),
        new("gitlab", "GitLab", "dev", "Git & Dev", "GitLab 代码托管、Registry 与 CI/CD 服务", "\uE943", "#F97316", "gitlab git 代码托管"),
        new("docker", "Docker Hub & Registry", "dev", "Container", "Docker 镜像仓库、认证中心与官方文档", "\uE753", "#0EA5E9", "docker hub 镜像 容器 container"),
        new("jetbrains", "JetBrains", "dev", "IDE", "JetBrains 账号激活、插件市场与 Toolbox 更新", "\uE943", "#EC4899", "jetbrains idea pycharm goland webstorm rider 插件"),
        new("vercel", "Vercel", "dev", "Cloud", "Vercel 前端托管、控制台与边缘服务", "\uE753", "#FAFAFA", "vercel nextjs 部署 前端"),
        new("cloudflare", "Cloudflare", "dev", "Network", "Cloudflare 控制台、Pages、Workers 与 API", "\uE753", "#F97316", "cloudflare cf workers pages cdn"),
        new("npm", "npm Registry", "dev", "Package", "Node.js npm 官方包仓库与网站", "\uE7B8", "#EF4444", "npm nodejs javascript 包管理"),
        new("pypi", "PyPI (Python)", "dev", "Package", "Python PyPI 官方包索引与文件下载", "\uE7B8", "#3B82F6", "pypi python pip 包管理"),
        new("stackoverflow", "Stack Overflow", "dev", "Dev Q&A", "Stack Overflow 与 Stack Exchange 问答社区", "\uE8F2", "#F59E0B", "stackoverflow stackexchange 问答"),
        new("rust", "Rust / Crates.io", "dev", "Package", "Rustup 工具链与 Crates.io 官方包仓库", "\uE7B8", "#F97316", "rust crates cargo rustup"),
        new("golang", "Go Modules / Proxy", "dev", "Package", "Go 语言官网与官方模块文档", "\uE7B8", "#06B6D4", "golang go pkg"),
        new("discord", "Discord", "community", "Social", "Discord 聊天客户端、语音网关与 CDN 资源", "\uE8BD", "#6366F1", "discord 语音 聊天 社区"),
        new("telegram", "Telegram", "community", "Social", "Telegram Web 网页版、短链与媒体资源", "\uE8BD", "#0EA5E9", "telegram tg 电报 纸飞机"),
        new("steam", "Steam", "community", "Game", "Steam 商店、社区、工坊与 CDN 内容分发", "\uE7FC", "#3B82F6", "steam 商店 社区 创意工坊 游戏"),
        new("epicgames", "Epic Games", "community", "Game", "Epic 游戏商城、登录与 Unreal Engine 资源", "\uE7FC", "#64748B", "epic epicgames unreal 游戏"),
        new("youtube", "YouTube", "community", "Media", "YouTube 主站、视频 CDN 与静态资源", "\uE714", "#EF4444", "youtube ytb 油管 视频"),
        new("twitter", "X (Twitter)", "community", "Social", "X / Twitter 主站、API 与图片视频资源", "\uE8BD", "#38BDF8", "twitter x 推特"),
        new("reddit", "Reddit", "community", "Social", "Reddit 论坛、静态资源与媒体托管", "\uE8F2", "#F97316", "reddit 论坛 红迪"),
        new("wikipedia", "Wikipedia", "community", "Wiki", "维基百科与 Wikimedia 静态图片资源", "\uE82D", "#94A3B8", "wikipedia wiki 维基百科"),
        new("notion", "Notion", "community", "Docs", "Notion 笔记、工作区与文件附件服务", "\uE8A5", "#A1A1AA", "notion 笔记 文档 知识库"),
        new("figma", "Figma", "community", "Design", "Figma 在线协作设计与资源 CDN", "\uE790", "#A855F7", "figma 设计 ui 原型"),
        new("spotify", "Spotify", "community", "Media", "Spotify 网页播放器、登录与音频 API", "\uE8D6", "#10B981", "spotify 音乐 播客"),
        new("netflix", "Netflix", "community", "Media", "Netflix 流媒体主站与影视 CDN", "\uE714", "#E50914", "netflix 网飞 奈飞 视频"),
        new("twitch", "Twitch", "community", "Media", "Twitch 游戏直播平台与静态资源", "\uE714", "#9146FF", "twitch 直播 游戏"),
        new("pixiv", "Pixiv", "community", "Media", "Pixiv 插画社区与原图代理资源", "\uEB9F", "#0096FA", "pixiv p站 插画 二次元"),
        new("microsoft", "Microsoft 服务", "community", "Tech", "Microsoft 账号、DevDocs 与相关服务", "\uE774", "#0EA5E9", "microsoft 微软 msdn"),
        new("apple", "Apple 服务", "community", "Tech", "Apple 官网、开发者与 iCloud 相关域名", "\uE774", "#A1A1AA", "apple 苹果 icloud developer"),
        new("nvidia", "NVIDIA", "community", "Tech", "NVIDIA 官网、驱动下载与开发者平台", "\uE7F4", "#10B981", "nvidia 英伟达 cuda 驱动"),
        new("slack", "Slack", "community", "Social", "Slack 团队协作与实时消息网关", "\uE8BD", "#EC4899", "slack 协作 办公"),
        new("medium", "Medium", "community", "Docs", "Medium 技术博客与文章阅读平台", "\uE8A5", "#94A3B8", "medium 博客 文章"),
        new("dropbox", "Dropbox", "community", "Cloud", "Dropbox 云存储与文件同步", "\uE753", "#3B82F6", "dropbox 网盘 云盘"),
        new("onedrive", "OneDrive", "community", "Cloud", "Microsoft OneDrive 网盘服务", "\uE753", "#0EA5E9", "onedrive 网盘 微软"),
        new("bing", "Bing", "community", "Search", "Microsoft Bing 搜索与 Copilot 网页服务", "\uE721", "#06B6D4", "bing 必应 搜索"),
        new("archive", "Internet Archive", "community", "Docs", "Wayback Machine 网页时光机与档案库", "\uE82D", "#64748B", "archive wayback 时光机"),
        new("homebrew", "Homebrew", "dev", "Package", "macOS / Linux Homebrew 公式与瓶装仓库", "\uE7B8", "#F59E0B", "homebrew brew"),
        new("python", "Python.org", "dev", "Package", "Python 官网与文档下载", "\uE7B8", "#3B82F6", "python docs"),
    };

    private static readonly Dictionary<string, GeoSitePresetMeta> MetadataByTag =
        Presets.ToDictionary(p => p.Tag, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, int> PresetOrder =
        Presets.Select((p, idx) => (p.Tag, idx)).ToDictionary(x => x.Tag, x => x.idx, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyList<GeoSiteEntry> BuiltInEntries = BuildBuiltInEntries();

    private sealed class IndexedEntry
    {
        private GeoSiteSearchMatch? _cachedMatch;

        public IndexedEntry(
            GeoSiteEntry entry,
            GeoSitePresetMeta? meta,
            int presetRank,
            string[] searchableHosts)
        {
            Entry = entry;
            Meta = meta;
            PresetRank = presetRank;
            TagLower = entry.Tag.ToLowerInvariant();
            DisplayNameLower = meta?.DisplayName.ToLowerInvariant() ?? "";
            KeywordsLower = meta?.SearchKeywords.ToLowerInvariant() ?? "";
            KeywordTokens = string.IsNullOrEmpty(KeywordsLower)
                ? Array.Empty<string>()
                : KeywordsLower.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            DescriptionLower = meta?.Description.ToLowerInvariant() ?? "";
            SearchableHosts = searchableHosts;
        }

        public GeoSiteEntry Entry { get; }
        public GeoSitePresetMeta? Meta { get; }
        public int PresetRank { get; }
        public string TagLower { get; }
        public string DisplayNameLower { get; }
        public string KeywordsLower { get; }
        public string[] KeywordTokens { get; }
        public string DescriptionLower { get; }
        public string[] SearchableHosts { get; }

        public GeoSiteSearchMatch GetOrCreateMatch()
        {
            var existing = Volatile.Read(ref _cachedMatch);
            if (existing is not null) return existing;
            var created = CreateMatch(Entry, Meta);
            return Interlocked.CompareExchange(ref _cachedMatch, created, null) ?? created;
        }
    }

    private List<GeoSiteEntry> _entries = new();
    private volatile IReadOnlyList<IndexedEntry> _index = Array.Empty<IndexedEntry>();
    private int _totalRuleCount;

    public IReadOnlyList<GeoSiteEntry> Entries => _entries;
    public bool IsUsingRemoteCache { get; private set; }
    public DateTime? LastUpdated { get; private set; }
    public int EntryCount => _entries.Count;
    public int TotalRuleCount => _totalRuleCount;
    public string SourceSummary => IsUsingRemoteCache
        ? $"v2fly GeoSite 完整规则库 · {EntryCount} 个服务（{TotalRuleCount:N0} 条规则）"
        : $"内置精选离线库 · {EntryCount} 个常用服务（可点击右上角更新完整 v2fly 规则库）";

    public void LoadBuiltIn()
    {
        SetEntries(BuiltInEntries.ToList());
        IsUsingRemoteCache = false;
        LastUpdated = null;
    }

    public void LoadFromCacheOrBuiltIn()
    {
        var cachePath = AppPaths.GeoSiteCacheFile;
        if (File.Exists(cachePath))
        {
            try
            {
                var bytes = File.ReadAllBytes(cachePath);
                var parsed = GeoSiteParser.ParseDat(bytes);
                MergeWithBuiltIn(parsed);
                IsUsingRemoteCache = true;
                LastUpdated = File.GetLastWriteTime(cachePath);
                return;
            }
            catch (Exception ex)
            {
                Log.Warn($"读取本地 GeoSite 缓存失败，已回退到内置离线库：{ex.Message}");
            }
        }

        LoadBuiltIn();
    }

    internal void LoadFromEntries(IReadOnlyList<GeoSiteEntry> parsed)
    {
        MergeWithBuiltIn(parsed);
        IsUsingRemoteCache = true;
    }

    private void MergeWithBuiltIn(IReadOnlyList<GeoSiteEntry> parsed)
    {
        var list = parsed.ToList();
        var existing = list.Select(e => e.Tag).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var builtIn in BuiltInEntries)
        {
            if (!existing.Contains(builtIn.Tag))
                list.Add(builtIn);
        }
        SetEntries(list);
    }

    private void SetEntries(List<GeoSiteEntry> list)
    {
        _entries = list;
        _totalRuleCount = list.Sum(e => e.Rules.Count);
        RebuildIndex(list);
    }

    private void RebuildIndex(List<GeoSiteEntry> list)
    {
        var built = new List<IndexedEntry>(list.Count);
        foreach (var entry in list)
        {
            if (string.IsNullOrWhiteSpace(entry.Tag)) continue;

            var hostSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in entry.Rules)
            {
                if (r.Type is not (GeoSiteDomainType.Full or GeoSiteDomainType.Domain)) continue;
                if (r.Attributes.Contains("ads", StringComparer.OrdinalIgnoreCase)) continue;
                var normalized = DomainCatalog.NormalizeHost(r.Value);
                if (DomainCatalog.IsValidHost(normalized))
                    hostSet.Add(normalized);
            }

            if (hostSet.Count == 0) continue;

            var meta = GetMeta(entry.Tag);
            int presetRank = PresetOrder.TryGetValue(entry.Tag, out var rank) ? rank : int.MaxValue;
            built.Add(new IndexedEntry(entry, meta, presetRank, hostSet.ToArray()));
        }

        built.Sort((a, b) =>
        {
            int c = a.PresetRank.CompareTo(b.PresetRank);
            if (c != 0) return c;
            c = b.Entry.IsBuiltIn.CompareTo(a.Entry.IsBuiltIn);
            if (c != 0) return c;
            return string.Compare(a.TagLower, b.TagLower, StringComparison.Ordinal);
        });

        _index = built;
    }

    public async Task<(int EntryCount, int RuleCount, string UsedUrl)> DownloadLatestAsync(ProxySettings? proxy, CancellationToken ct)
    {
        bool useProxy = proxy is not null && await UpstreamConnector.IsPortOpenAsync(proxy.Host, proxy.Port, 1000);
        var urls = useProxy ? ProxyDownloadUrls : DirectDownloadUrls;

        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };

        if (useProxy && proxy is not null)
        {
            handler.ConnectCallback = async (context, token) =>
                await UpstreamConnector.ConnectStreamAsync(proxy, context.DnsEndPoint.Host, context.DnsEndPoint.Port, token);
        }

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HarnessProxy/1.0");

        Exception? lastError = null;
        foreach (var url in urls)
        {
            try
            {
                var bytes = await http.GetByteArrayAsync(url, ct);
                var parsed = GeoSiteParser.ParseDat(bytes);

                var cachePath = AppPaths.GeoSiteCacheFile;
                var tmp = cachePath + ".tmp";
                await File.WriteAllBytesAsync(tmp, bytes, ct);
                File.Move(tmp, cachePath, overwrite: true);

                MergeWithBuiltIn(parsed);
                IsUsingRemoteCache = true;
                LastUpdated = File.GetLastWriteTime(cachePath);
                return (EntryCount, TotalRuleCount, url);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                Log.Warn($"从 {url} 下载规则库失败：{ex.Message}");
            }
        }

        throw new IOException($"无法下载 v2fly 规则库（{(useProxy ? $"已尝试通过 {proxy!.Display}" : "当前未检测到本地代理，已尝试直连")}）：{lastError?.Message}", lastError);
    }

    public async Task<(bool IsDat, int EntryCount, GeoSiteEntry? SingleEntry)> ImportFileAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("找不到指定的规则文件", path);

        var ext = Path.GetExtension(path);
        var bytes = await File.ReadAllBytesAsync(path, ct);

        if (string.Equals(ext, ".dat", StringComparison.OrdinalIgnoreCase) || LooksLikeProtobufDat(bytes))
        {
            var parsed = GeoSiteParser.ParseDat(bytes);
            var cachePath = AppPaths.GeoSiteCacheFile;
            var tmp = cachePath + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, ct);
            File.Move(tmp, cachePath, overwrite: true);

            MergeWithBuiltIn(parsed);
            IsUsingRemoteCache = true;
            LastUpdated = File.GetLastWriteTime(cachePath);
            return (true, EntryCount, null);
        }

        var text = Encoding.UTF8.GetString(bytes);
        var tag = Path.GetFileNameWithoutExtension(path).Trim().ToLowerInvariant();
        var dir = Path.GetDirectoryName(path);
        string? ResolveInclude(string incTag)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            var candidate = Path.Combine(dir, incTag);
            if (File.Exists(candidate)) return File.ReadAllText(candidate, Encoding.UTF8);
            var candidateTxt = Path.Combine(dir, incTag + ".txt");
            if (File.Exists(candidateTxt)) return File.ReadAllText(candidateTxt, Encoding.UTF8);
            return null;
        }

        var entry = GeoSiteParser.ParseText(tag, text, ResolveInclude);
        return (false, 1, entry);
    }

    private static bool LooksLikeProtobufDat(byte[] bytes) =>
        bytes.Length > 8 && bytes[0] == 0x0A && bytes.Take(Math.Min(64, bytes.Length)).Any(b => b < 0x09 || (b > 0x0D && b < 0x20));

    public (List<GeoSiteSearchMatch> Items, int TotalMatched) Search(string? query, int limit = 40, CancellationToken ct = default)
    {
        var index = _index;
        var q = (query ?? "").Trim().ToLowerInvariant();

        if (q.Length == 0)
        {
            var top = new List<GeoSiteSearchMatch>(Math.Min(limit, index.Count));
            foreach (var item in index)
            {
                ct.ThrowIfCancellationRequested();
                var match = item.GetOrCreateMatch();
                if (match.TotalUsableHosts == 0) continue;
                top.Add(match);
                if (top.Count >= limit) break;
            }
            return (top, index.Count);
        }

        var scored = new List<(int Score, IndexedEntry Item)>();
        foreach (var item in index)
        {
            ct.ThrowIfCancellationRequested();
            int s = ScoreIndexedEntry(item, q);
            if (s > 0)
                scored.Add((s, item));
        }

        var topMatches = scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Item.PresetRank)
            .ThenBy(x => x.Item.TagLower, StringComparer.Ordinal)
            .Take(limit)
            .Select(x => x.Item.GetOrCreateMatch())
            .Where(m => m.TotalUsableHosts > 0)
            .ToList();

        return (topMatches, scored.Count);
    }

    private static int ScoreIndexedEntry(IndexedEntry item, string q)
    {
        int score = 0;
        var tag = item.TagLower;
        if (tag == q) score = Math.Max(score, 1000);
        else if (tag.StartsWith(q, StringComparison.Ordinal)) score = Math.Max(score, 700);
        else if (tag.Contains(q, StringComparison.Ordinal)) score = Math.Max(score, 400);

        if (item.Meta is not null)
        {
            if (item.DisplayNameLower == q || item.KeywordTokens.Contains(q, StringComparer.Ordinal))
                score = Math.Max(score, 650);
            else if (item.DisplayNameLower.Contains(q, StringComparison.Ordinal) || item.KeywordsLower.Contains(q, StringComparison.Ordinal))
                score = Math.Max(score, 550);
            else if (item.DescriptionLower.Contains(q, StringComparison.Ordinal))
                score = Math.Max(score, 250);
        }

        if (score < 450 && q.Length >= 2)
        {
            foreach (var h in item.SearchableHosts)
            {
                if (h == q)
                {
                    score = Math.Max(score, 450);
                    break;
                }
                if (h.Contains(q, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 180);
                    break;
                }
            }
        }

        return score;
    }

    public static GeoSitePresetMeta? GetMeta(string tag) =>
        MetadataByTag.TryGetValue(tag, out var meta) ? meta : null;

    private static GeoSiteSearchMatch CreateMatch(GeoSiteEntry entry, GeoSitePresetMeta? meta)
    {
        var (core, www, cn, skipped) = AnalyzeHosts(entry);
        var combinedPreview = core.Concat(www).Concat(cn).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var total = combinedPreview.Count;

        var displayName = meta?.DisplayName ?? FormatDisplayName(entry.Tag);
        var categoryId = meta?.CategoryId ?? "community";
        var badge = meta?.Badge ?? (entry.IsBuiltIn ? "精选" : "GeoSite");
        var desc = meta?.Description ?? $"v2fly GeoSite 规则集 ({entry.Tag})";
        var sourceLabel = entry.IsBuiltIn ? "内置精选" : "v2fly GeoSite";

        return new GeoSiteSearchMatch(
            entry,
            displayName,
            categoryId,
            badge,
            desc,
            sourceLabel,
            core.Count,
            www.Count,
            cn.Count,
            skipped,
            combinedPreview.Take(4).ToList(),
            combinedPreview.Take(MaxPreviewHosts).ToList(),
            total);
    }

    public static string FormatDisplayName(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return "Custom";
        if (MetadataByTag.TryGetValue(tag, out var meta)) return meta.DisplayName;
        var parts = tag.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", parts.Select(p => char.ToUpperInvariant(p[0]) + (p.Length > 1 ? p[1..] : "")));
    }

    public static (List<string> Core, List<string> Www, List<string> Cn, int Skipped) AnalyzeHosts(GeoSiteEntry entry)
    {
        var core = new List<string>();
        var coreSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cn = new List<string>();
        var cnSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int skipped = 0;

        foreach (var rule in entry.Rules)
        {
            if (rule.Attributes.Contains("ads", StringComparer.OrdinalIgnoreCase))
            {
                skipped++;
                continue;
            }
            if (rule.Type is not (GeoSiteDomainType.Full or GeoSiteDomainType.Domain))
            {
                skipped++;
                continue;
            }

            var host = DomainCatalog.NormalizeHost(rule.Value);
            if (!DomainCatalog.IsValidHost(host))
            {
                skipped++;
                continue;
            }

            bool isCn = rule.Attributes.Contains("cn", StringComparer.OrdinalIgnoreCase);
            if (isCn)
            {
                if (cnSet.Add(host)) cn.Add(host);
            }
            else
            {
                if (coreSet.Add(host)) core.Add(host);
            }
        }

        if (core.Count == 0 && cn.Count > 0)
        {
            core.AddRange(cn);
            foreach (var h in cn) coreSet.Add(h);
            cn.Clear();
            cnSet.Clear();
        }

        var www = new List<string>();
        var wwwSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in core)
        {
            if (www.Count >= MaxWwwSupplements) break;
            if (!h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && h.Count(c => c == '.') == 1)
            {
                var candidate = "www." + h;
                if (!coreSet.Contains(candidate) && DomainCatalog.IsValidHost(candidate) && wwwSet.Add(candidate))
                    www.Add(candidate);
            }
        }

        return (core, www, cn, skipped);
    }

    public static UserServiceConfig BuildUserService(GeoSiteEntry entry)
    {
        var tag = entry.Tag.Trim().ToLowerInvariant();
        var meta = GetMeta(tag);
        var (core, www, cn, _) = AnalyzeHosts(entry);

        var groups = new List<UserGroupConfig>();
        if (core.Count > 0)
        {
            groups.Add(new UserGroupConfig
            {
                Id = $"geosite.{tag}.core",
                Name = "核心域名",
                Description = $"来自 {tag} 规则库的主站点与核心接口域名",
                Glyph = "\uE774",
                Color = meta?.Color ?? "#3B82F6",
                DefaultEnabled = true,
                Hosts = core,
            });
        }

        if (www.Count > 0)
        {
            groups.Add(new UserGroupConfig
            {
                Id = $"geosite.{tag}.www",
                Name = "常见 www 子域补充",
                Description = "为裸域自动补充对应的 www.* 访问域名",
                Glyph = "\uE71B",
                Color = "#10B981",
                DefaultEnabled = true,
                Hosts = www,
            });
        }

        if (cn.Count > 0)
        {
            groups.Add(new UserGroupConfig
            {
                Id = $"geosite.{tag}.cn",
                Name = "国内节点 / @cn 域名",
                Description = "标注为 @cn 的域名（通常可直连，按需开启）",
                Glyph = "\uE753",
                Color = "#F59E0B",
                DefaultEnabled = false,
                Hosts = cn,
            });
        }

        return new UserServiceConfig
        {
            Id = $"geosite:{tag}",
            SourceTag = tag,
            CategoryId = meta?.CategoryId ?? "community",
            Name = meta?.DisplayName ?? FormatDisplayName(tag),
            Badge = meta?.Badge ?? (entry.IsBuiltIn ? "精选" : "GeoSite"),
            Description = meta?.Description ?? $"来自 v2fly GeoSite ({tag}) 的域名加速规则",
            Glyph = meta?.Glyph ?? "\uE8F1",
            Color = meta?.Color ?? "#3B82F6",
            Groups = groups,
        };
    }

    public static UserServiceConfig BuildQuickDomainService(string rawInput)
    {
        var host = DomainCatalog.NormalizeHost(rawInput);
        if (!DomainCatalog.IsValidHost(host))
            throw new ArgumentException($"无效域名：{rawInput}", nameof(rawInput));

        var groups = new List<UserGroupConfig>
        {
            new()
            {
                Id = $"custom.{host}.core",
                Name = "主域名",
                Description = $"直接代理访问 {host}",
                Glyph = "\uE774",
                Color = "#3B82F6",
                DefaultEnabled = true,
                Hosts = new List<string> { host },
            }
        };

        if (!host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) && host.Count(c => c == '.') == 1)
        {
            var www = "www." + host;
            groups.Add(new UserGroupConfig
            {
                Id = $"custom.{host}.www",
                Name = "常见 www 子域补充",
                Description = $"自动补充 {www}",
                Glyph = "\uE71B",
                Color = "#10B981",
                DefaultEnabled = true,
                Hosts = new List<string> { www },
            });
        }

        return new UserServiceConfig
        {
            Id = $"custom:{host}",
            SourceTag = host,
            CategoryId = "community",
            Name = host,
            Badge = "自定义服务",
            Description = $"用户添加的自定义域名服务（{host}）",
            Glyph = "\uE710",
            Color = "#3B82F6",
            Groups = groups,
        };
    }

    private static List<GeoSiteEntry> BuildBuiltInEntries()
    {
        GeoSiteEntry Make(string tag, params string[] domains) =>
            new(tag, domains.Select(d => new GeoSiteDomainRule(GeoSiteDomainType.Domain, d, Array.Empty<string>())).ToList(), IsBuiltIn: true);

        return new List<GeoSiteEntry>
        {
            Make("anthropic", "anthropic.com", "claude.ai", "api.anthropic.com", "console.anthropic.com", "docs.anthropic.com", "claude.com", "servd-anthropic-website.b-cdn.net"),
            Make("cursor", "cursor.sh", "cursor.com", "api2.cursor.sh", "api3.cursor.sh", "api4.cursor.sh", "repo42.cursor.sh", "us-asia.gcpp.cursor.sh", "us-eu.gcpp.cursor.sh", "us-only.gcpp.cursor.sh", "marketplace.cursorapi.com", "downloads.cursor.com"),
            Make("windsurf", "codeium.com", "windsurf.com", "server.codeium.com", "api.codeium.com", "inference.codeium.com"),
            Make("huggingface", "huggingface.co", "hf.co", "cdn-lfs.huggingface.co", "cdn-lfs-us-1.huggingface.co", "cdn-lfs.hf.co", "huggingface.github.io"),
            Make("perplexity", "perplexity.ai", "api.perplexity.ai", "docs.perplexity.ai", "pplx.ai"),
            Make("xai", "x.ai", "grok.com", "api.x.ai", "console.x.ai", "docs.x.ai", "accounts.x.ai"),
            Make("docker", "docker.com", "hub.docker.com", "registry-1.docker.io", "auth.docker.io", "index.docker.io", "production.cloudflare.docker.com", "docs.docker.com", "download.docker.com", "desktop.docker.com"),
            Make("jetbrains", "jetbrains.com", "account.jetbrains.com", "plugins.jetbrains.com", "download.jetbrains.com", "download-cdn.jetbrains.com", "data.services.jetbrains.com", "resources.jetbrains.com"),
            Make("gitlab", "gitlab.com", "registry.gitlab.com", "assets.gitlab-static.net", "about.gitlab.com", "docs.gitlab.com", "gitlab.io"),
            Make("vercel", "vercel.com", "vercel.app", "api.vercel.com", "assets.vercel.com", "nextjs.org"),
            Make("cloudflare", "cloudflare.com", "dash.cloudflare.com", "api.cloudflare.com", "workers.dev", "pages.dev", "developers.cloudflare.com", "cdnjs.cloudflare.com"),
            Make("npm", "npmjs.org", "npmjs.com", "registry.npmjs.org", "registry.npmjs.com", "static.npmjs.com"),
            Make("pypi", "pypi.org", "files.pythonhosted.org", "pypi.python.org", "packaging.python.org"),
            Make("stackoverflow", "stackoverflow.com", "stackexchange.com", "cdn.sstatic.net", "superuser.com", "serverfault.com", "askubuntu.com"),
            Make("discord", "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media", "cdn.discordapp.com", "media.discordapp.net", "gateway.discord.gg", "status.discord.com"),
            Make("telegram", "telegram.org", "t.me", "web.telegram.org", "core.telegram.org", "desktop.telegram.org", "updates.tdesktop.com", "telegram.me", "telesco.pe"),
            Make("steam", "steampowered.com", "store.steampowered.com", "api.steampowered.com", "steamcommunity.com", "steamstatic.com", "steamcdn-a.akamaihd.net", "steamcontent.com", "steamuserimages-a.akamaihd.net", "help.steampowered.com"),
            Make("epicgames", "epicgames.com", "store.epicgames.com", "launcher-public-service-prod06.ol.epicgames.com", "account-public-service-prod.ol.epicgames.com", "unrealengine.com", "cdn1.epicgames.com", "cdn2.epicgames.com"),
            Make("youtube", "youtube.com", "youtu.be", "ytimg.com", "i.ytimg.com", "s.ytimg.com", "googlevideo.com", "youtubei.googleapis.com", "youtube-nocookie.com"),
            Make("twitter", "x.com", "twitter.com", "t.co", "twimg.com", "pbs.twimg.com", "abs.twimg.com", "video.twimg.com", "api.twitter.com", "api.x.com"),
            Make("reddit", "reddit.com", "redd.it", "redditmedia.com", "redditstatic.com", "i.redd.it", "v.redd.it", "preview.redd.it", "oauth.reddit.com"),
            Make("wikipedia", "wikipedia.org", "en.wikipedia.org", "zh.wikipedia.org", "wikimedia.org", "upload.wikimedia.org", "meta.wikimedia.org"),
            Make("notion", "notion.so", "notion.site", "msgstore.www.notion.so", "s3-us-west-2.amazonaws.com", "notion-static.com", "api.notion.com"),
            Make("figma", "figma.com", "static.figma.com", "s3-alpha.figma.com", "api.figma.com", "help.figma.com"),
            Make("spotify", "spotify.com", "open.spotify.com", "api.spotify.com", "accounts.spotify.com", "scdn.co", "i.scdn.co", "spotifycdn.com"),
            Make("netflix", "netflix.com", "nflxso.net", "nflxext.com", "nflximg.net", "nflxvideo.net", "fast.com"),
            Make("twitch", "twitch.tv", "static-cdn.jtvnw.net", "gql.twitch.tv", "id.twitch.tv", "api.twitch.tv", "jtvnw.net"),
            Make("pixiv", "pixiv.net", "pximg.net", "i.pximg.net", "s.pximg.net", "accounts.pixiv.net", "app-api.pixiv.net"),
        };
    }
}
