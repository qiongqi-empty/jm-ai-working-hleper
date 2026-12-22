# AI工作助手

面向即梦 AI 画布的 Windows 桌面工作流工具。启用「自动引用素材」，粘贴提示词后按 **F9**，助手会尝试把可见的 `@名称：` 逐个替换为同名素材引用。跳过 `@上段尾帧：`、无同名项和同名冲突，不点击生成。

首版为 Windows x64 预览版，支持本地识别、可配置快捷键和 JSON 工作流。已完成跨平台构建、工作流测试和录屏几何定位回放，仍需 Windows 即梦实机验收。

- [快速上手、安装与故障处理](docs/user/guide.md)
- [编写和导入工作流](docs/engineering/workflows.md)
- [开发、构建与实机验收](docs/engineering/verification.md)
- [文档目录和需求历史](docs/README.md)

开发环境使用 .NET 10 SDK。在仓库根目录运行 `dotnet run --project tests`。安装 Python 3 和 NSIS 3 后运行 `python installer/build.py`，在 `dist/` 取得安装包。
