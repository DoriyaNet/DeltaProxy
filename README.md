<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/banner-dark.svg" />
    <img src="docs/assets/banner-light.svg" alt="DeltaProxy" />
  </picture>
</p>

<h1 align="center">DeltaProxy</h1>

<p align="center">
  A transparent SNI proxy accelerator for Windows — route Antigravity, Codex (OpenAI), GitHub, and custom domains through your local SOCKS5 / HTTP proxy without installing root certificates.
</p>

<p align="center">
  <a href="https://github.com/DoriyaNet/DeltaProxy/releases/latest">Download (GitHub)</a> ·
  <a href="https://gitea.rtc.ovh/nekofinley/DeltaProxy/releases">Download (Gitea)</a> ·
  <a href="#features">Features</a> ·
  <a href="#get-started">Get started</a> ·
  <a href="#development">Development</a> ·
  <a href="https://github.com/DoriyaNet/DeltaProxy/issues">Report an issue</a>
</p>

<p align="center">
  <strong>English</strong> · <a href="README.zh-CN.md">简体中文</a>
</p>

<p align="center">
  <a href="https://github.com/DoriyaNet/DeltaProxy/releases/latest">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/github/v/release/DoriyaNet/DeltaProxy?style=for-the-badge&label=Release&color=10B981&labelColor=18181B" />
      <img src="https://img.shields.io/github/v/release/DoriyaNet/DeltaProxy?style=for-the-badge&label=Release&color=059669&labelColor=E4E4E7" alt="Latest release" height="28" />
    </picture>
  </a>
  <a href="https://github.com/DoriyaNet/DeltaProxy/releases">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/github/downloads/DoriyaNet/DeltaProxy/total?style=for-the-badge&label=Downloads&color=3B82F6&labelColor=18181B" />
      <img src="https://img.shields.io/github/downloads/DoriyaNet/DeltaProxy/total?style=for-the-badge&label=Downloads&color=2563EB&labelColor=E4E4E7" alt="Total downloads" height="28" />
    </picture>
  </a>
  <a href="https://github.com/DoriyaNet/DeltaProxy/stargazers">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/github/stars/DoriyaNet/DeltaProxy?style=for-the-badge&label=Stars&color=F59E0B&labelColor=18181B" />
      <img src="https://img.shields.io/github/stars/DoriyaNet/DeltaProxy?style=for-the-badge&label=Stars&color=D97706&labelColor=E4E4E7" alt="GitHub stars" height="28" />
    </picture>
  </a>
  <a href="https://github.com/DoriyaNet/DeltaProxy/issues">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/github/issues/DoriyaNet/DeltaProxy?style=for-the-badge&label=Issues&color=EF4444&labelColor=18181B" />
      <img src="https://img.shields.io/github/issues/DoriyaNet/DeltaProxy?style=for-the-badge&label=Issues&color=DC2626&labelColor=E4E4E7" alt="Open issues" height="28" />
    </picture>
  </a>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/badge/Platform-Windows%20x64-0EA5E9?style=for-the-badge&labelColor=18181B" />
    <img src="https://img.shields.io/badge/Platform-Windows%20x64-0284C7?style=for-the-badge&labelColor=E4E4E7" alt="Platform Windows x64" height="28" />
  </picture>
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://img.shields.io/badge/Runtime-.NET%208-8B5CF6?style=for-the-badge&labelColor=18181B" />
    <img src="https://img.shields.io/badge/Runtime-.NET%208-512BD4?style=for-the-badge&labelColor=E4E4E7" alt="Runtime .NET 8" height="28" />
  </picture>
</p>

DeltaProxy brings transparent TLS SNI forwarding, Watt Toolkit (Steam++)-style multi-tier domain rules, v2fly GeoSite lookup, real-time connection statistics, and safe `hosts` management into one native Windows desktop application. Select the services or domains you want to accelerate, connect to your local SOCKS5 or HTTP proxy, and keep TLS end-to-end encrypted without installing any root CA.

## Features

