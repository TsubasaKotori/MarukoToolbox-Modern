# AGENTS.md — 给编码代理的仓库约定

本文件适用于仓库根目录及所有子目录。它同样适用于人类协作者的代码审查。目标：在公开、多人协作的 WinUI 3 项目中保留清晰的架构边界与许可信息，不把本机调试痕迹带进版本库。

## 先阅读

1. [README.md](README.md)：运行、构建、测试、目录结构与已知限制。
2. [docs/架构与内存规范.md](docs/架构与内存规范.md)：资源分层、进程隔离、UI 线程、懒加载、列表虚拟化与 review checklist。
3. [docs/架构体检报告.md](docs/架构体检报告.md)：2026-11-18 的历史体检快照，不要当作当前实测结论。
4. [CREDITS.md](CREDITS.md) 与 [LICENSE](LICENSE)：原版致谢、第三方来源与 GPLv3 义务。
5. [docs/版本与发布.md](docs/版本与发布.md)：0.x 早期预览的版本规则、pre-release 标记与稳定版条件。
6. [docs/协作与安全.md](docs/协作与安全.md) 与 [SECURITY.md](SECURITY.md)：分支保护、协作者权限、Actions、漏洞私密报告与凭据处理。

## 项目边界

- 技术基线：x64 WinUI 3 桌面应用，`.NET 10`（`net10.0-windows10.0.19041.0`，最低 10.0.17763.0），Windows App SDK **2.6.5**（self-contained）。UI 采用轻量状态存储（`Core/AppState.cs` + `Core/Mvvm.cs`）配合 C# 视图构建与 `App.xaml` 原生 `ThemeResource` 样式，不依赖重型第三方 UI 框架。
- 入口与窗口：`App.xaml(.cs)`、`MainWindow.xaml(.cs)`（主窗口与任务栏进度）、`TaskQueueWindow.cs`（按需弹出的独立压制/队列窗口）；页面在 `Pages/`；共享核心在 `Core/`；纯 .NET 单元测试在 `tests/MarukoToolbox.Tests/`。
- **默认主核心（全 FFmpeg）**：所有页面默认通过独立进程 `ffmpeg` / `ffprobe` 执行（经 `Core/Runner.cs` 与 `Core/Cmd.cs`），支持软件编码（x264 / x265 / SVT-AV1 / VP9）及后台真机探活的硬件编码（NVENC / QSV / AMF），并通过 `-progress pipe:1` 获取精确进度。
- **可选 HandBrakeCLI 引擎**：通过「设置 → 组件中心」按需下载官方 `HandBrakeCLI.exe`，在视频页把「压制引擎」切换为 HandBrake 后以**独立进程**运行（`Core/HbCore.cs` 只生成 CLI 参数）；`--hbtest` / `--selftest` 的 HandBrake 分支仅在检测到 HandBrakeCLI 时执行。仓库与发布包不再包含 `HandBrake.Interop/`、`hb.dll` 或任何 libhb P/Invoke；不要重新引入 HandBrake 进程内依赖或 libhb。硬件编码器始终走 FFmpeg 隔离分支。
- **组件中心**：`Pages/ComponentsPanel.cs` 直接嵌入 `Pages/SettingsPage.cs` 的「组件中心」分区（左侧导航不再有独立的组件中心页面），承载外部组件的检测状态、路径指定、集成下载与官方下载站 / 镜像链接；未安装组件的主按钮为「下载」，已安装组件切换为「重新安装」。集成下载统一经 `Core/ToolDownloader.cs`（HTTPS 下载到 `AppPaths` 用户数据目录，解压前校验 zip-slip 并离线在后台线程执行）；FFmpeg 可选 gyan.dev、BtbN 或用户自定义镜像地址，MKVToolNix、MediaInfo 与 HandBrakeCLI 从官方发布地址下载。集成下载安装的组件在「⋯」菜单提供「删除」（确认后经 `ToolDownloader.DeleteManagedFolder` 删除 `AppPaths.ManagedToolsDir` 内的组件目录、清理对应设置并刷新状态），「清除自定义路径」仅对用户手动指定的路径显示；替换或删除 MediaInfo.dll 前先 `MediaInfoNative.Unload()`。组件二进制只在运行时下载，不进入仓库或发布包。

## 架构红线

### 进程隔离

- ffmpeg、ffprobe、mkvmerge、mkvextract、HandBrakeCLI、外部播放器必须通过 `Core/Runner.cs` 独立进程运行，使用 `ArgumentList` 传参并分离 stdout/stderr，禁止把 ffmpeg 改为进程内调用。MediaInfo.dll 仅可按需动态加载，不得阻塞启动路径。
- **任何 NVENC / QSV / AMF 编码都必须经 FFmpeg 独立进程执行**；不要引入 libhb / HandBrake 进程内编码或其他进程内编码库。
- 不要删除 `--jobtest`、`--jobfail`、`--hbtest`、`--enc`、`--selftest` 等诊断入口；它们用于自动化验证管线。

### UI 线程、状态与生命周期

