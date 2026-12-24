# 致谢与第三方许可

## 小丸工具箱原版

**特别感谢开源项目小丸工具箱及其社区。** 本项目的页面布局、功能范围与使用体验都深受原版启发。

- **原作者：Maruko（小丸）**，微博 [@小丸酱](https://weibo.com/xiaowan3)。
- **原版团队成员**：[LuneSeeker（月儿）](https://maruko.appinn.me/developer.html) 与 [free077go（小⑦）](https://maruko.appinn.me/developer.html)；官方开发者页还将该软件署名为 Lune & Maruko & free077go。
- **原版官网**：[maruko.appinn.me](https://maruko.appinn.me/)；[开发者页](https://maruko.appinn.me/developer.html)；[TUTORIAL](https://maruko.appinn.me/tutorial.html)。
- **原版社区源码镜像**：[wzxjohn/marukotoolbox](https://github.com/wzxjohn/marukotoolbox)（镜像的 LICENSE 为 Apache-2.0）。
- 原版官网还感谢了参数与工具贡献者 zj262144、06_taro、小⑦、老猫及所有帮助过原版的人。

小丸工具箱原版名称、软件、文档与素材的相关权利属于原作者及贡献者。本项目是社区独立的 WinUI 3 重制版，不是原版官方项目，也不代表原版作者或团队；本仓库不包含原版程序源码。若您认为署名或致谢有不准确之处，请通过 Issue 告诉我们，我们会及时修正。

## 本项目的开发者

- **TsubasaKotori** —— 项目发起人、主要开发者：[GitHub @TsubasaKotori](https://github.com/TsubasaKotori)
- **bisshadow** —— 共同维护者、开发者：[GitHub @bisshadow](https://github.com/bisshadow)

两位开发者共同负责小丸工具箱 Modern 的代码、界面与文档维护。

## 随仓库分发或对接的第三方组件

### FFmpeg 与 FFprobe（唯一主核心，外部独立进程）

本项目全部音视频转码、硬件编码（NVENC / QSV / AMF）、滤镜工坊、封装、抽取、一图流、切片、旋转、动图与媒体信息探测均通过外部独立进程调用 [FFmpeg](https://ffmpeg.org/) 的 `ffmpeg.exe` 与 `ffprobe.exe`。本仓库**不包含** FFmpeg 二进制文件；使用者可自行配置路径、使用系统 `PATH`，或通过应用内组件中心的集成下载 / 官方下载站链接，从公开渠道按需下载到本机用户目录：

- [Gyan.dev FFmpeg Builds](https://www.gyan.dev/ffmpeg/builds/)：Windows 官方推荐发行版（应用内默认发布源，下载 `ffmpeg-release-essentials.zip`）。
- [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds)（GitHub Releases）：可选的跨平台构建源，应用内可通过 GitHub API 获取最新发布包。
- 自定义镜像：用户可在组件中心填写任意 HTTPS 镜像地址，直接指向同样结构的 FFmpeg 压缩包。

FFmpeg 的许可证取决于所下载的具体构建配置（LGPL / GPL），请以其随附文档为准。

> 此前随仓库携带的 HandBrake 进程内引擎（`HandBrake.Interop/`、`tools/handbrake/hb.dll`）已移除，程序不再包含、加载或链接 `libhb`。可选的 HandBrake 引擎现在仅在用户需要时，由组件中心从 HandBrake 官方 GitHub Releases 按需下载 `HandBrakeCLI.exe` 并以独立进程运行；该可执行文件不随本仓库或发布包分发，其许可证（GPLv2-or-later）与源码（<https://github.com/HandBrake/HandBrake>）由 HandBrake 项目提供。

### 可选增强外部工具（不随仓库分发）

- **MKVToolNix**（[mkvtoolnix.download](https://mkvtoolnix.download/)，GPLv2）：检测到本地安装 `mkvmerge.exe` 时，封装页可优先使用其进行 MKV 多轨混流；组件中心支持从官方发布地址（`https://mkvtoolnix.download/windows/releases/`，64 位便携版 7z 包）下载并解压到用户数据目录，同时提供官方下载站链接。
- **HandBrakeCLI**（[handbrake.fr](https://handbrake.fr/) / [GitHub](https://github.com/HandBrake/HandBrake)，GPLv2-or-later）：可选 HandBrake 引擎，组件中心从官方 GitHub Releases 下载最新 Windows x64 `HandBrakeCLI-<版本>-win-x86_64.zip` 并解压到用户数据目录；下载后在视频页把「压制引擎」切换为 HandBrake 即可以独立进程使用，不加载 `libhb`。
- **MediaInfoLib**（[mediaarea.net](https://mediaarea.net/en/MediaInfo)，BSD-2-Clause）：检测到本地提供 `MediaInfo.dll` 时，MediaInfo 页可按需动态加载以展示完整原生报告；组件中心支持从官方发布地址（`https://mediaarea.net/download/binary/libmediainfo0/`，Windows x64 WithoutInstaller 压缩包）下载 `MediaInfo.dll` 到用户数据目录，同时提供官方下载站链接。
- **AviSynth+ / VapourSynth**：滤镜/脚本页除默认的零依赖 FFmpeg 滤镜链外，可生成 `.vpy` 与 `.avs` 脚本供外部环境使用。

### Microsoft 平台与 NuGet 包

项目基于 [.NET](https://dotnet.microsoft.com/) 与 [Windows App SDK](https://github.com/microsoft/WindowsAppSDK)。其余 NuGet 依赖（包括 Windows SDK BuildTools）在还原后位于各自的 NuGet 包中，适用其自身许可证；本仓库不复制这些二进制包。

## 本仓库的许可

本项目按 **GPLv3** 分发，完整条款见根目录 [LICENSE](LICENSE)。项目不再包含或链接 `hb.dll`；运行时可选的 HandBrakeCLI 以及 FFmpeg、MKVToolNix、MediaInfoLib 等第三方组件仍适用其各自许可证，本项目的分发不改变原作者对其作品享有的权利。有关许可证或再分发的问题，请先核对上游许可证并在 Issue 中说明。
