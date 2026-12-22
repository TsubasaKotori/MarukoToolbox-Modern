# HandBrake 运行时文件

视频页在进程内使用 HandBrake 1.11.2 的 `libhb`。这里有意纳入版本库的是：

- `hb.dll`：HandBrake 1.11.2 官方 Windows 发行包中的 `libhb`（约 76MB，低于 GitHub 单文件限制）。
- `doc/`：随 HandBrake 发行包提供的许可证与致谢文档。请保留这些文件。

本地调试可能还会出现 `HandBrakeCLI.exe` 或 `HandBrakeCLI-*.zip`。它们**不是运行或构建本项目所必需的**，已由根目录 `.gitignore` 忽略，请不要提交。应用实际使用 `hb.dll`，不使用这个 CLI。

来源与许可证：

- 上游：<https://github.com/HandBrake/HandBrake>，版本 1.11.2。
- 发行包：<https://handbrake.fr/>。
- 完整致谢和第三方许可说明：[CREDITS.md](../../CREDITS.md)、[根目录 LICENSE](../../LICENSE)、`doc/LICENSE`、`doc/COPYING`。
