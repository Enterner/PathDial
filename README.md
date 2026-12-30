# PathDial

[下载 Windows x64 便携版](https://github.com/Enterner/PathDial/raw/refs/tags/v0.1.3-unified/packages/v0.1.3/PathDial-0.1.3-win-x64.zip) · [下载 Android APK](https://github.com/Enterner/PathDial/raw/refs/tags/v0.1.3-unified/packages/v0.1.3/PathDial-0.1.3-android.apk) · [SHA-256 校验值](packages/v0.1.3/SHA256SUMS.txt)

PathDial 0.1.3 为 Windows 桌面端新增开机自启（基于任务计划程序静默提权启动）、耗时按钮旋转加载动画、节点列表单节点测速，以及启动时自动延续上次代理开关与网段规则状态。Android 端同步升级到 0.1.3，支持策略组拖动排序、多个节点并发测速和按钮加载动画，应用页精简为「我的应用」和「全部」。

Android 10 及以上支持 arm64-v8a 和 x86_64。当前 APK 沿用本机测试签名，升级时请保留应用数据。详见 [Android 使用与构建说明](PathDial.Android/README.md)。

## 0.1.3 双端更新

- Windows 节点列表支持按订阅收藏、隐藏超时、延迟升序和定位当前节点。鼠标悬停延迟可看最近 8 次记录。批量测速只处理当前筛选结果，点「停止排队」后已启动的探测会继续完成。
- 按 Ctrl+F 搜索节点，在应用页可搜索应用名、路径和线路。托盘菜单可切换策略组、收藏节点、列表前部的节点和应用预设。
- 仪表盘点「活跃连接」查看当前连接的目标、节点和流量，支持搜索和刷新。独立入口按应用汇总，共享入口合并展示。已关闭连接不计入明细。
- 「网络与设置」可为当前已缓存的远程订阅启用每 6、12 或 24 小时自动刷新。默认关闭，程序运行期间检查。更新可能重置旧连接，失败后自动检查会推迟 15 分钟。
- Android 端的快捷开关、诊断和应用管理见 [手机端说明](PathDial.Android/README.md)。

## 使用场景

### Antigravity、Codex 走代理，国内应用直连

在中国大陆使用 Antigravity（反重力）、Codex 等 AI Agent 时，可以让这些应用通过你配置的代理连接各自的服务，同时用常用浏览器直连国内网站，企业微信、网盘等应用也继续使用 Windows 原有路由。

导入订阅并选择节点后，在「代理应用」里添加并勾选需要代理的 Agent 程序，使用「ProxiFyre 透明分流」开启代理。常用浏览器和其他希望直连的应用保留为未选中。

### 双网卡办公，代理使用指定出口

当单位要求办公网直连，并允许设备同时接入另一条网络、在该网络上使用代理时，可以用两张网卡把办公连接与 Agent 的代理流量分开。

1. 用「以太网」接入办公网，用「WLAN」连接获准使用的独立外网，例如手机热点。
2. 在「网络与设置 → 固定出口」选择「WLAN」，在「代理应用」中勾选需要走代理的 Antigravity、Codex 等程序。
3. 代理流量从「WLAN」出站。未选中的办公应用沿用 Windows 路由。如需把某个办公网段固定到「以太网」，可在「网段分流」使用「网段强制绑定」。

指定出口离线时，PathDial 会阻断受管代理流量。出口恢复后，默认需要在仪表盘手动恢复代理。

## Windows 运行说明

点击上方链接下载 Windows 便携版。升级前请从托盘退出旧版。完整解压后打开 `PathDial.exe`，出现 Windows 用户账户控制提示时请选择「是」。标准包包括 .NET 桌面运行时、Mihomo 和 ProxiFyre 联网安装程序。新电脑安装步骤、各引擎的前置条件和再分发说明见 [前置条件与随包分发](PREREQUISITES.md)。

首启可以导入当前 Windows 用户的 VPN++ 设置。在「网络与设置」中可保存多个订阅，点击「使用」切换并恢复该订阅上次选择的节点。当前源码支持使用 Mihomo 热重载更新或切换订阅，已有连接可能中断。

本地订阅按原路径读取。远程地址和已验证的订阅缓存由当前用户的 DPAPI 加密保存。启动时优先使用缓存，首次加载或缺少可用缓存时下载。点击当前订阅的「刷新」可获取最新节点，刷新失败会保留原有节点和缓存。

节点测速使用 Mihomo 的统一延迟模式。在「网络与设置 → 节点测速地址」中可选择与其他客户端相同的测试目标。

| 引擎 | 接管范围 | 依赖 |
| --- | --- | --- |
| ProxiFyre 透明分流 | 所选应用的 TCP / UDP，支持待命、后启动应用和动态选择 | Mihomo、ProxiFyre、正在运行的 WinpkFilter 驱动和管理员权限 |
| 代理启动应用 | 通过浏览器参数或环境变量使用代理的进程树，TCP | Mihomo |

网段分流使用动态 WFP 规则和 ActiveStore 路由，支持 IPv4、IPv6、网卡专网限制和网段强制绑定。修改规则后点击「应用规则」。固定出口默认需要在网卡恢复后手动恢复代理。

「网络与设置 → 权限与驱动」显示当前接管引擎所需的驱动。ProxiFyre 使用 [Windows Packet Filter Runtime](https://www.ntkernel.com/windows-packet-filter/download/)。代理启动应用可直接使用 Mihomo。

旧配置若选择了 WFP 驱动接管，升级后会使用默认的 ProxiFyre 透明分流。

VPN++ 与 PathDial 可以并存。使用新版接管前从旧版托盘退出。回退时，从 PathDial 托盘选择「退出 PathDial」释放资源，再打开 VPN++。设置保存在 `%LOCALAPPDATA%\PathDial\app-settings.json`。

## 源码与构建

| 项目 | 职责 |
| --- | --- |
| PathDial.Desktop | WPF 界面、轻量 MVVM、托盘和服务装配 |
| PathDial.Core | 会话状态、模型和测速调度 |
| PathDial.Windows | 配置存储、订阅、Mihomo、接管引擎和 Windows 网络配置 |
| PathDial.Tests | 配置兼容、会话、调度、资源回收和本地 Mihomo 集成 |

```powershell
dotnet build PathDial.slnx
dotnet test PathDial.slnx
dotnet run --project PathDial.Desktop -- --demo
.\scripts\publish.ps1
```

`--demo` 加载 1,000 个模拟节点，用于检查长名称、列表和弹层。它使用演示会话和独立实例。要执行真实 Mihomo 的回环测试，先将 `PATHDIAL_TEST_MIHOMO` 指向本机内核，再运行测试。测试包含本地 YAML、内联代理集合、节点测速、流量统计及切换后的旧连接关闭。

## 预览状态

已在 Windows 11 x64（内部版本 26200）上构建，并使用本机 Mihomo 完成本地测试。实际 ProxiFyre TCP/UDP 接管、物理网卡断线与恢复、ActiveStore 路由和过滤规则需在专用环境验收。交互及相同负载下的性能对照待验收。ProxiFyre 的联网安装程序在目标机按需补齐 WinpkFilter 和 VC++ 运行时。

第三方依赖见 [第三方声明](THIRD-PARTY-NOTICES.md)。PathDial 自有源码许可待确定。
