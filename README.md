# AI工作助手

面向即梦 AI 画布的 Windows 桌面工作流工具。启用「自动引用素材」，粘贴提示词后按 **F9**，助手会尝试把可见的 `@名称：` 逐个替换为同名素材引用。跳过 `@上段尾帧：`、无同名项和同名冲突，不点击生成。

[下载最新版本](https://github.com/qiongqi-empty/jm-ai-working-hleper/releases/latest) · [历史版本](https://github.com/qiongqi-empty/jm-ai-working-hleper/releases)

请在 Assets 中选择带版本号的 `AIWorkAssistant-vX.Y.Z-Setup-x64.exe`。启动后，可在助手标题栏核对版本。每个标记只点一次，助手会在 4 秒内持续检查候选，无需反复按 F9。

素材候选由随安装包提供的中文识别模型在本机逐行读取。助手会在运行记录中显示识别结果和点击行号。

Windows x64 版本支持选择安装目录。升级可直接覆盖原目录；从旧版本换盘时，先退出并卸载旧版，再选择新目录。个人工作流设置会保留。即梦的真实点击效果取决于网页布局、浏览器辅助功能和本机 OCR，请先用画布副本试运行。

- [快速上手、安装与故障处理](docs/user/guide.md)
- [编写和导入工作流](docs/engineering/workflows.md)
- [开发、构建与实机验收](docs/engineering/verification.md)
- [文档目录和需求历史](docs/README.md)

开发环境使用 .NET 10 SDK。在仓库根目录运行 `dotnet run --project tests`。安装 Python 3 和 NSIS 3 后运行 `python installer/build.py`，在 `dist/` 取得安装包。
