# GitHub Releases 发布流程

版本号以根目录 Directory.Build.props 为准。每次版本更新都要重新构建安装包并发布，不能复用上个版本的二进制。

1. 更新版本号、受影响的文档以及变更记录。在本地执行构建和测试，推送已核验的提交。
2. 用 GitHub Releases 预先填写同名草稿，说明功能、限制和升级步骤。如无草稿，发布流程会创建并自动生成说明。
3. 为该提交打上与版本一致的 vX.Y.Z 标签并推送。GitHub Actions 检查版本、测试、编译、通过 7-Zip 检测 NSIS 归档，并生成 SHA256SUMS.txt。
4. 发布任务只在前述步骤成功后取得写入权限。先上传安装程序和校验文件，再发布草稿。已发布版本不会被覆盖。上传中断可在核查草稿后重跑任务。
5. 核对 Releases 页上的版本、安装程序、校验文件和最新版本入口。发布后下载并核验校验和。用户可在 PowerShell 运行 `Get-FileHash .\AIWorkAssistant-Setup-x64.exe` 比对。
