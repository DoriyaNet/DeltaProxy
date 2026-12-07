# DeltaProxy — Antigravity / Codex / GitHub 网络加速器

类 Steam++（Watt Toolkit）风格的 Windows 桌面工具，让 Antigravity、Codex (OpenAI) 与 GitHub 的登录、API / Agent 请求及资源下载通过本地 **SOCKS5 / HTTP** 代理转发。

## 功能特点

- **纯 SNI 透明转发，无需安装根证书**：监听本机 `443`（可选 `80`）端口，仅读取 TLS 握手中的明文 SNI，通过上游 SOCKS5（`ATYP=3` 远程域名解析）或 HTTP `CONNECT` 原样转发加密流量，不解密 HTTPS，兼容 HTTP/2、gRPC、证书校验。
- **类 Steam++ 分类与三级树状加速结构（支持深色/浅色主题与亚克力毛玻璃效果）**：支持「全部服务 / AI 编程 / 代码平台 / 规则库」顶部分类筛选，以及「一级平台服务（Antigravity、Codex、GitHub 及用户自定义服务）→ 二级功能子项（登录认证、模型服务、网页/API、Raw/Release、Copilot 等）→ 三级域名列表」多级联动开关、推荐默认 / 全选与自定义域名，并支持系统托盘常驻。
- **v2fly GeoSite 规则库搜索与自定义添加**：内置精选离线规则库与中英文别名搜索（支持服务名、中文别名与域名反查），可一键拉取更新完整 `v2fly/domain-list-community` (`dlc.dat` / `geosite.dat`) 或导入本地规则文件，将任意网站或软件一键加入加速列表。
- **本地代理自动检测与连通测试**：一键扫描 Clash / Mihomo / Clash Verge / v2rayN / sing-box / NekoRay 等常见本地代理端口，支持用户名/密码认证，并可直接测试通过代理连接 `oauth2.googleapis.com` 的延迟。
- **可选开机自动启动**：在设置中自由开关开机自启，通过 Windows 任务计划程序以管理员权限静默登录启动（免 UAC 弹窗），并支持开机等待本地代理就绪后自动加速及最小化到托盘。
- **安全的 hosts 管理**：只修改带 `DeltaProxy` 标记的区块，首次修改自动备份；停止加速、退出程序或异常退出后再次启动时自动清理还原。内置转发回环检测与端口占用进程诊断。

## 快速使用

1. 前往 Releases（[GitHub](https://github.com/DoriyaNet/DeltaProxy/releases) / [Gitea](https://gitea.rtc.ovh/nekofinley/DeltaProxy/releases)）下载最新版本的单文件可执行程序（Windows x64，需安装 .NET 8 Desktop Runtime，并以管理员权限运行以修改 hosts 与监听 443 端口）。
2. 在 **「代理设置」** 中填写本地 SOCKS5 / HTTP 代理（或点击 **「自动检测本地代理」**），点击 **「测试连接」** 确认畅通。
3. 回到 **「网络加速」**，勾选需要加速的分组，点击 **「一键加速」**。
4. 若 Antigravity 已在运行，点击 **「重启 Antigravity 使其生效」**，让已建立的旧连接重新走代理。

## 源码构建与测试

环境要求：.NET 8 SDK（Windows x64）。

```powershell
# 构建解决方案
dotnet build DeltaProxy.sln -c Release

# 运行自动化测试（SNI 解析、SOCKS5/HTTP 握手、端到端转发、hosts 幂等性）
dotnet run --project tests\DeltaProxy.Tests\DeltaProxy.Tests.csproj -c Release

# 发布单文件 exe 到 dist\
dotnet publish src\DeltaProxy\DeltaProxy.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```
