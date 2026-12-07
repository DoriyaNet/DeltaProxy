<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/banner-dark.svg" />
    <img src="docs/assets/banner-light.svg" alt="DeltaProxy" />
  </picture>
</p>

<h1 align="center">DeltaProxy</h1>

<p align="center">
  Windows 平台透明 SNI 代理加速工具 —— 无需安装根证书，即可将 Antigravity、Codex (OpenAI)、GitHub 及自定义域名流量通过本地 SOCKS5 / HTTP 代理转发。
</p>

<p align="center">
  <a href="https://github.com/DoriyaNet/DeltaProxy/releases/latest">下载 (GitHub)</a> ·
  <a href="https://gitea.rtc.ovh/nekofinley/DeltaProxy/releases">下载 (Gitea)</a> ·
  <a href="#功能特点">功能特点</a> ·
  <a href="#快速开始">快速开始</a> ·
  <a href="#开发与构建">开发与构建</a> ·
  <a href="https://github.com/DoriyaNet/DeltaProxy/issues">反馈问题</a>
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>简体中文</strong>
</p>

<p align="center">
  <a href="https://github.com/DoriyaNet/DeltaProxy/releases/latest">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/github/v/release/DoriyaNet/DeltaProxy?style=for-the-badge&label=Release&color=10B981&labelColor=18181B" />
      <img src="https://img.shields.io/github/v/release/DoriyaNet/DeltaProxy?style=for-the-badge&label=Release&color=059669&labelColor=E4E4E7" alt="最新发布版本" height="28" />
    </picture>
  </a>
  <a href="https://github.com/DoriyaNet/DeltaProxy/releases">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/github/downloads/DoriyaNet/DeltaProxy/total?style=for-the-badge&label=Downloads&color=3B82F6&labelColor=18181B" />
      <img src="https://img.shields.io/github/downloads/DoriyaNet/DeltaProxy/total?style=for-the-badge&label=Downloads&color=2563EB&labelColor=E4E4E7" alt="总下载量" height="28" />
    </picture>
  </a>
  <a href="https://github.com/DoriyaNet/DeltaProxy/stargazers">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/github/stars/DoriyaNet/DeltaProxy?style=for-the-badge&label=Stars&color=F59E0B&labelColor=18181B" />
      <img src="https://img.shields.io/github/stars/DoriyaNet/DeltaProxy?style=for-the-badge&label=Stars&color=D97706&labelColor=E4E4E7" alt="GitHub Stars" height="28" />
    </picture>
  </a>
  <a href="https://github.com/DoriyaNet/DeltaProxy/issues">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/github/issues/DoriyaNet/DeltaProxy?style=for-the-badge&label=Issues&color=EF4444&labelColor=18181B" />
      <img src="https://img.shields.io/github/issues/DoriyaNet/DeltaProxy?style=for-the-badge&label=Issues&color=DC2626&labelColor=E4E4E7" alt="未关闭 Issue" height="28" />
    </picture>
  </a>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/badge/Platform-Windows%20x64-0EA5E9?style=for-the-badge&labelColor=18181B" />
    <img src="https://img.shields.io/badge/Platform-Windows%20x64-0284C7?style=for-the-badge&labelColor=E4E4E7" alt="适用平台 Windows x64" height="28" />
  </picture>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/badge/Runtime-.NET%208-8B5CF6?style=for-the-badge&labelColor=18181B" />
    <img src="https://img.shields.io/badge/Runtime-.NET%208-512BD4?style=for-the-badge&labelColor=E4E4E7" alt="运行环境 .NET 8" height="28" />
  </picture>
</p>

DeltaProxy 将纯 SNI 透明转发、类 Steam++（Watt Toolkit）的多级域名加速规则、v2fly GeoSite 规则库检索、实时连接统计与安全的 `hosts` 管理集成在一个原生 Windows 桌面应用中。勾选需要加速的服务或域名分组并连接到本地 SOCKS5 / HTTP 代理，即可在不安装根证书的前提下保持 TLS 端到端加密通信。

## 功能特点

