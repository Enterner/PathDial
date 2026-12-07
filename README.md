# PathDial

PathDial 是面向 Windows 的按应用分流客户端。用 C#、.NET 10、WPF 和 WPF UI 实现，以 VPN++ 2.1.4 为功能基线。

## 运行

从 `artifacts/PathDial-<版本>-win-x64.zip` 解压完整目录，打开 `PathDial.exe`。标准包包括 .NET 桌面运行时、Mihomo 和 ProxiFyre 联网安装程序。新电脑安装步骤、各引擎的前置条件和再分发说明见 [前置条件与随包分发](PREREQUISITES.md)。

首启可以导入当前 Windows 用户的 VPN++ 设置。本地订阅保留原路径，远程订阅由当前用户的 DPAPI 加密保存。导入后由用户开启代理或应用网段规则。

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