- **Pure SNI transparent forwarding.** Listens locally on port `443` (and optionally port `80`), inspects only the plaintext TLS ClientHello SNI, and relays encrypted traffic verbatim through upstream SOCKS5 (`ATYP=3` remote DNS) or HTTP `CONNECT` with zero root CA and full HTTP/2, gRPC, and certificate-pinning compatibility.
- **Three-tier service and domain acceleration.** Watt Toolkit (Steam++)-style category filtering (`All Services`, `AI Coding`, `Code Platforms`, `Rule Catalog`), services (`Antigravity`, `Codex (OpenAI)`, `GitHub`, plus custom services), functional sub-groups (auth, model/agent API, web/API, Raw/Release, Copilot, etc.), per-domain toggles, preset defaults, and custom domains.
- **v2fly GeoSite rule catalog.** Curated offline catalog with bilingual search (service names, Chinese aliases, and reverse domain lookup), one-click update of the full `v2fly/domain-list-community` (`dlc.dat` / `geosite.dat`), and local rule file import.
- **Local proxy auto-detection and testing.** Scans common ports for Clash, Mihomo, Clash Verge, v2rayN, sing-box, NekoRay, Shadowsocks, v2rayA, and more; supports optional username/password authentication; tests TLS latency directly against `oauth2.googleapis.com`.
- **Connection statistics and runtime logs.** Per-host connection tracking and color-coded runtime logs with quick access to log and `%APPDATA%\DeltaProxy` data directories.
- **Safe hosts management and diagnostics.** Edits only the dedicated `DeltaProxy` marker block with automatic first-time backup, restores cleanly on stop, exit, or recovery after unexpected shutdown, and detects forwarding loops and port-occupying processes.
- **System tray and UAC-free autostart.** Minimize to tray, optional Windows Task Scheduler logon autostart with administrator privileges (no UAC prompt), wait for local proxy readiness before auto-accelerating, and optional main-window display on manual launch.
- **Dual themes with native backdrop.** Switch between a pure-black dark theme and an Acrylic / Liquid Glass light theme with matching adaptive app icons.

## Get started

> **Prerequisites:** Windows x64, [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0), and Administrator privileges (required to manage the system `hosts` file and bind local port `443`).

1. Download the latest single-file executable from [GitHub Releases](https://github.com/DoriyaNet/DeltaProxy/releases/latest) or [Gitea Releases](https://gitea.rtc.ovh/nekofinley/DeltaProxy/releases).
2. Open **Settings** and enter your local SOCKS5 / HTTP proxy (or click **Auto-detect**), then run a connection test to confirm connectivity.
3. Return to **Network Acceleration**, select the services or domain groups you want to route, and enable acceleration.
4. If Antigravity is already running, use **Restart Antigravity** inside DeltaProxy so existing connections re-establish through the proxy.

## Development

Prerequisites: **.NET 8 SDK** (Windows x64).

```powershell
# Build the solution
dotnet build DeltaProxy.sln -c Release

# Run automated tests (SNI parsing, SOCKS5/HTTP handshakes, end-to-end forwarding, GeoSite, hosts idempotency, UI regressions)
dotnet run --project tests\DeltaProxy.Tests\DeltaProxy.Tests.csproj -c Release

# Publish a single-file executable to dist\
dotnet publish src\DeltaProxy\DeltaProxy.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

DeltaProxy is a C# / WPF / .NET 8 desktop application (`src/DeltaProxy`) paired with a self-contained test runner (`tests/DeltaProxy.Tests`) that verifies TLS SNI parsing, SOCKS5/HTTP handshakes, end-to-end forwarding, GeoSite parsing, `hosts` idempotency, and UI regressions.

## Contributing

Bug reports, domain rule suggestions, and pull requests are welcome. Please search existing issues before opening a new one on [GitHub Issues](https://github.com/DoriyaNet/DeltaProxy/issues), and include steps to reproduce along with relevant logs from `%APPDATA%\DeltaProxy`.

## Acknowledgements

DeltaProxy draws inspiration from and builds upon open-source projects and communities, including:

- [Watt Toolkit (Steam++)](https://github.com/BeyondDimension/SteamTools), for interface and workflow inspiration.
- [v2fly/domain-list-community](https://github.com/v2fly/domain-list-community), for the GeoSite domain list database.
- [.NET](https://github.com/dotnet/runtime) and [WPF](https://github.com/dotnet/wpf), for the Windows desktop application stack.
