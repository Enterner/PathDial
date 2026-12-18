# PathDial Android 基础版

当前版本为 `0.1.2`，应用 ID 为 `io.pathdial.android`。支持 Android 10 及以上，包含 arm64-v8a 和 x86_64。Android 工程可独立构建，与 Windows 客户端分开存储配置。

## 首次使用

1. 在手机上安装 `PathDial-0.1.2-android.apk`。如果系统提示需要安装权限，仅为打开此 APK 的应用临时允许安装。
2. 在「订阅」添加 HTTPS 订阅地址，或从系统文件选择器导入含 `proxies` 的 Clash YAML。只导入服务节点。单份文件上限 8 MiB。
3. 在「节点」点选线路。右侧可测速、收藏。上方可以按延迟排序、隐藏失败项、只看收藏和定位当前节点。搜索或筛选后，批量测速只测试列表里的节点，最多并发 8 个。点「停止」取消剩余测试。
4. 在「应用 → 全部」添加应用。新应用默认关闭，在「我的应用」点右侧开关启用或暂停代理。点「线路」可跟随全局，或搜索并指定节点、策略组。点应用名称可管理关联依赖、查看包名或移除。开启「系统服务」可查看没有桌面入口的联网组件。
5. 在「连接」点主按钮并同意系统 VPN 授权。允许通知后可从通知栏断开。已连接时可管理订阅、切换节点和调整应用，修改代理范围可能重建隧道。点击首页右上角查看诊断，首页显示实时速率、连接时长和累计流量。

## 预设与关联代理

首页和应用页均可切换预设。「创建后立即切换」默认关闭，连接中切换到空预设或撤销最后一个主应用前会提示。复制预设也会复制其中的独立依赖设置。

首次选中应用时，PathDial 按已知组合、安装包声明、权限及 SDK 信息匹配本机组件。这是静态推荐，不证明组件正在替某个应用联网。可以只选主应用、手动补充、重新探测。勾选「仅对当前预设生效」可独立配置，其他预设继续沿用全局设置。使用「恢复跟随全局配置」可清除独立设置。

以 Gemini 为例，Google 应用可能承载其界面。若已安装，Google 应用和 Google Play 服务会作为强关联或推荐项供确认，Google 服务框架和 Play 商店默认可选。代理共享服务也会影响其他调用它们的应用。既有依赖选择会保留，需变更时点应用名称并选择「管理关联依赖」。

关闭开关会保留应用和线路。我的应用中的开关优先于自动关联，已关闭的应用不会随其他主应用自动启用。未单独添加的关联服务跟随来源应用，多个来源路线不同时跟随全局。Android 以 UID 识别网络连接，同一 UID 无法分开路由。启用多条不同线路后，无法识别归属的连接会被拒绝。独立线路失效后请重新选择，或切回「跟随全局」。

## 连接诊断

- 首页连接后通过当前节点检测 `https://www.gstatic.com/generate_204`，停留在首页时约每 90 秒复测。检测成功仅代表该探测地址可达。点击右上角可手动复测，并查看本次运行最近 20 条事件，记录不含对话或订阅链接。
- 转发库 TCP 读写空闲超时由 5 分钟延长到 15 分钟，UDP 仍为 60 秒。只监听默认网络切换，不再因为另一条网络可用就清空所有连接。全局切换仅清理全局旧连接。修改应用范围和独立线路可能重建隧道。客户端不会自动重放消息。
- Android 版 Mihomo v1.19.34 强制禁用 TCP Keep Alive。上游节点、运营商和远端服务器都可能有独立的超时策略，延长本地超时不能保证整条链路始终有效。

## 数据和限制

- 可保存多份订阅。首次下载失败仍保留地址。更新失败保留旧节点。重新启动读取上次缓存，需要刷新时点「更新」。文件导入会保存副本，文件变化后需要重新导入。
- 配置和订阅缓存保存在应用私有目录，使用 Android Keystore 管理的 AES-GCM 密钥加密。订阅链接可能含凭据，建议只用可信的 HTTPS 来源。清除应用数据或卸载会丢失本机配置。
- 导入、测速或连接期间，内核需要在应用私有缓存中读取临时明文配置，正常结束时清理。非正常退出后下次启动清理残留目录。SOCKS 和控制接口使用本地随机端口及随机口令。
- 系统 VPN 通过应用允许列表接管流量，hev-socks5-tunnel 将 TCP 和 UDP 转给当前 Mihomo 节点。UDP 可用性取决于节点。VPN 断开后应用会恢复使用系统网络。没有断网保护、双网络出口绑定或开机自连。
- 在 Android 12 x86_64 模拟器上验证了从链接及文件导入、缓存恢复、失败重试、节点切换和测速、按应用 VPN、TCP 和 UDP 回包、DNS 映射和通知栏断开。已在 ARM64 真机上测试分流和内核热重载。蜂窝网络切换、各厂商的省电策略尚未验证。

## 在 Windows 上构建

准备 PowerShell 7、JDK 17、Android SDK Platform 35、Build Tools 35.0.0 和 NDK r27c。设置 `JAVA_HOME`、`ANDROID_HOME` 和 `ANDROID_NDK_HOME`。也可用脚本的 `-Sdk` 与 `-Ndk` 参数指定路径。当前开发机的 SDK 和 NDK 还可从 `artifacts/android-tools` 读取。

在仓库根目录运行

```powershell
pwsh -File .\PathDial.Android\build.ps1
```

脚本从 GitHub 获取固定版本的内核与转发库，核验 SHA-256 后使用 ndk-build、AAPT2、javac、D8、zipalign 和 apksigner 打包。使用 `-RebuildNative` 可重新编译转发库。输出位于 `artifacts/android/PathDial-0.1.2-android.apk`。加 `-Preview` 可生成独立包名 `io.pathdial.preview` 的测试包，输出到 `artifacts/android-tools/preview.apk`。

首次构建自动生成本机测试签名 `artifacts/android-tools/local-test.jks`。需要覆盖安装时请保留此文件。此签名仅供测试，勿用于正式发布，勿将私钥提交到仓库。

## 依赖

- [Mihomo v1.19.34](https://github.com/MetaCubeX/mihomo/releases/tag/v1.19.34) 作为独立进程运行，使用上游 Android 构建。[对应源码](https://github.com/MetaCubeX/mihomo/tree/v1.19.34) 采用 GPL-3.0 许可。
- [hev-socks5-tunnel 2.21.0](https://github.com/heiher/hev-socks5-tunnel/releases/tag/2.21.0) 使用上游源码和 JNI 接口。其许可证和 hev-task-system、lwIP、libyaml、Mihomo 的许可证随 APK 放在 `assets/licenses`。