- **纯 SNI 透明转发，无需安装根证书。** 监听本机 `443`（可选 `80`）端口，仅读取 TLS ClientHello 中的明文 SNI，并通过上游 SOCKS5（`ATYP=3` 远程域名解析）或 HTTP `CONNECT` 原样转发加密流量，不解密 HTTPS，兼容 HTTP/2、gRPC 与证书校验。
- **类 Steam++ 三级树状加速结构。** 支持「全部服务 / AI 编程 / 代码平台 / 规则库」分类筛选，以及「一级服务（Antigravity、Codex (OpenAI)、GitHub 及自定义服务）→ 二级功能子项（账号登录、Agent/模型服务、网页/API、Raw/Release、Copilot 等）→ 三级域名」多级联动开关、推荐默认 / 全选与自定义域名。
- **v2fly GeoSite 规则库检索与扩展。** 内置精选离线规则库与中英文别名搜索（支持服务名、中文别名与域名反查），支持一键拉取更新完整 `v2fly/domain-list-community`（`dlc.dat` / `geosite.dat`）或导入本地规则文件。
- **本地代理自动检测与连通测试。** 一键扫描 Clash、Mihomo、Clash Verge、v2rayN、sing-box、NekoRay、Shadowsocks、v2rayA 等常见本地代理端口，支持用户名/密码认证，并可直接测试通过代理连接 `oauth2.googleapis.com` 的延迟。
- **连接统计与运行日志。** 在「连接统计」与「运行日志」页面实时查看各域名连接记录和分级运行日志，并支持快捷打开日志目录与 `%APPDATA%\DeltaProxy` 数据目录。
- **安全的 hosts 管理与诊断。** 仅修改带 `DeltaProxy` 标记的区块，首次修改自动备份；停止加速、退出程序或异常退出后再次启动时自动清理还原，并内置转发回环检测与端口占用进程诊断。
- **系统托盘与免 UAC 开机自启。** 支持关闭最小化到托盘、通过 Windows 任务计划程序以管理员权限静默开机自启（无 UAC 弹窗）、开机等待本地代理就绪后自动加速，以及可选手动打开程序时显示主界面。
- **双主题与原生背景材质。** 支持在「纯黑暗色」与亚克力「亮色玻璃」主题间切换，并配备随主题自适应的像素风应用图标。

## 快速开始

> **运行环境：** Windows x64、[.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)，以及管理员权限（用于管理 `hosts` 文件并监听 `443` 端口）。

1. 前往 [GitHub Releases](https://github.com/DoriyaNet/DeltaProxy/releases/latest) 或 [Gitea Releases](https://gitea.rtc.ovh/nekofinley/DeltaProxy/releases) 下载最新版本的单文件可执行程序。
2. 进入 **「设置」** 填写本地 SOCKS5 / HTTP 代理（或点击 **「自动检测本地代理」**），并在 **「网络加速」** 页点击 **「Ping」** 或测试连接确认畅通。
3. 在 **「网络加速」** 中勾选需要加速的服务或域名分组，点击 **「一键加速」**。
4. 若 Antigravity 已在运行，点击 **「重启 Antigravity」** 使其重新建立连接并通过代理转发。

## 开发与构建

环境要求：**.NET 8 SDK**（Windows x64）。

```powershell
# 构建解决方案
dotnet build DeltaProxy.sln -c Release

# 运行自动化测试（SNI 解析、SOCKS5/HTTP 握手、端到端转发、GeoSite 解析、hosts 幂等性、UI 回归）
dotnet run --project tests\DeltaProxy.Tests\DeltaProxy.Tests.csproj -c Release

# 发布单文件 exe 到 dist\
dotnet publish src\DeltaProxy\DeltaProxy.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

DeltaProxy 是基于 C# / WPF / .NET 8 构建的桌面应用（`src/DeltaProxy`），并配有独立的自动化测试项目（`tests/DeltaProxy.Tests`），覆盖 TLS SNI 解析、SOCKS5/HTTP 握手、端到端转发、GeoSite 解析、`hosts` 幂等性及 UI 回归检查。

## 参与贡献

欢迎提交 Bug 反馈、域名规则建议或 Pull Request。提交前请先在 [GitHub Issues](https://github.com/DoriyaNet/DeltaProxy/issues) 中搜索既有问题，并在新 Issue 中附上复现步骤及 `%APPDATA%\DeltaProxy` 下的相关日志。

## 致谢

DeltaProxy 的设计与实现参考并依托了以下开源项目与社区成果：

- [Watt Toolkit (Steam++)](https://github.com/BeyondDimension/SteamTools)，提供了界面结构与加速交互灵感。
- [v2fly/domain-list-community](https://github.com/v2fly/domain-list-community)，提供了 GeoSite 域名规则库。
- [.NET](https://github.com/dotnet/runtime) 与 [WPF](https://github.com/dotnet/wpf)，提供了 Windows 桌面应用运行时与界面框架。
