<!-- markdown-translator:2f184c4f867c4bb3d5ae2b748a32fcd9040a93be16af04673b4d6e32d5028359 -->
<!-- ai-translation-notice -->
> [!NOTE]
> **AI 翻译提示**：本中文版 README 由 GitHub Actions 调用 AI 翻译机器人
> [markdown-translator](https://github.com/ikhsan3adi/markdown-translator)（`ikhsan3adi/markdown-translator@v3`）自动翻译生成，可能存在误译或术语偏差。
> 如有疑问，请以英文原文 [README.md](README.md) 为准；欢迎通过 Issue 反馈翻译问题。

# xlide

[![Latest release](https://img.shields.io/github/v/release/WilliamSmithEdward/xlide_vbide)](https://github.com/WilliamSmithEdward/xlide_vbide/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/WilliamSmithEdward/xlide_vbide/total)](https://github.com/WilliamSmithEdward/xlide_vbide/releases)
[![CI](https://github.com/WilliamSmithEdward/xlide_vbide/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/WilliamSmithEdward/xlide_vbide/actions/workflows/ci.yml)
[![Security](https://github.com/WilliamSmithEdward/xlide_vbide/actions/workflows/security.yml/badge.svg?branch=main)](https://github.com/WilliamSmithEdward/xlide_vbide/actions/workflows/security.yml)
[![Malware scan](https://github.com/WilliamSmithEdward/xlide_vbide/actions/workflows/malware-scan.yml/badge.svg?branch=main)](https://github.com/WilliamSmithEdward/xlide_vbide/actions/workflows/malware-scan.yml)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/WilliamSmithEdward/xlide_vbide/badge)](https://scorecard.dev/viewer/?uri=github.com/WilliamSmithEdward/xlide_vbide)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](https://github.com/WilliamSmithEdward/xlide_vbide/blob/main/LICENSE)
[![Microsoft 365 Windows x64 on Excel, Word, PowerPoint and Access](https://img.shields.io/badge/Microsoft_365_Windows_x64-Excel,_Word,_PowerPoint,_Access-0078D4)](https://github.com/WilliamSmithEdward/xlide_vbide)

**英语** | [日本語](README.ja.md)

## 特别感谢

感谢我们的 Beta 测试人员尝试 xlide、报告问题并帮助改进它：

* [@batGnat](https://github.com/batGnat)
* [@Vlad-Dumitrescu](https://github.com/Vlad-Dumitrescu)
* [@yarecky1](https://github.com/yarecky1)
* [@swsammy](https://github.com/swsammy)
* [@dfsawdf-droid](https://github.com/dfsawdf-droid)
* [@yfzdb](https://github.com/yfzdb)

[![XLIDE for VBIDE on YouTube: the xlide surface inside the VBE, editing side by side, completion from the analyzer, diagnostics with quick fixes, and break mode with live locals](assets/images/video.jpg)](https://www.youtube.com/watch?v=rcEIspv9vKk)
***（是的！这确实是 Excel 中的 VBA 编辑器）***

自 1998 年以来，Visual Basic 编辑器看起来就没有什么变化。屏幕上一次显示一个模块，一个查找对话框涵盖了您正在搜索的代码，补全的帮助不大（或缺失），而且在您按下 F5 并停止之前，您不知道有什么问题。 xlide 用 Monaco 取代了该界面，Monaco 是 VS Code 背后的编辑器，在 VBE 本身内部运行。您的文件保留在原来的位置，您的宏按往常的方式运行，F5、F8 和中断模式的行为与以前完全相同。

只需双击即可安装，仅适用于您的帐户，没有管理员权限，也无需先安装任何内容。

## 它运行在哪里

Excel、Word、PowerPoint 和 Access，位于 64 位 Windows 上的 Microsoft 365 中，具有 64 位或 32 位 Office。这四个共享一个 VBA 编辑器，因此一次安装即可涵盖所有这些编辑器，并且您的设置和布局可以从一个到下一个。本页图片是用Excel拍摄的；在 Word、PowerPoint 或 Access 中按 Alt+F11，会打开相同的编辑器。

## 它是什么

xlide 是一个本机插件，VBE 通过其自己的可扩展性模型加载 - Excel、Word、PowerPoint 和 Access 均共享相同的编辑器，因此一次安装即可覆盖其中的每一个。它覆盖了 VBE 的文档区域，并在那里放置了一个现代化的编辑界面：每个打开的模块同时运行，编辑器并排，在您键入时进行诊断。本机编辑器作为记录文本、编译目标和调试器继续在下面运行，因此代码的编译或运行方式不会发生变化。

该分析来自 VBA 分析器，该分析器针对数千个模块的语料库针对真实编译器进行了验证，并且在自己的进程中运行。这很重要，因为 VBE 是单线程的，并且拥有您在其上键入的线程：一个足够大的项目需要几秒钟的时间来分析，如果分析没有在那里进行，则不会停止您的键入。该加载项提前编译为本机代码，因此 Office 永远不会在其帐户上加载 .NET 运行时。

## 你得到什么

* Monaco 在每个代码窗格上进行编辑，使用 VBA 语法突出显示、折叠、多光标和模块中的书签。
* 整个编辑器的浅色和深色主题，包括标题栏、内置调色板、自定义主题编辑器以及浅色和深色的高对比度。默认情况下，它遵循 Windows 的应用程序模式，或者保留“设置”中的一种模式。
* 键入时进行诊断，具有严重性过滤器和导航到该行的问题面板。
* 来自分析器的完成、悬停和签名帮助，以及遵循 VBA 自己的约定的键入：自动大小写、块关闭器、智能 Enter 和 Tab 以及自动缩进。
* 每个开放模块都有一个实时编辑器。切换选项卡平均需要 2.5 毫秒，并保留您的撤消历史记录、滚动位置和波形曲线。
* 编辑组。使用 Ctrl+ 向右或向下拆分，将选项卡拖动到组的边缘，然后同时在两个模块中工作。
* 十七个工具窗格停靠在您放置的位置：资源管理器、属性、大纲、问题、立即、本地、监视、测试、更改、源代码管理、标签、书签、区域、断点、调用堆栈、调用层次结构和探查器。拖动其中一个的标题，指针下方的区域上方会出现一个五区罗盘。窗格激活、放置、大小、编辑器分割和窗口边界在 Office 重新启动后仍然存在，并通过
  [每个用户的偏好存储](docs/user-preferences.md).
* 作为一个浮动小部件进行搜索，范围为模块、项目或每个打开的项目。 “查找全部”会列出每个匹配项并进行预览，而“全部替换”则作为单个编辑应用，一次撤消即可恢复。
* Locals 和 Watch 通过每个步骤跟踪调试器，包括断点、运行到光标、设置下一条语句以及工具栏上的其余调试命令。
* 对象浏览器作为浮动主题窗口，覆盖您打开的项目和每个引用的类型库，直接从类型库本身读取。您自己的模块的成员双击即可跳转到其定义。
* 隐藏的属性，通过注解： `'@PredeclaredId`, `'@Description("...")`,
  `'@DefaultMember`, `'@Enumerator`, `'@ExcelHotkey("D")` Rubberduck 集的其余部分是从代码中读取的，保存的模块所携带的内容的偏差会记录在“问题”窗格中，保存工作簿会写入它们 - 这是 VBE 中其他任何东西都无法设置的一件事。
* 项目资源管理器以每个打开的文件为根，具有项目限定的寻址，因此两个文件都可以保存 Module1，并且 xlide 知道您指的是哪一个。第二种布局按以下方式将模块分组到文件夹中： `'@Folder("Parent.Child")` 在每个项目的顶部评论，Rubberduck 约定，因此在那里组织的项目在这里组织，无需编辑一行。
* 插入符号所在的过程位于模块名称旁边的状态栏上，并在资源管理器中标记，因此您所在的位置无需向上滚动即可从屏幕上读取。
* 实时镜像本机窗口的立即面板，以及脏选项卡上的关闭确认，当您选择不保存时，该选项卡会在各处恢复。
* 用户窗体设计器：在画布上拖动、调整大小、微移和重新设置控件的父级，旁边有一个相同表单的文本视图，用于编辑同一文档。两半都是一个撤消堆栈，并且在按 Ctrl+S 之前不会触及表单。
* 一名测试跑者。将程序标记为 `@xlide-test`，针对实时项目运行它们，并在“测试”窗格中读取结果，当项目无法执行某行时，该窗格不显示任何内容，而是显示陈旧的绿色。
* 镜片以上程序。运行测试和调试测试位于每个测试之上，每个过程都带有整个项目中使用它的位置的计数；单击计数可打开列表。设置中的一个开关可以将它们关闭。
* Vim 模式，关闭，直到您在“设置”中将其打开：正常、插入、可视和替换模式以及 Vim 的动作、运算符、文本对象、计数、寄存器、标记、宏、 `/` 搜索和 `:`
  命令以及状态栏中的模式。 `:w` 保存项目并 `:q` 关闭选项卡。 Ctrl 快捷键和功能键保持其通常的含义，因此 F5 仍然运行，Ctrl+V 仍然粘贴。 [docs/vim-mode.md](docs/vim-mode.md) 有按键以及它与 Vim 的不同之处。
* 设置中的独立文本大小： **编辑器缩放** (`50%` 到 `300%`) 对于代码和设计器标记， **界面文字大小** (`9` 到 `20` px) 用于工作台镀铬，以及 **工具窗格文本大小** (`9` 到 `24` px，或匹配界面大小）的工具窗格。
* 更改窗格：代理或您在此项目中按轮次更改的内容，最新的在前，保留之前的文本，以便您可以阅读它 - 并从以下位置恢复：任何轮次、一个模块或整个项目，或拒绝自您上次接受以来的所有内容。与任何其他更改一样，恢复被记录为一轮，因此它本身可以被恢复。
* 源代码管理窗格，由您已有的 git 支持。你的模块与分支领导相对立；勾选要提交的内容并输入一条消息，该消息是根据上次提交以来更改的内容预先填写的。历史记录会向每个提交所涉及的模块打开，在分支头上打开此版本并恢复，然后撤消，将提交带回到行中，并将其消息返回到框中； Blame 在每个提交行的末尾绘制作者、日期和哈希值；分支是一个选择，它也会剪切一个新分支并在获取后列出远程的；通过粘贴其 URL 来附加遥控器，Fetch、Pull 和 Push 是按钮。 Git for Windows 自己的凭据管理器负责处理登录，而 xlide 永远看不到凭据。
* 代码片段。为您经常编写的代码块指定一个关键字；输入关键字，从完成列表中选择它，然后按 Tab 浏览您标记的位置。查找和替换采用正则表达式和跨行文本。
* 您可以更改分析器规则。一个可搜索的对话框，右键单击任何发现以将其抑制在此处或在本机上将其关闭，以及灯泡上的相同开关。反映 VBE 编译失败的规则是这样说明的，而不是提供将被忽略的开关。
* 本地 api，默认情况下关闭，允许代理读取模块、编写模块、运行测试并驱动编辑器。卡上的一个开关准确地解释了打开它所允许的功能。
* 为您带来的更新。编辑器打开时会提供较新的版本及其注释； Install 从此存储库的版本中获取安装程序，根据 GitHub 发布的摘要进行验证，然后移交给它。

## 安装中

下载 `xlide-setup.exe` 从 [发布](https://github.com/WilliamSmithEdward/xlide_vbide/releases)
并运行它。

它安装到 `%LOCALAPPDATA%\Programs\xlide` 对于当前用户。它不需要管理员权限，不会更改您自己的配置文件之外的任何内容，并且不需要先存在运行时、框架或工具。它所需的一切都在一个可执行文件中。 Windows 在运行它之前会发出警告，因为它没有代码签名。

一个安装程序可在 64 位 Windows 上运行 64 位和 32 位 Office。您不需要知道您拥有哪些。

首先关闭 Excel、Word、PowerPoint 和 Access。如果其中一个打开，安装人员会提示并等待；如果打开，则安装人员会等待。当它们关闭时，它会自行继续，或者如果您要求的话，会强制关闭它们。

然后启动四个中的任何一个并按 Alt+F11。

## 更新中

编辑器在每个 Office 会话打开几秒钟后检查一次更新版本，并在对话框中提供它：更改内容、立即安装、发行说明、跳过此版本、现在不。安装下载 `xlide-setup.exe` 从此存储库的版本中，根据为该文件发布的摘要 GitHub 检查其长度和 SHA-256，然后启动它。然后安装程序在自己的窗口中等待；保存您的工作并关闭 Office，然后它就会安装。下次打开编辑器时，它是新版本。

检查更新也可以在“设置”齿轮菜单和“关于 xlide”中进行。可以在设置中关闭打开时的检查；没有其他任何东西可以到达，并且支票除了请求之外什么也不发送。

## 卸载

设置，然后是应用程序，然后是已安装的应用程序。找到 xlide 并选择卸载。你也可以运行
`xlide-setup.exe --uninstall` 从 `%LOCALAPPDATA%\Programs\xlide`，其中保留了安装程序的副本，以便删除 xlide 永远不会依赖于仍然有下载。

删除会删除程序文件、每用户注册以及 xlide 自己的日志和缓存。您的 VBA 始终保持不变：它位于您的 Office 文件中，xlide 永远不会写入它们。

之后有一件值得期待的事情。 xlide 在覆盖屏幕时隐藏 VBE 自己的工具窗口，编辑器会记住上次留下的窗口布局。因此，删除 xlide 后第一次打开 VBE 时，它会是空的。使用“视图”菜单可以带回您想要的窗口：“项目资源管理器”、“属性窗口”、“立即窗口”、“本地窗口”和“监视窗口”。

***

# 对于开发商

此行以下的所有内容都与 xlide 相关。使用它不需要任何东西。如果您是从该版本安装的，则已完成：启动 Excel、Word、PowerPoint 或 Access，然后按 Alt+F11。

## 从源头构建

### 首先你需要什么

* **Windows**和 64 位 Microsoft 365。该加载项是 VBE 的 COM 加载项，因此只能在该编辑器所在的位置构建和运行。
* **.NET 10 SDK。** 垫片目标 `net10.0-windows`.
* **C++ 构建工具**，这就是提前编译所链接的内容。从 Visual Studio 安装程序安装“使用 C++ 进行桌面开发”工作负载；单独构建工具就足够了，Visual Studio 本身不是必需的。
* **节点 20 或更高版本**，用于语言引擎和编辑器页面。
* **分析仪检查，就在这个旁边。** 这是很容易被忽略的部分。引擎不提供分析器，它编译它
  [xlide\_vscode](https://github.com/WilliamSmithEdward/xlide_vscode)自己的源代码，以便两个产品在 VBA 的含义上达成一致。将其克隆为同级目录：

  ```text
  ...\xlide\
      xlide_vbide\      this repository
      xlide_vscode\     the analyzer, cloned beside it
  ```

  如果没有它，引擎构建就会停止并这样说。路径是 `engine/build.mjs` 如果您将结账存放在其他地方。

### 第一次构建

```powershell
npm install --prefix engine        # the language engine's dependencies
npm install --prefix ui\editor     # the editor page's dependencies
tools\dev.ps1                      # build everything, register, and open a real editor
```

`tools\dev.ps1` 是一个命令中的整个循环：它构建并测试引擎和页面，提前发布填充程序，为当前用户注册它，然后启动 Excel 并验证实际加载的加载项。它构建了 **发布** 默认情况下;经过
`-Configuration Debug` 对于其中包含本地 api 门的构建，这就是线束和其中的每个套件 `tools\harness` 驾驶。 `-KeepOpen` 让 Excel 继续运行，
`-NoRun` 注册后停止，并且 `-Unregister` 再次从机器上取消注册。

### 一次构建一个零件

```powershell
tools\page.ps1                     # rebuild the editor surface and reload it live, ~1s
npm run build --prefix engine      # bundle the engine
npm run package --prefix engine    # bundle it and produce xlide-engine.exe
dotnet build xlide_vbide.slnx      # the shim and its unit tests, without publishing
```

`tools\page.ps1` 是快速循环：它会进行类型检查、构建、将包复制到已发布的填充程序中，并在正在运行的编辑器中重新加载页面，而无需重新启动 Excel 或重新发布任何内容。

### 检查一下

```powershell
tools\verify.ps1                   # 22 headless steps, about three minutes
tools\verify.ps1 -Live             # adds eight steps that need an open editor
tools\verify.ps1 -Deep             # four more; the tier to run before a release
```

现场级别推动真正的主机对抗固定装置 `artifacts\fixtures`，它们是构建输出而不是签入。每个都有一个生成器 `tools` - `New-TestFixture.ps1`,
`New-AccessFixture.ps1`, `New-WordFixture.ps1` 和其余的 - 他们需要一个 **调试** 首先注册构建，因为它们是通过本地 api 门构建的，而不是通过 VBA 项目对象模型构建的，这意味着“信任对 VBA 项目对象模型的访问”不必打开。

### 安装程序

```powershell
installer\build.ps1                # produces artifacts\xlide-setup.exe
```

如果没有打包的引擎和构建的页面，它拒绝构建，因此不完整的构建在这里会失败，而不是被下载它的人发现。

对于 64 位和 32 位 Office，安装程序会两次携带该填充程序，并注册两者。 32 位的 Office 无法在开发计算机上加载，因此改为在 32 位进程中检查：

```powershell
tools\harness\Test-ShimLoad.ps1    # both widths of the Debug shim, with no Office involved
```

## 存储库布局

|路径|目的| | --- | --- | | `src/Xlide.Vbe.Shim` |本机插件：编辑器集成、工具窗口、浏览器界面 | | `src/Xlide.Vbe.Core` |加载项的独立于主机的逻辑，无需 COM 或 Win32 | | `engine/` |语言引擎 sidecar | | `ui/` |浏览器控件中呈现的编辑器表面 | | `installer/` |单文件安装程序 | | `tools/` |开发脚本和集成工具| | `tests/` |单元测试。他们都不需要Excel | | `docs/` |架构、决策和发现|

## 文档

[docs/vbe-to-xlide.md](docs/vbe-to-xlide.md) 将经典的 VBE 习惯映射到 XLIDE，并介绍了可供 VBA 开发人员使用的现代 Monaco / VS Code 功能。 [llms.txt](llms.txt) 是一个紧凑的、自动生成的参考索引，包含 AI 助手的设置、命令、默认快捷键、区域设置键和代码位置。

[docs/status.md](docs/status.md) 是当前快照：已证明什么以及如何证明。
[docs/architecture.md](docs/architecture.md) 涵盖设计，以及
[docs/decisions.md](docs/decisions.md) 记录了逆转的成本高昂的选择以及每个选择背后的推理。 [docs/lessons.md](docs/lessons.md),
[docs/ui-lessons.md](docs/ui-lessons.md)， 和 [docs/editor-windows.md](docs/editor-windows.md) 主机的行为在其他地方没有记录并且是通过测量确定的。最新的交接是为那些开始感到冷淡的人写的：最高日期 `docs/handoff-*.md`。它们之所以过时，是因为每一个都取代了最后一个，所以最近的一个获胜，其他的都成为历史。

## 获得人工智能方面的帮助

如果您需要帮助配置 XLIDE、找到相当于经典 VBE 习惯的 XLIDE，或者发现您自己语言的现代编辑功能：

1. 打开 **关于** 在 XLIDE 中并单击 **复制 AI 帮助的上下文**。这将复制 XLIDE 版本、UI 语言和非默认设置的只读摘要（无 VBA 代码、工作簿名称或
   `api.enabled` 使用权）。
2. 将其粘贴到任何 AI 助手（Gemini、ChatGPT、Claude 等）中并将其指向
   [llms.txt](https://raw.githubusercontent.com/WilliamSmithEdward/xlide_vbide/main/llms.txt) （或者让代理克隆最新的 `main` 分支）。
3. 用您的母语提出您的问题。助手可以查找精确的本地化按钮并在其中设置标签 `locales/ui.<lang>.json`，如果尚不支持某个功能，它可以起草一个结构化的英文 GitHub 问题（带有您语言的翻译）供您审核和提交。

## 关于代码

这是一个基于 Microsoft 记录的接口构建的干净室实现：编辑器可扩展性模型、表单设计器对象模型、Win32 和已发布的二进制格式规范。该分析器是作者自己之前的工作，与
[XLIDE 编辑器扩展](https://github.com/WilliamSmithEdward/xlide_vscode) 这样两个产品就 VBA 的含义达成一致。

## 安全

CodeQL、Semgrep、ClamAV 和 YARA-X 扫描拉取请求， `main`、每日以及每次发布。恶意软件扫描使用 Talos 签名和完整的 YARA Forge 公共集合，并且在发行版中也使用安装程序。安全检查因意外发现或分析不完整而失败；确切接受的诊断和即将到期的例外政策是 [有记录的](docs/security-malware.md)。发布是从标签在 CI 中构建的，只有当两次扫描都通过后才会创建发布；它携带安全和恶意软件报告以及安装程序签名的构建来源（`gh attestation verify xlide-setup.exe --repo WilliamSmithEdward/xlide_vbide`）。 Dependabot 维护 npm、NuGet、GitHub Actions 和扫描器依赖项。每周更新者建议在 PR 中固定 YARA Forge 规则版本，并在合并前启动安全性； ClamAV 在每次扫描时都会刷新签名。

看 [安全政策](SECURITY.md) 了解覆盖范围、发布范围和支持的版本。要私下披露漏洞，请使用
[报告漏洞](https://github.com/WilliamSmithEdward/xlide_vbide/security/advisories/new).

## 执照

[MIT](LICENSE).

## 致谢

XLIDE 采用 VBA 注释注释约定 [Rubberduck](https://github.com/rubberduck-vba/Rubberduck)， 包括 `'@Folder`, `'@PredeclaredId`, `'@ModuleDescription`, `'@Exposed`, `'@Description`, `'@VariableDescription`, `'@DefaultMember`, `'@Enumerator`, `'@ExcelHotkey`, `'@EntryPoint`， 和 `'@Ignore` / `'@IgnoreModule`，因此为 Rubberduck 组织和注释的 VBA 项目可以在 XLIDE 中无缝工作。完全归功于 Rubberduck 团队和贡献者为 VBA 社区建立了这些约定。