- `TaskQueue` 任务主体在后台线程执行，**禁止**在其中读写任何 UI 控件；先由 UI 线程构造不可变任务快照，状态与日志回传走 `TaskQueue.UiDispatcher`。
- **禁止**在 UI 线程使用 `.Result` / `.GetAwaiter().GetResult()` 阻塞外部进程。
- 所有静态事件或跨对象事件订阅（`Encoders.CapabilitiesUpdated`、`AppState` 事件、`QueueItem.PropertyChanged`、`TaskQueue` 事件）必须在页面 `Unloaded` 或窗口 `Closed` 时成对解除。
- **页面只保留当前实例**：`MainWindow` 切页前 `_pages.Clear()` 并重建目标页，页面 `Unloaded` 必须把控件状态写回 `AppState` / `AppSettings`，新页面构造时从状态恢复；禁止依赖页面实例字段跨导航保存数据。命令预览与设置落盘须去抖。离开的页面要真正被回收：`ItemsRepeater.ItemTemplate` 的工厂不得强引用页面（用 `WeakReference<Page>`，见三个批量页的 `BatchRowFactory`）、绑定共享集合的 `ItemsSource` 在 `Unloaded` 置空并在 `Loaded` 重绑、`DispatcherQueueTimer` 在 `Unloaded` 停止并解绑 `Tick`；`MainWindow` 切页后延迟合并触发一次 GC（`CollectReleasedPage()`）。

### 资源、内存与数据对象

- 全局主题样式只在 `App.xaml` 与 `Core/Ui.cs` 定义，统一使用 WinUI 3 原生 `{ThemeResource ...}`，页面不得新建 `ResourceDictionary` 或写死浅深色画刷，主题切换不重建页面、不丢失状态。
- 卡片表单行用 `Ui.Row(...)`（`AdaptiveRow`/`AdaptiveRowLayout`，窄窗按「标签+控件」单元换行，宽度来自 `MeasureOverride`、不订阅窗口 `SizeChanged`）；清空按钮统一用 `Ui.ClearBtn` 放进卡片标题栏的 `Ui.Group` `rightHeader`，有单文件/批量模式切换的卡片里清空在切换控件左侧（`HStack(8, clearBtn, modeSwitch)`），无切换的卡片（常用/抽取/MediaInfo）清空在标题栏右侧。`Ui.Page` 与 `MediaInfoPage._scroll` 用 WinUI 3 的 `ScrollView`，并经 `Ui.ScrollHost` 把滚轮步长设为正常的 100 DIP/格（`ScrollView` 默认约 38 DIP，见 microsoft-ui-xaml#9368），同时用 `ScrollAnimationStarting` 把默认约 0.6 秒的缓停动画缩到 250ms（不要再引入自写滚轮动画）；详见 `docs/架构与内存规范.md` 第 6 节第 10–12 条。
- 长列表必须虚拟化（`ListView` / `ItemsRepeater`）；任务日志实时流式写文件，内存仅保留有界窗口（300 行 / 单行 8000 字符）。
- 临时文件统一经 `AppPaths.NewTempFile` 写入按进程隔离的会话目录，避免多实例覆盖。

## 构建、测试与仓库卫生

- 构建与单元测试命令见 [README.md](README.md)。纯核心改动必须补充 `tests/MarukoToolbox.Tests` 单元测试并确保通过。
- 修改工作流时保持最小权限：默认 `GITHUB_TOKEN` 只读，checkout 不保留凭据，Action 使用完整 commit SHA，不改回浮动标签。
- 主项目仅引用模块化 `Microsoft.WindowsAppSDK.WinUI` 2.6.5（不引入 ML / AI / Search / Widgets / DWriteCore 等未用子包）；`Directory.Build.targets` 优先复用 `Microsoft.Windows.SDK.BuildTools.props` 提供的 `$(MakePriExeFullPath)`，仅缺失时回退到 **Windows SDK BuildTools 10.0.28000.2957** 的 `makepri.exe` 路径。`scripts/trim-publish.ps1` 的目标目录安全校验不可削弱。
- 不要再提交 `hb.dll`、`HandBrakeCLI.exe` 或 `HandBrake.Interop/`（HandBrakeCLI 仅由组件中心在运行时下载）；第三方组件二进制（FFmpeg / MKVToolNix / MediaInfo / HandBrakeCLI / 播放器）不随仓库或发布包分发，下载缓存和临时包不进入版本库。
- 不提交 `bin/`、`obj/`、`dist/`、`publish/`、`.dotnet/`、`.nuget-packages/`、`.vs/`、`*.log`、`*.user` 或任何私人路径/测试媒体。
- 除非使用者明确要求，不要自行 `git commit`、`git push`、创建/修改远程仓库或添加协作者。

## 文档与许可同步

- 功能、构建步骤、已知限制、依赖或路由变化时同步更新 [README.md](README.md)、[使用说明.md](使用说明.md)、`docs/`、[CREDITS.md](CREDITS.md) 与本文件。
- 发布遵守 [版本与发布策略](docs/版本与发布.md)：未达稳定条件前保持 `0.x.y` 与 pre-release。
- 原版致谢是仓库固定组成部分：`小丸工具箱原版作者 Maruko（小丸）与 LuneSeeker（月儿）、free077go（小⑦）`。修改文档时不要移除或削弱原版致谢。

## 完成定义（Definition of Done）

1. 改动符合上述架构红线，未引入启动阻塞、UI 线程阻塞、不受控长列表或事件泄漏。
2. 单元测试（`tests/MarukoToolbox.Tests`）、Release 构建、`dotnet publish` 与 `git diff --check` 均通过；可用环境执行 `--selftest` 并记录结果。
3. 文档、许可和致谢随行为同步更新，无个人路径、日志、敏感信息或生成物进入待提交差异。
