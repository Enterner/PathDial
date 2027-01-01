# PathDial

[Windows 0.1.7 安装程序](https://github.com/Enterner/PathDial/releases/download/v0.1.7/PathDial-0.1.7-win-x64-setup.exe) · [Android 0.1.7 APK](https://github.com/Enterner/PathDial/releases/download/v0.1.7/PathDial-0.1.7-android.apk) · [第三方源码](https://github.com/Enterner/PathDial/releases/download/v0.1.7/PathDial-0.1.7-third-party-sources.zip) · [SHA-256](packages/v0.1.7/SHA256SUMS.txt)

## 0.1.7 按应用选择代理模式

在 Windows 的「代理应用」或 Android 的「应用」里，打开浏览器的「线路」，选择或勾选「规则代理」，再选「跟随全局」、固定节点或策略组并保存。开启应用开关后，匹配国内域名、国内 IP 或局域网的连接直连，其余连接走所选线路。其他应用可以继续使用全局代理。关闭应用开关即可恢复系统直连。

已有设置默认使用全局代理。规则数据随版本离线更新，部分使用境外 CDN 的站点可能仍会经过代理。Android 仍沿用原有的 UDP 443 限制，浏览器可回退到 TCP。

## Windows 0.1.4

- 首次提供中文安装向导和应用内增量更新。0.1.2、0.1.3 用户请从托盘退出旧版，运行一次安装包。0.1.4 是首个支持接收增量补丁的版本。
- 已装过本次替换前的 0.1.4 用户也请手动覆盖安装一次。版本号不变，旧程序不会自动检测到同版本的新安装包。
- 修复固定出口网卡回显。登录后自动恢复上次开启的代理，网卡未就绪时等待重试。
- 仪表盘切换节点时，可在下拉列表中单独测速，无需切换线路。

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

**首次安装**　从上方下载入口或 [GitHub Releases](https://github.com/Enterner/PathDial/releases) 下载 `PathDial-版本号-win-x64-setup.exe`。安装版默认放在 `Program Files\PathDial`，提供开始菜单入口、可选桌面快捷方式和卸载程序。安装完成时可选装 ProxiFyre。驱动安装需要联网。已有便携版的用户请先从托盘退出旧程序，安装后继续使用当前 Windows 用户的配置。旧目录无需移动。

**日常更新**　安装版启动后以及每隔 6 小时检查 GitHub Releases。仅提示正式的 Windows 版本。点击「网络与设置 → 程序更新 → 一键更新」后，程序优先下载与当前 EXE 匹配的直达补丁，从本地复用未变化的数据块。没有合适的补丁、内核变化或补丁失败时，自动下载同一版安装程序并提取更新文件。更新器使用 GitHub 发布资产的 SHA-256 和 `update.json` 核对下载内容。

下载和校验期间代理继续工作。程序准备好新文件后会断开代理，原位替换并自动重启。已有连接可能中断。若替换失败或新版在显示窗口前退出，会尝试恢复旧文件。安装版的上次备份位于程序目录下的 `.pathdial-previous`。用户设置和订阅缓存保留在 `%LocalAppData%\PathDial`，卸载时也会保留。

开机自启会在当前用户登录后恢复上次的代理开关。固定出口未就绪时会等待，连接失败后每 30 秒重试，可点「取消恢复」。如果计划任务仍指向其他副本，可在设置里选择「改用当前版本自启」。

新版 Windows 包内的 `Documentation.zip` 包含说明、许可证与第三方声明。对应第三方源码包与 Windows 安装程序 放在[同一版 GitHub Release](https://github.com/Enterner/PathDial/releases)，文件名为 `PathDial-版本号-third-party-sources.zip`。此前的 0.1.2 和 0.1.3 官方包已在主 ZIP 内附带源码。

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
