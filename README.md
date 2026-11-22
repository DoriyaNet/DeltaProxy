# HarnessProxy — Antigravity 网络加速器

类 Steam++（Watt Toolkit）风格的 Windows 桌面工具，让 Antigravity 的登录、Token 刷新与模型/Agent 请求通过本地 **SOCKS5 / HTTP** 代理转发。

## 功能特点

- **纯 SNI 透明转发，无需安装根证书**：监听本机 `443`（可选 `80`）端口，仅读取 TLS 握手中的明文 SNI，通过上游 SOCKS5（`ATYP=3` 远程域名解析）或 HTTP `CONNECT` 原样转发加密流量，不解密 HTTPS，兼容 HTTP/2、gRPC、证书校验。
- **类 Steam++ 卡片界面（支持深色/浅色主题与亚克力毛玻璃效果）**：左侧导航栏 + 顶部一键加速卡片 + 实时速率/连接/流量统计 + 分组开关（账号登录与 Token 刷新、Agent/模型服务、Google Cloud 扩展、自动更新与静态资源、自定义域名）+ 系统托盘常驻。
- **本地代理自动检测与连通测试**：一键扫描 Clash / Mihomo / Clash Verge / v2rayN / sing-box / NekoRay 等常见本地代理端口，支持用户名/密码认证，并可直接测试通过代理连接 `oauth2.googleapis.com` 的延迟。
- **启动器模式（补充方案）**：无需改 hosts，可一键以普通用户权限重启 Antigravity 并注入 `--proxy-server` 与 `HTTPS_PROXY / HTTP_PROXY / ALL_PROXY` 环境变量。
- **安全的 hosts 管理**：只修改带 `HarnessProxy` 标记的区块，首次修改自动备份；停止加速、退出程序或异常退出后再次启动时自动清理还原。内置转发回环检测与端口占用进程诊断。

## 快速使用

1. 前往 [Releases](https://gitea.rtc.ovh/nekofinley/HarnessProxy/releases) 下载最新版本的单文件可执行程序（Windows x64，需安装 .NET 8 Desktop Runtime，并以管理员权限运行以修改 hosts 与监听 443 端口）。
2. 在 **「代理设置」** 中填写本地 SOCKS5 / HTTP 代理（或点击 **「自动检测本地代理」**），点击 **「测试连接」** 确认畅通。
3. 回到 **「网络加速」**，勾选需要加速的分组，点击 **「一键加速」**。
4. 若 Antigravity 已在运行，点击 **「重启 Antigravity 使其生效」**，让已建立的旧连接重新走代理。

## 源码构建与测试

环境要求：.NET 8 SDK（Windows x64）。

```powershell
# 构建解决方案
dotnet build HarnessProxy.sln -c Release

# 运行自动化测试（SNI 解析、SOCKS5/HTTP 握手、端到端转发、hosts 幂等性）
dotnet run --project tests\HarnessProxy.Tests\HarnessProxy.Tests.csproj -c Release

# 发布单文件 exe 到 dist\
dotnet publish src\HarnessProxy\HarnessProxy.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```
