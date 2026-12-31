# 前置条件与随包分发

## 新电脑怎么安装

1. 使用 Windows x64。当前预览版在 Windows 11 x64（内部版本 26200）验证构建与本地 Mihomo 功能。其他 Windows 版本还需同时满足 [.NET 10 系统支持范围](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md) 和所选驱动的要求。
2. 完整解压 `PathDial-<版本>-win-x64.zip`。打开 `PathDial.exe`，按 Windows 提示确认管理员权限。程序会自动找到同目录的 `mihomo.exe`。自包含包已带 .NET 10 桌面运行时。
3. 在「网络与设置」导入可用的远程订阅、本地 YAML、节点列表或 Base64 订阅。远程订阅需要可访问订阅服务器，代理需要能连接所选节点。若从另一台电脑迁移，请在新电脑重新填写远程订阅地址，并检查本地订阅和应用的文件路径。
4. 按下面的表选择接管引擎。想先验证基本功能，可用「代理启动应用」。

| 功能 | 目标电脑的条件 | 如何准备 |
| --- | --- | --- |
| 代理启动应用 | Mihomo。目标应用支持 Chromium 代理参数或代理环境变量 | 使用随包内核，选择目标 EXE。已打开的目标应用先退出，再由 PathDial 启动 |
| ProxiFyre 透明分流 | Mihomo、ProxiFyre、微软签名的 WinpkFilter（`ndisrd`）、管理员权限 | 运行 `prerequisites/ProxiFyre-2.8.0-win-x64-setup.exe`。这是上游联网安装程序，按需下载 WinpkFilter 和 Visual C++ 运行时。保持 ProxiFyre 服务停止，让 PathDial 启动它 |
| 网段分流 | Windows 自带的 WFP、Base Filtering Engine（BFE）、NetTCPIP 和管理员权限 | 在「网段分流」选择物理网卡和 CIDR 后应用规则 |
| 固定出口 | 指定的物理网卡在线，且具有可用的 IP 和 DNS | 在「网络与设置」选择网卡。网卡恢复后默认手动恢复代理 |
| 界面演示 | 自包含应用包 | 运行 `PathDial.exe --demo` |

使用 ProxiFyre 前确认 Windows x64 已启用 .NET Framework 4.7.2 或更高版本。若需分别补装组件，可使用 [ProxiFyre v2.8.0 官方发行页](https://github.com/wiresock/proxifyre/releases/tag/v2.8.0)、[WinpkFilter 官方下载](https://www.ntkernel.com/windows-packet-filter/download/)、[Microsoft Visual C++ x64 运行时](https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist) 和 [.NET Framework 下载](https://dotnet.microsoft.com/en-us/download/dotnet-framework)。ProxiFyre 原版安装程序可能显示未知发布者。安装前可用 `Get-FileHash -Algorithm SHA256` 检查其哈希，与同目录的 `.sha256` 文件核对。通过「网络与设置 → 权限与驱动」可检查当前接管引擎的驱动状态。

VPN++ 与 PathDial 可以安装在同一台电脑。启用 PathDial 接管之前，先从托盘退出 VPN++。

## 分发清单

| 组件 | 标准包内容 | 分发条件 |
| --- | --- | --- |
| PathDial、.NET 10 桌面运行时、WPF UI、YamlDotNet、ProtectedData | 已包含 | 第三方许可和声明随包发放。PathDial 自有源码的公开许可待确定 |
| Mihomo v1.19.34 x64 | `mihomo.exe`、对应版本源码和 GPLv3 全文 | 独立进程。公开发布时须按 GPLv3 保留声明并向收件人提供完整对应源码 |
| ProxiFyre v2.8.0 x64 | 上游联网安装程序、对应版本源码、NDISAPI 子模块源码和 AGPLv3 全文 | 独立程序。公开发布时须按 AGPLv3 保留声明并向收件人提供完整对应源码 |
| WinpkFilter 驱动和官方 MSI | 由上游联网安装程序获取，或由使用者从官方获取 | 商业随包再分发需取得厂商授权。[NT KERNEL 许可](https://www.ntkernel.com/windows-packet-filter/licensing/) |
| Microsoft Visual C++ Redistributable 与 .NET Framework | 由 Windows 或微软官方安装源提供。ProxiFyre 安装程序可联网获取 VC++ | VC++ 再分发受 Visual Studio 许可和 Distributable Code 条款约束。[Microsoft 再分发说明](https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files) |
| 订阅文件、令牌、用户设置 | 使用者提供 | 远程地址由当前 Windows 用户的 DPAPI 加密。迁移到其他电脑时应重新录入 |

新版 Windows 包中的许可证位于 `Documentation.zip`。第三方源码单独打包。上游二进制、对应的源码归档和下载哈希记录在独立源码包内的 `third-party/release-dependencies.json`。源码归档包含上游项目的构建说明和锁定的依赖版本。对外发布时应同时保留源码、许可、依赖来源和再分发所需的第三方声明。细节见 [第三方声明](THIRD-PARTY-NOTICES.md)。

## 从源码开发和发布

- 用 Windows x64、.NET 10 SDK、PowerShell 和系统自带的 `tar.exe`。当前构建验证使用 SDK 10.0.404。Visual Studio 可选。
- 首次构建通过 NuGet 还原依赖。运行 `dotnet test PathDial.slnx` 测试核心功能。设置 `PATHDIAL_TEST_MIHOMO` 为本机内核路径后，还可执行 Mihomo 本地集成测试。
- Windows 安装向导使用 Inno Setup 6.5 或更高的 6.x 版本。安装到默认位置或将 ISCC.exe 加入 PATH。构建脚本会下载并校验固定版本的简体中文翻译。
- 发布前使用真实 Mihomo 和历史发布包测试。将 `PATHDIAL_TEST_MIHOMO` 指向内核，将 `PATHDIAL_TEST_PACKAGES` 指向仓库的 `packages` 目录，再运行 `dotnet test PathDial.Tests`。
- 使用 PowerShell 7 运行 `.\scripts\publish.ps1`。脚本生成安装程序、第三方源码包、可用的增量补丁和 `update.json`。首次构建会下载锁定版本的依赖并验证 SHA-256。可用 `.\scripts\test-installer.ps1 -Payload <发布目录>` 在隔离目录验证安装、覆盖修复和卸载。该测试跳过管理员权限、系统注册、快捷方式和计划任务变更。
- Windows 0.1.4 是增量更新起点。构建脚本将原始 `PathDial.exe` 归档到本地 `artifacts/delta-bases/v版本号/`，请保留最终发布时的副本，换构建机时同步该目录。脚本默认从最近四个不低于 0.1.4 且早于目标版本的程序生成直达补丁。也可用 `-DeltaBase` 传入旧版主程序路径数组。构建器核对版本和复原结果，跳过大小达到安装包 85% 的补丁。没有基线仍可发布，更新器会用安装程序升级。
- 每次发布在同一 GitHub 正式 Release 上传 `PathDial-版本号-win-x64-setup.exe`、`update.json`、`PathDial-版本号-third-party-sources.zip` 及清单中列出的增量补丁。在安装程序下载处标明对应源码链接。将同一组文件放在 `packages/v版本号/` 作为镜像，保持文件名和 SHA-256 一致。
