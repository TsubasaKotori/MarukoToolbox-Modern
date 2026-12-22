# 小丸工具箱 Modern · WinUI 3 重制版

> **先向原版和开源社区致敬。** 衷心感谢 [小丸工具箱](https://maruko.appinn.me/) 的原作者 **Maruko（小丸）**、开发者 **LuneSeeker（月儿）** 与 **free077go（小⑦）**，以及所有为原版和开源音视频生态作出贡献的人。没有原版打下的基础和带来的灵感，就没有这个重制版。
>
> 本项目是独立的社区重制作品，不是小丸工具箱官方项目，也不代表原作者或原开发团队。原版名称、软件及相关权益归其权利人所有。完整致谢与第三方许可见 [CREDITS.md](CREDITS.md)。

一个面向 Windows 的 **WinUI 3 重制版**：保留老版经典的九个标签页与常用工作流，用现代界面和新的任务管线重新实现。项目仍在持续完善，当前状态和限制见下方「已知限制」。

## 主要特性

- **WinUI 3 桌面界面**：Windows App SDK 2.6.5、.NET 10、x64；PerMonitorV2 高 DPI、浅色/深色主题、独立任务进度窗口与日志。
- **视频**：内置 HandBrake 1.11.2 的 `hb.dll`，软件编码走进程内 libhb（x264 / x265 / SVT-AV1 / VP9，质量 RF、平均码率、2Pass、字幕、批量）。为隔离显卡驱动风险，NVENC 硬件编码及 libhb 失败后的回退走 ffmpeg 分支。
- **音频、封装、抽取、AVS、一图流、MediaInfo**：由 ffmpeg / ffprobe 完成。ffmpeg 不随仓库分发，需要在设置中指定路径或加入 `PATH`。
- **可重复的启动检查**：内置 `--selftest` 自检，可串联验证 ffmpeg 与 libhb 管线。

> **开发状态**：核心功能与界面已经成形，但尚未完成全量回归；静态审查发现的问题记录在 [已知问题](docs/已知问题.md)，欢迎按优先级认领。

## 目录结构

```text
.
├─ App.xaml / App.xaml.cs          应用入口、主题、诊断与自检
├─ MainWindow.xaml(.cs)            主窗口、导航与主题切换
├─ Assets/                         图标与界面素材
├─ Pages/                          九个页面（Video / Audio / Common / Mux / Extract / Avs / MediaInfo / Settings / Help）
├─ Core/                           参数构建、任务与进度、日志、工具探测、设置、libhb 封装
├─ HandBrake.Interop/              HandBrake 上游 C# interop 源码
├─ tools/handbrake/                进程内编码所需的 hb.dll 与上游许可证文档
├─ scripts/                        PRI 生成、发布裁剪与开发截图辅助脚本
├─ docs/                           架构与内存规范、历史体检记录、已知问题、版本与发布策略、协作与安全
├─ .github/                        PR 模板、CODEOWNERS、Dependabot 与 Windows 构建 CI
├─ AGENTS.md                       给编码代理的仓库约定与架构红线
├─ CONTRIBUTING.md                 参与开发、提交 Issue / PR 的流程
├─ SECURITY.md                     私密漏洞报告与凭据泄露处理说明
├─ CREDITS.md                      原版致谢、第三方组件与许可证说明
├─ 使用说明.md                     面向使用者的功能说明
├─ Directory.Build.targets         无 Visual Studio 工作负载时的 PRI 构建流程
├─ MarukoToolbox.csproj            WinUI 3 项目配置
└─ LICENSE                         GPLv2 全文
```

## 环境要求

- Windows 10 1809 及以上或 Windows 11，x64。
- [.NET 10 SDK](https://dotnet.microsoft.com/download) 用于构建；运行发布版需要 .NET 10 Desktop Runtime。
- 首次还原 NuGet 包时需要访问 NuGet 源。构建工具由 NuGet 提供，无需安装 Visual Studio 工作负载。
- 可选：[FFmpeg](https://ffmpeg.org/) 的 `ffmpeg.exe` 与 `ffprobe.exe`（用于音频/封装/抽取等页面、NVENC 和自检）。把路径填入「设置」或让它们在 `PATH` 中即可。

## 构建与发布

```powershell
dotnet restore .\MarukoToolbox.csproj -p:Platform=x64
dotnet build .\MarukoToolbox.csproj -c Release -p:Platform=x64
dotnet publish .\MarukoToolbox.csproj -c Release -p:Platform=x64 -o dist
```

`Directory.Build.targets` 会通过 `Microsoft.Windows.SDK.BuildTools` 中的 `makepri.exe` 和 `scripts/make-pri.ps1` 重新生成 `resources.pri`；修改 XAML 或增删页面后重新构建即可。发布输出在 `dist/`，至少应保留可执行文件同目录下的 `hb.dll`、`HandBrake.Interop.dll`、`resources.pri` 及 Windows App Runtime 文件；`LICENSE`、`CREDITS.md` 和 `licenses/HandBrake/` 下的上游许可说明也会一并发布。`bin/`、`obj/`、`dist/` 不进入版本库。

运行 `dist\MarukoToolbox.exe` 时请使用普通桌面会话（直接双击或普通终端）；受限沙箱可能阻止程序写入输出文件。

## 版本与发布策略

当前发布处于 **0.x 早期公开预览** 阶段：版本号使用 `0.x.y`（标签 `v0.x.y`），所有 GitHub Release 都标记为 **pre-release**，不设为 Latest。只有核心功能完整、已知的 P1 问题解决并通过全量回归与干净环境构建验证后，才由维护者发布稳定版并设为 Latest。完整约定见 [版本与发布策略](docs/版本与发布.md)。

## 自检

在已安装并可用 ffmpeg / ffprobe 的机器上：

```powershell
dotnet publish .\MarukoToolbox.csproj -c Release -p:Platform=x64 -o dist
.\dist\MarukoToolbox.exe --selftest
```

自检会用 lavfi 生成测试源，覆盖 ffmpeg 压制、音频、封装、抽取、截取、旋转、转换、一图流、字幕烧录，以及 libhb 扫描和编码，共 16 步。结果写入 `%TEMP%\MarukoToolbox\selftest\selftest.log`，全部通过时退出码为 0。仅验证视频功能也需要 ffmpeg，因为自检的前半段使用 ffmpeg。

## 贡献与协作

欢迎提交 Issue 和 Pull Request。开始之前请阅读 [CONTRIBUTING.md](CONTRIBUTING.md)、[AGENTS.md](AGENTS.md) 和 [架构与内存规范](docs/架构与内存规范.md)。仓库所有者与共同维护者 `@bisshadow` 均被列入 `main` 规则集的 bypass 名单，拥有相同的代码维护与规则绕过能力；两位维护者仍约定走分支、PR 和 CI，平台不会强制执行二人互审。个人账户仓库只有 owner 与 collaborator 两级，设置、Secrets 和 Actions 策略等仍仅所有者可改。没有绕过权限的贡献者合入 `main` 须至少 1 个批准、通过 `windows-x64` 检查、解决评审对话并保持线性历史，禁止删除或强推。GitHub Actions 只允许 GitHub 创建的 Action（或其他经所有者显式允许的来源），并固定到完整提交 SHA；详细边界见 [协作与安全规范](docs/协作与安全.md)。不要在 Issue、日志或提交中附带个人录屏、绝对路径、令牌等敏感信息；漏洞请按 [SECURITY.md](SECURITY.md) 私下报告。

## 许可与致谢

由于进程内链接 HandBrake 的 `hb.dll`（GPLv2），本项目整体按 **GPLv2** 分发，详见 [LICENSE](LICENSE)。`hb.dll` 随附于 `tools/handbrake/`，来源为 HandBrake 官方 1.11.2 Windows 发行包；`HandBrake.Interop` 来自 HandBrake 1.11.2 源码的 `win/CS/HandBrake.Interop`。小丸工具箱原版作者与开发团队、HandBrake、FFmpeg 及其他依赖的致谢见 [CREDITS.md](CREDITS.md)。

## 已知限制

- 「启动画面」「托盘模式」以及设置中的 x264 优先级、自定义参数、退出时清理临时文件等选项目前只是界面占位，尚未接入实际行为；界面语言（简体中文 / English）和浅色 / 深色主题已可切换。详见 [已知问题](docs/已知问题.md)。
- AVS 页面生成 AviSynth 脚本；未安装 AviSynth 时只能保存脚本，不能预览或压制。
- 老版的「后黑」「集成 gMKVExtractGUI」未移植。
- 视频页当前按第一路音轨 / 第一路字幕处理，多音轨选择、章节、裁剪（crop）尚未暴露到界面。
- NVENC、libhb 异常后的 ffmpeg 回退以及自检需要可用的 ffmpeg；未安装 ffmpeg 时软件编码仍可使用内置 libhb。
- 「架构体检报告」中的内存数字是 2026-11-18 的特定构建观测值，不是跨机器或跨版本的性能承诺。
