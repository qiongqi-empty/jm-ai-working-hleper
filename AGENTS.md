# 项目维护

- 每次行为变更都要在同一次提交中更新根目录 docs/ 内对应主题与 docs/history/changes.md，保留最初需求和中间决策。文档索引见 docs/README.md。
- 变更识别逻辑或工作流语义时，补充可复现的测试并运行 dotnet run --project tests。区分模拟、录像帧回放和真实 Windows 操作结果。
- 不把用户的原始录屏、画布内容、账号信息或本机配置提交到仓库。
- 每次发布新版本都要同步更新 Directory.Build.props 和版本记录，运行测试，推送匹配的 vX.Y.Z 标签，核验 GitHub Releases 中带版本号的 AIWorkAssistant-vX.Y.Z-Setup-x64.exe 与 SHA-256 校验文件可下载。发布失败时明确说明原因，不能只提交代码。
