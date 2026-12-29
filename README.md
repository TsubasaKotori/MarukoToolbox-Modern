# 小丸工具箱 Modern · WinUI 3 重制版

[![License: GPLv3](https://img.shields.io/badge/license-GPLv3-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![WinUI 3](https://img.shields.io/badge/WinUI-3-0078D4)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%201809%2B%20%7C%2011%20x64-0078D4)](#下载与开始使用)
[![Release](https://img.shields.io/github/v/release/TsubasaKotori/MarukoToolbox-Modern?include_prereleases&label=release)](https://github.com/TsubasaKotori/MarukoToolbox-Modern/releases)
[![Build](https://github.com/TsubasaKotori/MarukoToolbox-Modern/actions/workflows/build.yml/badge.svg)](https://github.com/TsubasaKotori/MarukoToolbox-Modern/actions/workflows/build.yml)

> **先向原版和开源社区致敬。** 衷心感谢 [小丸工具箱](https://maruko.appinn.me/) 的原作者 **Maruko（小丸）**、开发者 **LuneSeeker（月儿）** 与 **free077go（小⑦）**，以及所有为原版和开源音视频生态作出贡献的人。没有原版打下的基础和带来的灵感，就没有这个重制版。
>
> 本项目是独立的社区重制作品，不是小丸工具箱官方项目，也不代表原作者或原开发团队。原版名称、软件及相关权益归其权利人所有。完整致谢与第三方许可见 [CREDITS.md](CREDITS.md)。

面向 Windows 的 **WinUI 3 重制版**：保留老版小丸工具箱经典的单窗九标签轻量模式，以 **FFmpeg 进程隔离默认核心 + 可选 HandBrakeCLI 组件**、统一任务队列、可按需下载的组件中心与 Windows 11 原生体验全面重构。

## 下载与开始使用

### 方式一：Microsoft Store（推荐，官方签名、支持自动更新）
<a href="https://apps.microsoft.com/detail/9nh9l9sbqfqg?referrer=appbadge&mode=full" target="_blank"  rel="noopener noreferrer">
	<img src="https://get.microsoft.com/images/zh-cn%20dark.svg" width="200"/>
</a>

也可在终端通过 `winget` 一键安装：

```powershell
winget install 9NH9L9SBQFQG
```

### 方式二：从 GitHub Releases 下载

适用于无微软商店环境或需要便携版的用户，从 [Releases](https://github.com/TsubasaKotori/MarukoToolbox-Modern/releases) 选择一种形式获取最新版本：

| 形式 | 文件 | 说明 |
| --- | --- | --- |
| **安装版** | `MarukoToolbox-Setup-<版本>-win-x64.exe` | Inno Setup 安装向导，按用户安装（无需管理员），带开始菜单 / 桌面快捷方式与卸载。 |
| **开箱即用压缩包** | `MarukoToolbox-<版本>-win-x64-portable.zip` | 解压到任意目录后运行 `MarukoToolbox.exe`，不写注册表。 |

以上两个文件的 SHA-256 校验值随附在对应版本的 GitHub Release 发布页（更新日志的「SHA-256」小节）中，不单独上传校验文件。

> **SmartScreen 提示**：GitHub 发布的安装版 exe 与开箱即用压缩包没有代码签名，首次运行时 Windows 可能弹出「Windows 已保护你的电脑」的 SmartScreen 提示。这不是程序出错，点击「更多信息 → 仍要运行」即可；不放心可先按对应版本发行说明中的 SHA-256 校验值核对文件。建议优先使用上面的 Microsoft Store 版本（官方签名、自动更新）。
> 
- **系统要求**：Windows 10 1809（版本 17763）及以上，或 Windows 11 x64。
- **运行环境**：安装版与压缩包均已自包含 .NET 10 运行时与 Windows App SDK（WinUI 3），无需单独安装 .NET Runtime 或 Windows App Runtime。
- **FFmpeg（默认核心）**：`ffmpeg.exe` 与 `ffprobe.exe` 可从系统 `PATH` 自动识别、手动指定路径，或在「设置 → 组件中心」一键下载到用户数据目录（可选 gyan.dev、BtbN 发布源或自定义镜像）。首次启动未检测到 FFmpeg 时，主窗口会弹出引导栏。
- **可选组件**：HandBrakeCLI（可选 HandBrake 引擎）、MKVToolNix（`mkvmerge.exe` / `mkvextract.exe`）、`MediaInfo.dll`、mpv / ffplay 等，同样在「设置 → 组件中心」管理：未安装时「下载」、已安装时「重新安装」，集成下载的副本可在每行「⋯」菜单中「删除」。

更多功能说明见 [使用说明.md](使用说明.md)。

> **版本状态**：当前为 **0.x 早期公开预览**，版本号使用 `0.x.y`（标签 `v0.x.y`）；0.1.0 已上架 Microsoft Store，GitHub Release 不再强制标记为 **pre-release**；详见 [版本与发布策略](docs/版本与发布.md)。

## 主要特性

### 现代 Windows 原生体验

- **WinUI 3 原生桌面应用**：Windows App SDK 2.6.5、.NET 10、x64；Mica 材质、PerMonitorV2 高 DPI、原生 `ThemeResource` 浅色/深色实时热切换（不丢失表单与批量队列）、中英双语。
- **任务队列**：按需弹出的独立任务窗口（空闲不占主界面空间），同时驱动 Windows 任务栏进度条；单任务精简视图与多任务队列视图自适应；支持并发控制、暂停/继续、取消/重试、彩色流式日志与完成后动作。
- **系统托盘与关闭行为**：点击主窗口右上角关闭按钮时可选择「最小化到托盘」或「直接退出」，支持勾选「不再提示」记忆选择，并可在「设置 → 常规与外观」随时修改；托盘图标右键提供「显示主界面」「显示任务列表」「退出软件」。默认单实例运行（重复启动会自动唤醒已有窗口或托盘后台窗口）；如需多开，在命令行末尾加上 `--multi`（例如 `MarukoToolbox.exe --multi`）。
- **窄窗自适应与原生过渡**：卡片表单行在窄窗口按「标签 + 控件」整组换行；卡片入场与重排使用 WinUI 原生主题过渡；清空按钮统一放在卡片标题栏。

### FFmpeg 主核心 + 可选 HandBrakeCLI

- 所有页面默认运行在进程隔离的 **FFmpeg / FFprobe** 核心上，并通过 `-progress pipe:1` 获取精确进度、帧率、倍率、真实剩余时间与预估体积。
- 后台非阻塞真机探活本机可用硬件编码器：**NVIDIA NVENC（含 10bit / AV1）、Intel QSV、AMD AMF**，以及软件 **x264 / x265 / SVT-AV1 / VP9**。
- 可选 **HandBrake 引擎**：在「设置 → 组件中心」按需下载官方 `HandBrakeCLI.exe`（独立进程执行），在视频页把「压制引擎」切换为 HandBrake 即可使用。硬件编码器始终走 FFmpeg 隔离进程。

### 九个页面

| 页面 | 能力 |
| --- | --- |
| **视频** | 内置/自定义压制方案、码率控制（CRF / 平均码率 / 2Pass / 目标大小 MB）、分辨率与帧率、多音轨与字幕、HDR→SDR 色调映射、去交错、黑边自动检测、实时 FFmpeg 命令预览、批量队列。 |
| **音频** | AAC / Opus / MP3 / FLAC / ALAC / WAV 自动匹配正确扩展名、EBU R128 响度标准化、采样率与声道设置、同编码无损拼接与混格式自动转码拼接。 |
| **常用** | 一图流（时长上限与等比适配）、可视化快速截取（无损 / 帧精确双模式）、0 秒无损元数据旋转、高画质 GIF / WebP 动图。 |
| **封装** | 多轨混流工作台（多音轨 / 多字幕 / 字体附件，语言、标题、延迟、默认轨，MKVToolNix 增强）+ 批量无损换封装。 |
| **抽取** | 自动探测视频 / 音频 / 字幕 / 字体附件 / 章节轨道，勾选一键无损直出。 |
| **滤镜 / 脚本** | 零依赖可视化 FFmpeg 滤镜工坊（调色、缩放、裁剪、黑边、去交错、降噪、去色带、锐化、水印、硬字幕，带单帧对比预览，可一键发送到视频页）；也可生成 VapourSynth (`.vpy`) / AviSynth+ (`.avs`) 脚本。 |
| **MediaInfo** | 规格徽章、HDR 检测、可选原生 `MediaInfo.dll` 报告、纯文本 / Markdown 导出，一键发送到视频 / 抽取 / 截取页。 |
| **设置** | 「设置卡」界面（并发 / 优先级 / 线程 / 附加 FFmpeg 参数等），内嵌**组件中心**：FFmpeg、MKVToolNix、MediaInfo、HandBrakeCLI（可选）与播放器的检测状态、路径指定、集成下载与官方下载站 / 镜像链接。 |
| **帮助** | 使用引导、实测硬件能力报告、完整致谢。 |

## 构建、测试与自检

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)：

```powershell
dotnet restore .\MarukoToolbox.csproj -p:Platform=x64
dotnet run --project .\tests\MarukoToolbox.Tests\MarukoToolbox.Tests.csproj -c Release
dotnet build .\MarukoToolbox.csproj -c Release -p:Platform=x64
dotnet publish .\MarukoToolbox.csproj -c Release -p:Platform=x64 -o dist
```

`Directory.Build.targets` 会通过 `Microsoft.Windows.SDK.BuildTools` 中的 `makepri.exe` 与 `scripts/make-pri.ps1` 生成 `resources.pri`。项目采用模块化 `Microsoft.WindowsAppSDK.WinUI`（自包含，不引入 ML / AI / Search / Widgets / DWriteCore 等未用组件）；本地重新发布前建议清空旧 `dist/` 目录，避免残留历史版本文件。发布输出在 `dist/`（随附 `README.md`、`使用说明.md`、`CREDITS.md` 与 `LICENSE`），不包含任何第三方组件二进制。

### 端到端自检

在已安装并可用 ffmpeg / ffprobe 的机器上：

```powershell
.\dist\MarukoToolbox.exe --selftest
```

自检会用 lavfi 生成测试源，端到端覆盖 FFmpeg 视频压制（CRF + 帧数、平均码率 + 分数帧率、目标大小 2Pass、字幕烧录）、无音频 MKV 字幕封装、音频（AAC / Opus 响度标准化 / MP3）、轨道抽取、一图流（时长与适配）、无损/重编码截取、无损/重编码旋转、GIF/WebP 动图、零依赖滤镜工坊，以及可选的 HandBrakeCLI 引擎自检（仅在已下载 / 配置 HandBrakeCLI 时执行）。日志写入数据目录 `selftest/selftest.log`，全部通过时退出码为 0。

## 目录结构

```text
MarukoToolbox-Modern/
├─ App.xaml(.cs)       应用入口、主题资源与全局样式、命令行入口（含 --selftest / --jobtest 等）
├─ MainWindow.xaml(.cs) 主窗口、导航与任务栏进度条
├─ TaskQueueWindow.cs  按需弹出的独立压制 / 队列窗口
├─ Pages/              九个页面（视频 / 音频 / 常用 / 封装 / 抽取 / 滤镜·脚本 / MediaInfo / 设置+组件中心 / 帮助）
├─ Core/               共享核心：状态、任务队列、FFmpeg 命令与运行器、编码器、预设、组件下载器、UI 构建器、自适应布局等
├─ Assets/             应用图标
├─ tests/MarukoToolbox.Tests/  纯 .NET 单元测试
├─ docs/               架构与内存规范、版本与发布、已知问题、协作与安全等文档
├─ .github/            CI、依赖更新、CODEOWNERS 与 PR 模板
├─ scripts/            make-pri.ps1、trim-publish.ps1
└─ dist/               本地发布输出（未入库）
```

## 已知限制

- 「设置 → 组件中心」的集成下载（FFmpeg、MKVToolNix、MediaInfo、HandBrakeCLI）需要可访问外部发布源 / 镜像的网络连接；离线环境请手动从下载站获取，然后在组件中心指定路径或加入 `PATH`。
- VapourSynth (`.vpy`) 与 AviSynth+ (`.avs`) 脚本模式用于生成和导出脚本；压制 `.avs` 需系统已安装 AviSynth+，而默认的 **FFmpeg 滤镜链**模式零依赖、开箱即用。
- 暂未提供「后黑」与旧式独立外部工具集成；MKV 抽取与封装可通过轨道可视化界面直接完成，并在检测到 MKVToolNix 时自动增强。
- 详细问题跟踪见 [已知问题](docs/已知问题.md)。

## 版本与发布策略

当前处于 **0.x 早期预览** 阶段：版本号 `0.x.y`、标签 `v0.x.y`；0.1.0 已上架 Microsoft Store，GitHub Release 不再强制标记为 **pre-release**；不提前宣布 1.0，不对 0.x 之间的设置/参数/内部接口做兼容承诺。完整约定见 [docs/版本与发布.md](docs/版本与发布.md)。

## 贡献与协作

欢迎提交 Issue 和 Pull Request。开始之前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)、[AGENTS.md](AGENTS.md) 与 [架构与内存规范](docs/架构与内存规范.md)。主分支保护、Actions 策略与安全报告约定见 [协作与安全规范](docs/协作与安全.md) 与 [SECURITY.md](SECURITY.md)。

## 许可与致谢

本项目按 **GPLv3** 分发，详见 [LICENSE](LICENSE)。完整致谢（小丸工具箱原版作者、FFmpeg、HandBrake 等上游项目）见 [CREDITS.md](CREDITS.md)。
