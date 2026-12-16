<p align="center">
  <img src="docs/images/island.png" width="88" height="88" alt="净屿图标">
</p>

<h1 align="center">净屿 · CleanIsle</h1>

<p align="center">看清 Windows 上的 AI 工具把空间用在了哪里，逐项清理过期缓存。</p>

<p align="center">
  <a href="https://github.com/Cyc1e183/CleanIsle/releases"><img alt="版本 2.4.0" src="https://img.shields.io/badge/version-2.4.0-087A72?style=flat-square"></a>
  <img alt="Windows x64" src="https://img.shields.io/badge/Windows-x64-1769AA?style=flat-square">
  <img alt=".NET 8 WPF" src="https://img.shields.io/badge/.NET_8-WPF-6445B6?style=flat-square">
</p>

<p align="center">
  <a href="https://github.com/Cyc1e183/CleanIsle/releases/latest"><strong>下载 Windows 版</strong></a> ·
  <a href="docs/guide.md">使用指南</a> ·
  <a href="#从源码构建">从源码构建</a> ·
  <a href="https://github.com/Cyc1e183/CleanIsle/issues">反馈问题</a>
</p>

用 Codex 写代码、让 Agent 调用 MCP、用 Playwright 跑浏览器任务，几次下来，磁盘上可能同时留下应用缓存、临时浏览器目录和几份安装包。净屿把它们按来源列出来，显示文件路径、大小，以及哪些文件需要保留。

![净屿智能清理页面，展示按来源排列的缓存、容量与当前选择](docs/images/clean.png)

<sub>截图由净屿使用模拟目录生成。图中已手动勾选推荐项，首次启动时默认不选中任何文件。</sub>

## 快速开始

1. 从 [Releases](https://github.com/Cyc1e183/CleanIsle/releases) 下载 `CleanIsle-v2.4.0-win-x64.zip` 并解压。首次使用需要 [.NET 8 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)，请选择 **.NET Desktop Runtime**。
2. 双击 `净屿.exe`，用普通用户权限即可。启动时只扫描，默认保留最近 **7 天**创建或修改的文件。
3. 先看 **空间地图** 找出占用较大的目录，再回到 **智能清理**。点击项目名称查看文件明细，或点击 **勾选推荐项** 选择可再生成的缓存。
4. 关闭相关应用、构建进程和 MCP 服务，点击 **清理所选**。核对「本次操作」列，必要时选择 **保留此文件** 或 **保留整包**。清除筛选后再确认。

> [!WARNING]
> 默认的 **直接清理** 会永久删除文件，绕过回收站。需要保留副本时，请在确认页左下角选择 **备份后清理**。备份会占用本地磁盘空间，对已压缩的安装包尤其明显。

## 能清理什么

| 来源 | 可检查的内容 | 处理方式 |
| --- | --- | --- |
| Codex、Claude、ZCode、Cursor、Qoder、DeepSeek Harness、豆包等 | 网页资源、脚本、图形缓存、内嵌浏览器分区 | 已知的可再生成缓存可列入推荐项 |
| AI 任务和 MCP | Playwright 临时渲染缓存、命令输出、诊断日志、崩溃转储、npx 临时工具包 | 按规则和保留期筛选，日志与工具包需手动选择 |
| Agent 更新包 | 本机缓存的安装包、版本和更新记录 | 复核已安装版本，保留待安装和无法确认的包 |
| 开发工具 | Go 编译与模块下载、npm、pnpm、pip、NuGet、Gradle、Cargo 等缓存 | 区分构建、索引和下载缓存，离线工作前建议保留下载包 |
| 自选项目目录 | Python 字节码、测试缓存、webpack 构建缓存、符合条件的 `node_modules` | 在 **开发项目** 添加目录，核对清单时额外确认 |
| 工作树、模型、共享运行环境 | Git 状态、模型库、浏览器运行环境等 | 只读统计，不提供整棵工作树或模型库删除操作 |

详细范围见 [使用指南](docs/guide.md) 和 [内置应用目录规则](Core/agents.json)。应用安装在其他盘或采用便携版时，可在 **目录规则** 中指定应用数据目录，也可以按实际位置修改[示例规则](profiles.example.json)，再从「目录规则」导入。

## 先看占用，再核对清单

| 空间地图 | 核对清理清单 |
| :---: | :---: |
| [![空间地图，按应用占用比例展示矩形色块](docs/images/map.png)](docs/images/map.png) | [![核对窗口，可查看来源、路径、大小并保留单个文件](docs/images/review.png)](docs/images/review.png) |
| 点击色块逐层查看目录，对照总占用与清理候选。 | 按来源或路径筛选，核对每个文件的处理方式。 |

**为什么几百 MiB 的目录，清理后只腾出一小部分空间？**

- **重复分析** 按磁盘卷和文件标识识别硬链接。多个路径可能共用一份数据。对于大小相同且至少 1 MiB 的文件，净屿用 SHA-256 检查内容是否一致。结果仅供核对。
- **清理记录** 显示删除的文件大小和各盘可用空间的实际变化。备份、磁盘分配方式和其他应用同时写入都会影响结果。
- **恢复中心** 可查看恢复包中的原始路径。还原时跳过已存在的文件，确认不再需要备份后可手动移除恢复包。

## 安全与隐私

- **本机处理**。扫描和清理无需 AI 账号或 API Key。程序不上传文件，也不安装后台清理服务。
- **执行前复核**。检查文件身份、大小、时间和实际路径。跳过占用文件、重解析点和多重硬链接。已开始删除的工具包会先处理完，停止操作不会撤销已经完成的删除。
- **保护目录**。在 **扫描设置** 中长期排除指定目录。项目依赖、推断出的应用目录和来源不明的临时文件，在核对页面默认保留。
- **本地数据**。设置、清理记录和可选备份位于 `%LOCALAPPDATA%\Jingyu`。恢复包未加密，可能包含日志、诊断信息和原始路径。反馈问题时请先遮盖个人信息。

## 从源码构建

使用 Windows x64、[.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0) 和 [Git for Windows](https://git-scm.com/download/win)。在 PowerShell 中运行以下命令。

```powershell
git clone https://github.com/Cyc1e183/CleanIsle.git
Set-Location CleanIsle
dotnet run --project App -c Release
```

<details>
<summary>测试、只读扫描与单文件发布</summary>

```powershell
# 核心测试，清理与恢复仅使用临时测试目录
dotnet run --project Tests -c Release

# 当前账户的只读扫描，参数为保留天数
dotnet run --project Tests -c Release -- --scan 7

# 需要 Windows 桌面会话。截图写入已被 Git 忽略的 artifacts 目录
dotnet run --project UiTests -c Release

# 生成依赖 .NET 8 桌面运行时的单文件程序
dotnet publish App -c Release -o dist -p:DebugType=None
```

界面测试会读取本机扫描结果，删除和还原操作使用隔离的测试目录。`artifacts/` 中的截图可能包含本机路径，请勿直接公开。

</details>

## 贡献与反馈

欢迎提交 [Issue](https://github.com/Cyc1e183/CleanIsle/issues) 补充漏扫的应用。请附上应用版本、安装方式、脱敏后的目录结构，以及文件能否重新生成。新增清理规则时，请同时提供一个应清理样例和一个必须保留的反例。

感谢 [XTeam-Wing/Kuri](https://github.com/XTeam-Wing/kuri) 提供的空间地图、临时目录复核和项目依赖判定思路。净屿使用 C# 与 WPF 独立实现。
