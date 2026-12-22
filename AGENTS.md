# AGENTS.md — 给编码代理的仓库约定

本文件适用于仓库根目录及所有子目录。它同样适用于人类协作者的代码审查。目标：在公开、多人协作的 WinUI 3 项目中保留清晰的架构边界与许可信息，不把本机调试痕迹带进版本库。

## 先阅读

1. [README.md](README.md)：运行、构建、测试、目录结构与已知限制。
2. [docs/架构与内存规范.md](docs/架构与内存规范.md)：资源分层、进程隔离、UI 线程、懒加载、列表虚拟化与 review checklist。
3. [docs/架构体检报告.md](docs/架构体检报告.md)：2026-11-18 的历史体检快照，不要当作当前实测结论。
4. [CREDITS.md](CREDITS.md) 与 [LICENSE](LICENSE)：原版致谢、第三方来源与 GPLv2 义务。
5. [docs/版本与发布.md](docs/版本与发布.md)：0.x 早期预览的版本规则、pre-release 标记与稳定版条件。
6. [docs/协作与安全.md](docs/协作与安全.md) 与 [SECURITY.md](SECURITY.md)：分支保护、协作者权限、Actions、漏洞私密报告与凭据处理。

## 项目边界

- 技术基线：x64 WinUI 3 桌面应用，`.NET 10`（`net10.0-windows10.0.19041.0`，最低 10.0.17763.0），Windows App SDK **2.6.5**（self-contained）。UI 采用轻量状态存储（`Core/AppState.cs` + `Core/Mvvm.cs`）配合 C# 视图构建与 `App.xaml` 原生 `ThemeResource` 样式，不依赖重型第三方 UI 框架。
- 入口与窗口：`App.xaml(.cs)`、`MainWindow.xaml(.cs)`（主窗口与任务栏进度）、`TaskQueueWindow.cs`（按需弹出的独立压制/队列窗口）；页面在 `Pages/`；共享核心在 `Core/`；纯 .NET 单元测试在 `tests/MarukoToolbox.Tests/`。
- **默认主核心（全 FFmpeg）**：所有页面默认通过独立进程 `ffmpeg` / `ffprobe` 执行（经 `Core/Runner.cs` 与 `Core/Cmd.cs`），支持软件编码（x264 / x265 / SVT-AV1 / VP9）及后台真机探活的硬件编码（NVENC / QSV / AMF），并通过 `-progress pipe:1` 获取精确进度。
- **可选 HandBrake 引擎**：保留 `HandBrake.Interop/` 与 `tools/handbrake/hb.dll`（1.11.2），**严格懒加载**，仅在用户显式选择 HandBrake 引擎或运行 `--hbtest` / `--selftest` 时按需启用；若存在 `HandBrakeCLI.exe` 优先走进程外 CLI。硬件编码器始终走 FFmpeg 隔离分支。
- `HandBrake.Interop/` 是随仓库携带的上游 C# interop 源码，`tools/handbrake/hb.dll` 是原样携带的 GPLv2 原生库。**除有明确上游依据的修复外，不要顺手重排、重格式化或大改这个目录**；改动第三方文件时保留原版权/许可证头，并更新致谢或说明。

## 架构红线

### 进程隔离与可选 libhb

- ffmpeg、ffprobe、mkvmerge、HandBrakeCLI、外部播放器必须通过 `Core/Runner.cs` 独立进程运行，使用 `ArgumentList` 传参并分离 stdout/stderr，禁止把 ffmpeg 改为进程内调用。
- 不要在 `Core/HbCore.cs` 之外新增对 libhb 的直接 P/Invoke；**禁止**在启动路径预加载 `hb.dll`。所有 libhb 调用必须走 `HbCore.Gate` 串行化，取消调用 `hb.StopEncode()`，释放前保留约 400ms 收尾等待。
- **硬件编码器不要走 libhb。** 任何 NVENC / QSV / AMF 编码都必须经 FFmpeg 独立进程执行。
- 不要删除 `--jobtest`、`--jobfail`、`--hbtest`、`--enc`、`--selftest` 等诊断入口；它们用于自动化验证管线。

### UI 线程、状态与生命周期

- `TaskQueue` 任务主体在后台线程执行，**禁止**在其中读写任何 UI 控件；先由 UI 线程构造不可变任务快照，状态与日志回传走 `TaskQueue.UiDispatcher`。
- **禁止**在 UI 线程使用 `.Result` / `.GetAwaiter().GetResult()` 阻塞外部进程。
- 所有静态事件或跨对象事件订阅（`Encoders.CapabilitiesUpdated`、`AppState` 事件、`QueueItem.PropertyChanged`、`TaskQueue` 事件）必须在页面 `Unloaded` 或窗口 `Closed` 时成对解除。

### 资源、内存与数据对象

- 全局主题样式只在 `App.xaml` 与 `Core/Ui.cs` 定义，统一使用 WinUI 3 原生 `{ThemeResource ...}`，页面不得新建 `ResourceDictionary` 或写死浅深色画刷，主题切换不重建页面、不丢失状态。
- 长列表必须虚拟化（`ListView` / `ItemsRepeater`）；任务日志实时流式写文件，内存仅保留有界窗口（300 行 / 单行 8000 字符）。
- 临时文件统一经 `AppPaths.NewTempFile` 写入按进程隔离的会话目录，避免多实例覆盖。

## 构建、测试与仓库卫生

- 构建与单元测试命令见 [README.md](README.md)。纯核心改动必须补充 `tests/MarukoToolbox.Tests` 单元测试并确保通过。
- 修改工作流时保持最小权限：默认 `GITHUB_TOKEN` 只读，checkout 不保留凭据，Action 使用完整 commit SHA，不改回浮动标签。
- `MarukoToolbox.csproj` 与 `Directory.Build.targets` 当前绑定了 **Windows SDK BuildTools 10.0.28000.2957** 的 `makepri.exe` 路径；升级时两处同步修改。`scripts/trim-publish.ps1` 的目标目录安全校验不可削弱。
- `hb.dll` 来源于 HandBrake 上游，不要移到 Git LFS 或删除；`tools/handbrake/HandBrakeCLI.exe` 及临时包已加入 `.gitignore`，不要追踪。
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
