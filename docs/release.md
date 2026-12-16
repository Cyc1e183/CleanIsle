适用于 Windows x64。下载 `CleanIsle-v2.4.0-win-x64.zip` 并解压，双击 `净屿.exe`。首次运行需要 [.NET 8 Desktop Runtime x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)。

- 扫描 AI 应用缓存、Agent 任务残留、已使用的更新包和开发工具缓存。
- 在空间地图中定位大目录，按来源和完整路径核对清单，保留单个文件或整个工具包。
- 支持停止清理、查看跳过原因、记录各盘实际可用空间变化。

> [!WARNING]
> 默认直接清理会绕过回收站。需要恢复副本时，请在确认窗口选择「备份后清理」。

使用 `Get-FileHash -Algorithm SHA256 -LiteralPath <压缩包路径>` 核对下载文件，预期值见附件 `.sha256`。
