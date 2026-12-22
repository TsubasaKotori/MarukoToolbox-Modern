# 致谢与第三方许可

## 小丸工具箱原版

**特别感谢开源项目小丸工具箱及其社区。** 本项目的页面布局、功能范围与使用体验都深受原版启发。

- **原作者：Maruko（小丸）**，微博 [@小丸酱](https://weibo.com/xiaowan3)。
- **原版团队成员**：[LuneSeeker（月儿）](https://maruko.appinn.me/developer.html) 与 [free077go（小⑦）](https://maruko.appinn.me/developer.html)；官方开发者页还将该软件署名为 Lune & Maruko & free077go。
- **原版官网**：[maruko.appinn.me](https://maruko.appinn.me/)；[开发者页](https://maruko.appinn.me/developer.html)；[TUTORIAL](https://maruko.appinn.me/tutorial.html)。
- **原版社区源码镜像**：[wzxjohn/marukotoolbox](https://github.com/wzxjohn/marukotoolbox)（镜像的 LICENSE 为 Apache-2.0）。
- 原版官网还感谢了参数与工具贡献者 zj262144、06_taro、小⑦、老猫及所有帮助过原版的人。

小丸工具箱原版名称、软件、文档与素材的相关权利属于原作者及贡献者。本项目是社区独立的 WinUI 3 重制版，不是原版官方项目，也不代表原版作者或团队；本仓库不包含原版程序源码。若您认为署名或致谢有不准确之处，请通过 Issue 告诉我们，我们会及时修正。

## 随仓库分发或链接的组件

### HandBrake 1.11.2

视频页使用 HandBrake 的进程内库 `libhb`，这是本项目最重要的第三方组件。

- 项目主页：[HandBrake](https://handbrake.fr/)；源码：[HandBrake/HandBrake](https://github.com/HandBrake/HandBrake)。
- `tools/handbrake/hb.dll`：HandBrake 1.11.2 官方 Windows 发行包中的 `libhb`。随附的 [HandBrake 许可证说明](tools/handbrake/doc/LICENSE)、[GPLv2 全文](tools/handbrake/doc/COPYING)、[AUTHORS](tools/handbrake/doc/AUTHORS.markdown)、[NEWS](tools/handbrake/doc/NEWS.markdown) 与 [THANKS](tools/handbrake/doc/THANKS.markdown) 来自同一发行包。
- `HandBrake.Interop/`：HandBrake 1.11.2 源码中的 `win/CS/HandBrake.Interop` C# 互操作层。各源文件保留自己的版权与许可证声明；该目录及 `hb.dll` 应按 HandBrake 上游的许可证使用和再分发。
- HandBrake 的发行版整体按 GPLv2 许可；部分文件采用 GPLv2+、LGPLv2.1+ 或 BSD/MIT/X11 风格许可，具体以上游文件头及 `tools/handbrake/doc/LICENSE` 为准。

### FFmpeg 与 FFprobe

音频、封装、抽取、AVS、一图流、MediaInfo、NVENC 视频分支及自检依赖使用者自行安装的 [FFmpeg](https://ffmpeg.org/) 工具。本仓库**不包含** ffmpeg / ffprobe 可执行文件。请在「设置」中指定路径或将其加入 `PATH`。FFmpeg 的许可证取决于具体构建配置，请以其随附文档为准。

### AviSynth

AVS 页面生成 `.avs` 脚本；预览和压制需要系统安装 [AviSynth](https://avisynth.nl/)。AviSynth 不随本仓库分发。

### Microsoft 平台与 NuGet 包

项目基于 [.NET](https://dotnet.microsoft.com/) 与 [Windows App SDK](https://github.com/microsoft/WindowsAppSDK)。其余 NuGet 依赖（包括 Windows SDK BuildTools）在还原后位于各自的 NuGet 包中，适用其自身许可证；本仓库不复制这些二进制包。

## 本仓库的许可

由于程序在进程内链接 GPLv2 的 `hb.dll`，本项目整体按 **GPLv2** 分发，完整条款见根目录 [LICENSE](LICENSE)。第三方组件仍适用其各自许可证；本项目的分发不改变原作者对其作品享有的权利。有关许可证或再分发的问题，请先核对上游许可证并在 Issue 中说明。
