# AGENTS.md — 给编码代理的仓库约定

本文件适用于仓库根目录及所有子目录。它同样适用于人类协作者的代码审查。目标：在公开、多人协作的 WinUI 3 项目中保留清晰的架构边界与许可信息，不把本机调试痕迹带进版本库。

## 先阅读

1. [README.md](README.md)：运行、构建、目录结构与已知限制。
2. [docs/架构与内存规范.md](docs/架构与内存规范.md)：资源分层、进程隔离、UI 线程、懒加载、列表虚拟化与 review checklist。
3. [docs/架构体检报告.md](docs/架构体检报告.md)：2026-11-18 的历史体检记录。行号、内存数值和待办是当时快照，不要当作当前实测结论。
4. [CREDITS.md](CREDITS.md) 与 [LICENSE](LICENSE)：原版致谢、第三方来源与 GPLv2 义务。
5. [docs/版本与发布.md](docs/版本与发布.md)：0.x 早期预览的版本规则、pre-release 标记与稳定版条件。
6. [docs/协作与安全.md](docs/协作与安全.md) 与 [SECURITY.md](SECURITY.md)：分支保护、协作者权限、Actions、漏洞私密报告与凭据处理。

## 项目边界

- 技术基线：x64 WinUI 3 桌面应用，`.NET 10`（`net10.0-windows10.0.19041.0`，最低 10.0.17763.0），Windows App SDK **2.6.5**（self-contained）。页面采用 C# code-behind 构建 UI，不是 MVVM 架构。
- 入口与窗口：`App.xaml(.cs)`、`MainWindow.xaml(.cs)`；页面在 `Pages/`；共享逻辑在 `Core/`。
- **视频软件编码**：内置 HandBrake 1.11.2 的 `hb.dll`，在进程内通过 `hb.dll` 与 `HandBrake.Interop` 编码。
- **NVENC、libhb 失败后的回退、非视频页**：走外部 ffmpeg / ffprobe。`Core/Jobs.cs` 的 `RunHandBrakeAsync` 和 `FfmpegEncoderFor` 是当前路由的准确来源；README、使用说明或旧体检报告若与代码不一致，以实际代码为准并同步修正文档。
- `HandBrake.Interop/` 是随仓库携带的上游 C# interop 源码，`tools/handbrake/hb.dll` 是原样携带的 GPLv2 原生库。**除有明确上游依据的修复外，不要顺手重排、重格式化或大改这个目录**；改动第三方文件时保留原版权/许可证头，并更新致谢或说明。

## 架构红线

### libhb 与进程隔离

- 不要在其他文件新增对 libhb 的直接 P/Invoke。原生编码必须经过 `Core/HbCore.cs` 的封装；调用统一走 `HbCore.Gate` 串行化，一次只跑一个编码，取消调用 `hb.StopEncode()`，释放前保留收尾等待时间（当前约 400ms）。
- 原生初始化必须可失败，出错要给出可读提示，不允许拖垮 UI 进程。
- **硬件编码器不要走 libhb。** 当前界面中的 NVENC 项由 `HbCatalog` 标记为 `Hardware`，在 `RunHandBrakeAsync` 中强制走 ffmpeg 分支；历史上驱动拒绝会话会令进程 0xC0000005。新增硬件编码器要同时核对 `FfmpegEncoderFor`、ffmpeg 命令构建与 UI 提示，不能只添加下拉项。
- ffmpeg、ffprobe、外部播放器必须通过 `Process.Start` 独立运行，走 `Core/Runner.cs`；不要把 ffmpeg 改成进程内调用。
- 不要把 `--jobtest`、`--hbtest`、`--selftest` 等诊断入口当作正式 UI 删除；它们用于验证管线。若调整路由或引擎，请保留可验证的入口并更新文档。

### UI 线程与生命周期

- `Job.RunAsync` 的任务主体在线程池执行，**禁止**在其中读写 `ComboBox.SelectedItem`、`CheckBox.IsChecked`、`TextBlock.Text` 等 UI 对象。先由 UI 线程构造 `HbSpec` / 不可变快照，再进入后台任务；必须回 UI 线程时使用 `DispatcherQueue.TryEnqueue`。
- 进度、日志、标题只通过 `JobContext` 回传。长任务内部的异步逻辑返回 `Task`，`async void` 仅用于 UI 事件入口；异常要捕获并通过 `Ui.ShowDialog` 等可读方式提示。
- 新增或修改的事件订阅需在页面/窗口销毁时可解除，或明确说明是进程级生命周期。避免在每次重置 UI 时重复挂接处理器。

### 资源、内存与数据对象

