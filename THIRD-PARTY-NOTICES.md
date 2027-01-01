# 第三方声明

## 国内分流数据

Windows 与 Android 使用 [MetaCubeX/meta-rules-dat](https://github.com/MetaCubeX/meta-rules-dat) 的 [国内域名](https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geosite/cn.mrs) 和 [国内 IP](https://raw.githubusercontent.com/MetaCubeX/meta-rules-dat/meta/geo/geoip/cn.mrs) 离线规则。两份文件仅重命名，项目许可证为 [GPL-3.0](https://github.com/MetaCubeX/meta-rules-dat/blob/master/LICENSE)。构建时从仓库 rules 目录加载。

新版 Windows 主包将许可与声明放在 `Documentation.zip`。下表中的源码路径位于独立的 `PathDial-版本号-third-party-sources.zip`，请在 [GitHub 下载目录](https://github.com/Enterner/PathDial/releases) 中选择与程序相同的版本。早期整合包中的路径位于主 ZIP。

## PathDial 运行时

- WPF UI 与 WPF UI Abstractions 4.3.0 采用 MIT 许可。包内的 `licenses/WPF-UI-LICENSE.md` 和 `licenses/WPF-UI-NOTICES.txt` 来自 NuGet 包。
- YamlDotNet 16.3.0 采用 MIT 许可。包内的 `licenses/YamlDotNet-LICENSE.txt` 来自对应版本源码。
- .NET 10、WPF、Windows Forms 和 ProtectedData 的许可及第三方声明随包放在 `licenses/`。

## 随包提供的独立程序

| 组件 | 上游许可 | 源码归档 |
| --- | --- | --- |
| Mihomo v1.19.34 x64 | [GPLv3](https://github.com/MetaCubeX/mihomo/blob/v1.19.34/LICENSE) | `third-party/sources/mihomo-v1.19.34-source.tar.gz` |
| ProxiFyre v2.8.0 x64 | [AGPLv3](https://github.com/wiresock/proxifyre/blob/v2.8.0/LICENSE) | `third-party/sources/proxifyre-v2.8.0-source.tar.gz` |
| ProxiFyre 的 NDISAPI 子模块 | [MIT](https://github.com/wiresock/ndisapi/blob/fc03ee7b42775cf3b109edd71d291fde0577c8ae/LICENSE) | `third-party/sources/ndisapi-fc03ee7-source.tar.gz` |

`third-party/release-dependencies.json` 记录所用上游二进制和源码的 URL 与 SHA-256。Mihomo 的二进制取自发行 ZIP，随包命名为 `mihomo.exe`。ProxiFyre 提供原版 x64 联网安装程序，WinpkFilter 和 Microsoft VC++ Runtime 由上游安装程序按需获取。两个程序独立运行。

源码归档保留上游许可、项目文件和构建脚本。重建 ProxiFyre 时，将 NDISAPI 归档的内容放入主源码的 `external/ndisapi/`，其余构建条件见归档内的 `docs/installer.md`。重建 Mihomo 时，请使用归档内的 `go.mod`、`go.sum` 和发行工作流。公开分发二进制时，按各自许可证向接收方提供与发行版本一致的完整对应源码及适用的第三方声明。

其他系统和安装条件见 [前置条件与随包分发](PREREQUISITES.md)。
