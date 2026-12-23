# 小丸工具箱 Modern · WinUI 3 重制版

> **先向原版和开源社区致敬。** 衷心感谢 [小丸工具箱](https://maruko.appinn.me/) 的原作者 **Maruko（小丸）**、开发者 **LuneSeeker（月儿）** 与 **free077go（小⑦）**，以及所有为原版和开源音视频生态作出贡献的人。没有原版打下的基础和带来的灵感，就没有这个重制版。
>
> 本项目是独立的社区重制作品，不是小丸工具箱官方项目，也不代表原作者或原开发团队。原版名称、软件及相关权益归其权利人所有。完整致谢与第三方许可见 [CREDITS.md](CREDITS.md)。

一个面向 Windows 的 **WinUI 3 重制版**：保留老版小丸工具箱经典的单窗九标签轻量模式，以 **FFmpeg 进程隔离默认核心 + 可选 HandBrakeCLI 组件**、统一任务队列、可自由选择下载站/镜像的组件中心与现代 Windows 11 原生体验全面重构。

## 主要特性

- **WinUI 3 原生桌面体验**：Windows App SDK 2.6.5、.NET 10、x64；Mica 材质、PerMonitorV2 高 DPI、原生 `ThemeResource` 浅色/深色实时热切换（不丢失表单与批量队列）、中英双语切换、**按需弹出的独立任务队列窗口 + Windows 任务栏进度条**（空闲不占主界面空间，开始压制时自动弹出，支持单任务精简视图与多任务队列视图自适应、并发控制、暂停/继续、取消/重试、彩色流式日志与完成后动作）。
- **FFmpeg 主核心 + 可选 HandBrakeCLI 组件**：
  - 默认所有页面统一运行在进程隔离的 **FFmpeg / FFprobe** 核心上（使用 `-progress pipe:1` 精准计算帧率、倍率、真实剩余时间与预估体积）。
  - 后台非阻塞真机探活本机可用硬件编码器：**NVIDIA NVENC（含 10bit / AV1）、Intel QSV、AMD AMF**，以及软件 **x264 / x265 / SVT-AV1 / VP9**。
  - 不再随附 `hb.dll` 与 HandBrake interop；可选 **HandBrake 引擎**改由「设置 → 组件中心」按需下载官方 `HandBrakeCLI.exe`（独立进程执行，不加载 libhb），在视频页把「压制引擎」切换为 HandBrake 即可使用；硬件编码器始终走 FFmpeg 隔离进程。
- **保留小丸模式的九大现代页面**：
  - **视频**：内置/自定义压制方案、CRF / 平均码率 / 2Pass / 目标体积（MB）、分数帧率、多音轨/字幕选择、HDR→SDR 色调映射、黑边自动检测、实时命令行预览与统一队列批处理。
  - **音频**：AAC / Opus / MP3 / FLAC / ALAC / WAV 自动匹配扩展名、EBU R128 响度标准化、采样率/声道设置、同编码无损拼接与混格式自动转码拼接。
  - **常用**：一图流（支持时长上限与等比适配）、带滑块与起止帧预览的可视化快剪（无损 / 帧精确双模式）、0 秒无损元数据旋转、高画质 GIF/WebP 动图与一键压体积。
  - **封装**：统一多轨混流工作台（多音轨/多字幕/语言/标题/延迟/默认轨，支持可选 MKVToolNix `mkvmerge`）+ 批量无损换封装。
  - **抽取**：拖入即自动探测所有视频/音频/字幕/字体附件/章节轨道，勾选一键无损直出。
  - **滤镜/脚本**：默认零依赖可视化 **FFmpeg 滤镜工坊**（调色、缩放、裁剪、黑边、去交错、降噪、去色带、锐化、水印、硬字幕，内置原图/滤镜后单帧对比预览并可一键发送到视频页），并兼容生成 VapourSynth (`.vpy`) 与现代 AviSynth+ (`.avs`) 脚本。
  - **MediaInfo**：规格徽章、HDR 检测、可选原生 `MediaInfo.dll` 报告、纯文本/Markdown 导出与一键发送到视频/抽取/截取页。
  - **设置 & 帮助**：Windows 11 `SettingsCard` 界面、实测硬件能力报告与完整致谢。设置页内的 **组件中心** 以一列紧凑列表管理 FFmpeg、MKVToolNix、MediaInfo、HandBrakeCLI（可选）、预览播放器等外部组件——显示检测状态与路径，未安装时「下载」、已安装时「重新安装」到用户数据目录；FFmpeg 集成下载可在官方发布源（gyan.dev / BtbN）之间切换并支持自定义镜像地址；已下载的组件可在每行「⋯」菜单中「删除」（只移除用户数据目录里的下载副本，手动指定的路径仍用「清除自定义路径」）。每个组件同时提供官方下载站 / 镜像站链接。
- **自动化验证**：独立纯 .NET 单元测试套件（`tests/MarukoToolbox.Tests`）+ 端到端 `--selftest` 自检。

## 目录结构

```text
.
├─ App.xaml / App.xaml.cs          应用入口、原生 ThemeResource 样式、诊断与自检
├─ MainWindow.xaml(.cs)            主窗口、九标签导航、FFmpeg 引导栏与任务栏进度
├─ TaskQueueWindow.cs              按需弹出的独立压制/队列进度窗（单任务与多任务自适应）
├─ Assets/                         图标与界面素材
├─ Pages/                          九个页面（Video / Audio / Common / Mux / Extract / Avs(滤镜脚本) / MediaInfo / Settings（含组件中心）/ Help）
├─ Core/                           统一命令构建、滤镜图、预设、队列与进度、工具探测与集成下载、硬件探活、媒体探测、状态存储、可选 HandBrakeCLI 封装
├─ tests/MarukoToolbox.Tests/      纯 .NET 单元测试套件（零外部 NuGet 依赖）
├─ scripts/                        PRI 生成与带路径安全校验的发布裁剪脚本
├─ docs/                           架构与内存规范、历史体检记录、已知问题、版本与发布策略、协作与安全
├─ .github/                        PR 模板、CODEOWNERS、Dependabot 与 Windows 构建/测试 CI
├─ AGENTS.md                       给编码代理的仓库约定与架构红线
├─ CONTRIBUTING.md                 参与开发、提交 Issue / PR 的流程
├─ SECURITY.md                     私密漏洞报告与凭据泄露处理说明
├─ CREDITS.md                      原版致谢、第三方组件与许可证说明
├─ 使用说明.md                     面向使用者的功能说明
├─ Directory.Build.targets         无 Visual Studio 工作负载时的 PRI 构建流程
├─ MarukoToolbox.csproj            WinUI 3 项目配置
└─ LICENSE                         GPLv3 全文
```

## 环境要求

- Windows 10 1809 及以上或 Windows 11，x64。
- [.NET 10 SDK](https://dotnet.microsoft.com/download) 用于构建；运行发布版需要 .NET 10 Runtime（x64，或包含它的 .NET 10 Desktop Runtime）。
- [FFmpeg](https://ffmpeg.org/)（`ffmpeg.exe` 与 `ffprobe.exe`）：可由系统 `PATH` 自动识别、在「设置 → 组件中心」指定路径，或在那里一键下载并自动安装到用户数据目录（可选 gyan.dev、BtbN 发布源或自定义镜像）。
- 可选增强组件（均在「设置 → 组件中心」管理）：HandBrakeCLI（可选 HandBrake 引擎）、MKVToolNix（`mkvmerge.exe` / `mkvextract.exe`）、`MediaInfo.dll`、`mpv` / `ffplay`。

## 构建、测试与发布

```powershell
dotnet restore .\MarukoToolbox.csproj -p:Platform=x64
dotnet run --project .\tests\MarukoToolbox.Tests\MarukoToolbox.Tests.csproj -c Release
dotnet build .\MarukoToolbox.csproj -c Release -p:Platform=x64
dotnet publish .\MarukoToolbox.csproj -c Release -p:Platform=x64 -o dist
```

`Directory.Build.targets` 会通过 `Microsoft.Windows.SDK.BuildTools` 中的 `makepri.exe` 和 `scripts/make-pri.ps1` 生成 `resources.pri`。项目采用模块化 `Microsoft.WindowsAppSDK.WinUI` 自包含打包（不含 ML / AI / Search / Widgets / DWriteCore 等未用组件）；本地重新发布前建议先清空旧 `dist/` 目录，避免残留历史版本文件。发布输出在 `dist/`，随附 `LICENSE` 与 `CREDITS.md`；不再包含 `hb.dll` 或 HandBrake 相关文件。`bin/`、`obj/`、`dist/` 不进入版本库。

## 自检

在已安装并可用 ffmpeg / ffprobe 的机器上：

```powershell
.\dist\MarukoToolbox.exe --selftest
```

自检会用 lavfi 生成测试源，端到端覆盖 FFmpeg 视频压制（CRF + 帧数、平均码率 + 分数帧率、目标体积 2Pass、字幕烧录）、无音频 MKV 字幕封装、音频（AAC / Opus 响度标准化 / MP3）、轨道抽取、一图流时长与适配、无损/重编码截取、无损/重编码旋转、GIF/WebP 动图、零依赖滤镜工坊，以及可选的 HandBrakeCLI 引擎自检（仅在已下载 / 配置 HandBrakeCLI 时执行）。日志写入数据目录 `selftest/selftest.log`，全部通过时退出码为 0。

## 版本与发布策略

当前发布处于 **0.x 早期公开预览** 阶段：版本号使用 `0.x.y`（标签 `v0.x.y`），所有 GitHub Release 均标记为 **pre-release**，不设为 Latest。完整约定见 [版本与发布策略](docs/版本与发布.md)。

## 贡献与协作

欢迎提交 Issue 和 Pull Request。开始之前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)、[AGENTS.md](AGENTS.md) 和 [架构与内存规范](docs/架构与内存规范.md)。主分支保护、Actions 策略与安全报告约定见 [协作与安全规范](docs/协作与安全.md) 与 [SECURITY.md](SECURITY.md)。

## 许可与致谢

本项目按 **GPLv3** 分发，详见 [LICENSE](LICENSE)。完整致谢（含小丸工具箱原版作者与开发团队、FFmpeg、HandBrake 等）见 [CREDITS.md](CREDITS.md)。

## 已知限制

- 「设置 → 组件中心」的集成下载（FFmpeg、MKVToolNix、MediaInfo、HandBrakeCLI）需要可访问外部发布源 / 镜像的网络连接；离线环境请手动从下载站获取，并在那里指定组件路径或加入 `PATH`。
- VapourSynth (`.vpy`) 与 AviSynth+ (`.avs`) 脚本模式用于生成和导出脚本；压制 `.avs` 需系统已安装 AviSynth+，而默认的 **FFmpeg 滤镜链**模式零依赖、开箱即用。
- 老版的「后黑」与旧式独立外部工具集成未按原形态移植；MKV 抽取与封装可通过新版轨道可视化界面直接完成，并在检测到 MKVToolNix 时自动增强。
- 详细问题跟踪见 [已知问题](docs/已知问题.md)。