- 全局主题资源只在 `App.xaml` 与 `Core/Ui.cs` 定义，页面不得新建 `ResourceDictionary`；不要写死文字/背景颜色（一次性装饰除外），不要跨主题缓存 Brush 引用。
- `x:Name` 只在代码引用时添加。不要新增导致长列表一次性实例化的 `ScrollViewer + StackPanel`；条数随用户输入增长时使用 `ListView` / `ItemsRepeater` 虚拟化，参照 `VideoPage` 的批量列表。
- 任务/配置对象保持可序列化 POCO 或一次性快照，不持有 `FrameworkElement`、`Brush`、`BitmapImage`；大文件、日志、图片不要在构造函数中读入。日志列表要有上限（当前 300 行 / 单行 8000 字符），完整内容只写日志文件。
- 若在启动路径新增工作，遵循规范中的懒加载原则：避免新增长期同步阻塞首屏的操作；不要把新增的大库直接加载进 UI 进程。

## 构建、测试与仓库卫生

- 构建命令见 [README.md](README.md)。首次还原需访问 NuGet；不要为了“修构建”把个人机器上的绝对路径、旧包缓存或环境变量命令提交到项目。
- 修改工作流时保持最小权限：默认 `GITHUB_TOKEN` 只读，checkout 不保留凭据，Action 使用完整 commit SHA，不改回浮动标签。Actions 策略仅允许 GitHub 创建的 Action（或其他经仓库所有者显式允许的可信来源）；新增 Action 或升级 SHA 必须走 PR、审核与 CI。不要绕过主分支的 `windows-x64` 必需检查；规则集 bypass 仅用于人类共同维护者的应急操作，不改变代理的 PR 与 CI 纪律。
- `MarukoToolbox.csproj` 与 `Directory.Build.targets` 当前绑定了 **Windows SDK BuildTools 10.0.28000.2957** 的 `makepri.exe` 路径。升级该包时两处要一起改并在无 Visual Studio 随附 SDK 的机器上验证 PRI 生成与发布输出。
- `hb.dll` 是唯一有意提交的大二进制（约 76MB，低于 GitHub 单文件 100MB 限制），来源于 HandBrake 上游；不要把它移到 Git LFS 或删除。`tools/handbrake/HandBrakeCLI.exe`、`HandBrakeCLI-*.zip` 及 `doc/` 之外的额外发行文件是本地调试遗留，已加入 `.gitignore`，**不要追踪**。
- 不提交 `bin/`、`obj/`、`dist/`、`publish/`、`.dotnet/`、`.nuget-packages/`、`.vs/`、`*.log`、`*.user` 或任何临时截图/输出。不要把用户媒体、NVIDIA/显卡录屏目录等私人路径放进源码或文档。
- 诊断钩子必须使用 `App.DataDir`、临时目录或用户显式选择的输出；**禁止**写 `C:\Windows\System32`、固定用户名目录、`D:\...` 个人工具路径或带有私人文件名的硬编码。失败场景测试（如 `--jobfail`）可用 `DataDir` 下故意缺失的路径触发。
- 提交前检查差异：不要公开令牌、配置文件、日志或个人数据；不要提交编辑器/代理生成的临时文件。不要删除原版致谢、第三方许可证或 GPLv2 声明。
- 除非使用者明确要求，不要自行 `git commit`、`git push`、创建/修改远程仓库或添加协作者。提交/推送前先看 `git status` 与 `git diff`。

## 文档与许可同步

- 功能、构建步骤、已知限制、依赖或路由变化会影响 [README.md](README.md)、[使用说明.md](使用说明.md)、`docs/`、[CREDITS.md](CREDITS.md) 或本文件；同一次改动内同步更新，不要只写代码。
- 发布相关改动遵守 [版本与发布策略](docs/版本与发布.md)：未达到稳定条件前，版本号保持 `0.x.y`，GitHub Release 必须标记为 pre-release，不要设为 Latest，也不要提前发布 `1.0`。
- 只在确实使用了第三方代码/二进制/素材时添加归属；记录来源链接、版本、许可证，并确认它与 GPLv2 的兼容性。新增依赖前优先问“能否复用现有实现”，避免无谓扩大包体和攻击面。
- 原版致谢是仓库的固定组成部分：`小丸工具箱原版作者 Maruko（小丸）与 LuneSeeker（月儿）、free077go（小⑦）`。修改 README / CREDITS 时不要移除或削弱原版致谢，也不要暗示本项目获得原版官方背书。
- 代码与文档冲突时，先读实现（尤其 `Core/Jobs.cs`、`Core/HbCore.cs`、`Pages/`），再修正文档。无法通过净构建或自检时，在 PR 描述里如实写明原因和未验证项，不要隐瞒或宣称“全部通过”。

## 完成定义（Definition of Done）

1. 改动符合上述架构红线，未扩大 UI 线程风险、未新增不受控长列表、未引入不必要的第三方二进制。
2. `git diff --check` / 编译通过（环境受限时说明具体失败原因）；相关功能手动检查或 `--selftest` 结果记录在 PR 中。
3. 文档、许可和致谢随行为同步更新，无个人路径、日志、敏感信息或生成物进入待提交差异。
