# 九序 / NineFlow

[![build](https://github.com/chaotools/NineFlow/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/chaotools/NineFlow/actions/workflows/build.yml)
[![release](https://img.shields.io/github/v/release/chaotools/NineFlow?sort=semver)](https://github.com/chaotools/NineFlow/releases/latest)
[![license](https://img.shields.io/badge/license-MIT-green)](LICENSE)
[![tests](https://img.shields.io/badge/tests-717%20passed-brightgreen)](#6-测试)
[![platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D6)](#1-功能)

> 徽章说明：`build` 来自 GitHub Actions，实时反映构建状态；`release` 由 shields.io 读取最新 Release，自动跟随版本；`license`、`tests`、`platform` 为静态徽章。

Windows 桌面「多键连发 · 智能续点」工具，免安装、双击即用，**关闭窗口后可在托盘后台常驻**。

- 中文名：**九序**
- 英文名：**NineFlow**

技术栈：C# / .NET 10 / WPF。目标是让「重复按键 + 跨轮续点」这类工作一步完成，
同时把键盘发到正确的窗口，并把状态、进度说清楚。

---

## 1. 功能

- **按需按键行**：默认 2 行，最少 2 行、最多 20 行，点「添加一行」即可扩展；每行独立开关、按键、间隔（秒）、次数（0 = 无限）。
- **按键直接录**：点按键输入框即进入录键状态，按下要用的键即可；识别的是物理按键，
  字母统一显示大写键名（`R` / `V`），组合键写成 `^+S`，`Esc` 取消。
- **设置菜单**：「设置 ▾」里是保存 / 读取配置、恢复默认设置、检查更新、提示音 / 关闭到托盘 / 窗口置顶 / 启动时检查更新 / 诊断日志，以及打开日志文件夹；状态提示在窗口底部。
- **恢复默认设置**：二次确认后恢复按键、间隔、次数、热键、固定前缀和界面选项；保留当前行数、累计进度、快捷方式标记与本地日志。
- **群发助手**：设置 ▾ 打开独立面板，预留几条图文消息模板（图片可 Ctrl+V 直贴、跨天复用），按 F10 全局热键把
  当前模板逐个粘贴发送给企业微信会话列表——每轮从列表底部取下一个没发过的会话，先发图片再发文字；
  可设定会话数与轮次间隔，F8 急停，面板实时显示进度。与连点引擎互斥。
- **检查更新**：在「设置 ▾」菜单点「检查更新」，或启动时自动查 GitHub 最新版；发现新版确认后
  静默下载、校验、替换 exe 并自动重启，`NineFlow.ini` 配置与进度保留。
- **固定前缀与续点**：页脚可手填固定前缀，实际跳过数 = 固定前缀 + 累计进度；例如前缀填 5，每轮处理 9 项时会依次跳过 5、14、23 项，重置进度后仍保留前缀。
- **全局热键**：默认 F7 开始、F8 停止、F9 重置进度；点击页脚输入框后直接按目标键即可录制，支持 F1–F24 或带 Ctrl / Alt / Shift / Win 的组合键，Esc 取消。
- **托盘常驻**：点关闭只是缩到托盘，热键继续可用；双击托盘图标或再次双击 exe 唤回窗口。
- **目标窗口锁定**：界面显示「目标窗口」，点「开始连点」时会自动把焦点交回目标窗口；
  开始后锁定目标窗口所属进程，运行中切到其他程序会立即停止发送，避免误发。
- **本次执行摘要**：鼠标悬停「开始连点」即可看清这次会执行哪些行、各发多少次、跳过几项。
- **提示音 / 窗口置顶**：开始停止有声音反馈；可让窗口常在最前。
- **自适应窗口**：宽度可拉伸，高度随行数自动生长（320–820），超过后列表区域滚动，列头随滚动条自动让位。
- **管理员权限运行**：双击会弹 UAC 确认，点“是”即可；也能正常给管理员权限的目标窗口发送按键。
- 默认配置：`Down` / `Enter` 各 9 次、间隔 0.02 秒。

## 截图

![界面预览](assets/screenshot.png)

---

## 2. 直接使用（exe）

见 `使用说明.md`。要点：

1. 双击 `九序.exe`（或英文名 `NineFlow.exe`）。
2. 点一下微信「分别发送给」页面，让它成为活动窗口。
3. 按 `F7` 开始；按 `F8` 停止；按 `F9` 重置累计进度但保留固定前缀；关闭窗口不退出，缩到托盘继续工作。

配置文件 `NineFlow.ini` 生成在 exe 同目录。

---

## 3. 从源码构建

需要 **.NET 10 SDK**。

```powershell
.\build.ps1               # 还原 + 编译 + 全部单元测试 + 发布单文件 exe
publish\NineFlow.exe      # 产物
```

参数：`-SkipTests` 跳过测试；`-NoPublish` 只编译测试。

---

## 4. 项目结构

```
NineFlow\
├─ assets\                     图标
│  ├─ logo-mark.png            去背景 Logo（素材保留，界面已不再使用）
│  ├─ app.ico                  9 种尺寸（16~256）Windows 图标
│  └─ logo-source-copy.png     原始图标存档
├─ src\
│  ├─ NineFlow.Core\           与界面无关的核心逻辑
│  │  ├─ SlotState.cs          单个按键槽位状态
│  │  ├─ AppDefaults.cs        出厂默认值
│  │  ├─ IniDocument.cs        INI 读写（保留未知键，UTF-8/UTF-16）
│  │  ├─ SettingsStore.cs      配置/进度持久化、界面选项
│  │  ├─ KeyNames.cs           按键名 → 虚拟键码
│  │  ├─ SendSpec.cs           组合按键文本解析
│  │  ├─ KeySender.cs          SendInput 真实按键发送
│  │  ├─ HotkeyDef.cs          全局热键解析
│  │  ├─ HotkeyRegistry.cs     RegisterHotKey 注册与 WM_HOTKEY 分发
│  │  ├─ ClickSession.cs       连点调度纯逻辑
│  │  ├─ ClickEngine.cs        后台线程 + 高精度计时 + 跳过 + 发送前回调
│  │  ├─ StartPlan.cs          启动请求 / 执行计划 / 可渲染的校验问题
│  │  ├─ StartPlanner.cs       启动校验（按键、热键撞车、固定前缀、目标窗口）
│  │  ├─ RunCoordinator.cs     一轮结束的状态迁移（完成 / 出错 / 用户停止）
│  │  ├─ SlotInputParser.cs    界面行文本 → SlotState 的回退与钳制规则
│  │  ├─ WindowsDesktop.cs     前台窗口 / 目标窗口工具
│  │  ├─ UpdateService.cs      检查 GitHub Release / 下载并校验更新包
│  │  ├─ UpdateInstaller.cs    退出后替换 exe 并重启的脚本
│  │  ├─ UiText.cs             界面文案
│  │  └─ TimePeriod.cs         timeBeginPeriod(1)
│  └─ NineFlow.Wpf\            WPF 界面（极简单面板）
│     ├─ App.xaml(.cs)         单实例、临时目录重定向、全局异常兜底
│     ├─ MainWindow.xaml(.cs)  主窗口、托盘、热键、状态机
│     ├─ Theme.xaml            配色与全部控件模板
│     ├─ SlotRowVm.cs          行数据模型
│     ├─ Updates.cs            检查更新 / 确认 / 静默安装流程
│     └─ DesktopShortcut.cs    首次运行创建桌面快捷方式
├─ tests\
│  ├─ NineFlow.Tests\          717 项核心逻辑测试 + 32 项真实桌面集成测试
│  └─ KeyCatcher\              测试辅助：全局键盘钩子记录按键
├─ tools\                      发布版 exe 的端到端测试与截图脚本
└─ build.ps1                   一键构建
```

---

## 5. 设计要点

**分层**：`NineFlow.Core` 不引用任何 UI 框架，只含 P/Invoke 与纯逻辑，
因此可以在控制台里直接测试真实的全局热键注册与真实 SendInput 按键投递。
界面层只负责读写控件、调用引擎、合并刷新状态。

**界面不判业务**：启动校验（`StartPlanner`）、一轮结束的状态迁移（`RunCoordinator`）、
界面行文本的解析与回退（`SlotInputParser`）都在 Core 里，主窗口只负责渲染结果。
所以「哪些输入会被拒绝」「完成 / 出错 / 用户停止分别显示什么」这类规则可以脱离窗口做单元测试，
不需要 UI 自动化。

**调度精度**：`ClickEngine` 用独立线程调度，每个槽位维护自己的“下次到期时间”，
启动时调用 `timeBeginPeriod(1)` 提升系统计时精度；落后时不会补发爆发，
而是以当前时刻重新排期。

**按键发送**：`SendInput` 发送按下/释放事件，支持修饰键（Ctrl/Alt/Shift/Win）、
命名键（Down / Enter / F7 …）、字符（按当前键盘布局解析，无法映射时走 Unicode 注入）
与鼠标动作。

**全局热键**：`RegisterHotKey` + 窗口过程分发 `WM_HOTKEY`，注册失败会区分
“已被其它程序占用”和“其它错误”，并在界面上明确提示。

**托盘与单实例**：关闭窗口默认隐藏到托盘，热键与引擎继续工作；
用命名互斥量 + 命名事件实现单实例，第二次启动会把已有窗口唤到前台。

**目标窗口**：定时记录最近一个属于其它程序的前台窗口；真正发送前若发现前台是
九序自己的窗口（或它的提示框），会把焦点交回目标窗口再发按键，
避免“点了开始却发给自己的窗口”。

**配置**：自解析 INI，保留未知的节和键，兼容 UTF-8 / UTF-16（含 BOM），
写入采用临时文件 + 原子替换。

---

## 6. 测试

```powershell
dotnet build tests\NineFlow.Tests\NineFlow.Tests.csproj -c Release
dotnet tests\NineFlow.Tests\bin\Release\net10.0-windows\NineFlow.Tests.dll
```

- **749 项**单元 / 集成测试：其中 717 项核心逻辑测试、32 项真实桌面集成测试，覆盖 INI 解析与往返、
  配置与界面选项、按键名映射、组合按键解析、热键解析、连点调度与引擎、固定前缀与累计续点、
  启动校验与执行计划、运行结束的状态迁移、界面行解析、真实 `RegisterHotKey` + `WM_HOTKEY`、
  真实 `SendInput` 投递、0.02 秒发送频率；更新检查的 Release 解析、版本比较、
  下载地址校验与替换脚本。
- **134 项**对发布版 exe 的端到端测试（`tools\e2e-v2.ps1`，UI 自动化驱动真实窗口 +
  全局键盘钩子统计按键）：
  - 名称与自动化元素、摘要文案
  - **只执行勾选的行**（勾选行发 3 次、未勾选行 0 次、除启动热键外无多余按键）
  - 关闭到托盘后进程常驻、隐藏状态下 F7 仍有效、二次启动唤出窗口
  - 窗口置顶开关真实生效
  - F7/F8 开始停止、F9 重置进度与进度保存
  - 关闭到托盘关闭时正常退出并保存进度
  - 动态添加 / 删除按键行
  - 恢复默认设置：确认 / 取消、默认值落盘、行数与累计进度保留、日志保留
  - 前台切换到其他程序后立即停止，且不再继续发送
- **`tools\verify-delivery.ps1`**：20 项交付目录自检（启动、自建 ini、工作目录无关性、单实例、版本号）。
- **CI**：PR 和推送到 `main` 时，GitHub Actions 先运行交付冒烟与 134 项 WPF UI e2e，
  再编译并运行 717 项核心逻辑测试（跳过需要真实桌面的 32 项集成测试）；Release 也必须先通过 UI 测试。
  本机运行 UI 测试时请使用管理员 PowerShell，避免提权窗口无法被 UI 自动化读取。

---

## 7. 配置文件

`NineFlow.ini`（与 exe 同目录，UTF-8）：

```ini
[Slot1]
Enabled=1
Key=Down
Interval=0.02
MaxCount=9
Done=0

[Slot2]
Enabled=1
Key=Enter
Interval=0.02
MaxCount=9
Done=0

[Hotkey]
On=F7
Off=F8
Reset=F9

[Skip]
Key=Down
Count=

[General]
CloseToTray=1
Beep=1
TopMost=0
AutoCheckUpdate=1
Diagnostics=0
UpdateMirror=https://cnb.cool/chaotools/NineFlow/-/releases/download/{tag}/{file}

[App]
ShortcutCreated=1
```

- `[Skip] Count` 是固定前缀跳过数，由用户填写；留空或 `0` 表示没有前缀。
- 本轮实际跳过数 = 固定前缀 + 活动行累计次数的最大值。例如前缀为 5、累计为 9 时，本轮跳过 14 项。
- `Done` 为累计次数，「重置」会清零但保留固定前缀。
- 「恢复默认设置」会保留当前行数、`Done`、快捷方式标记和日志，只恢复其余设置。
- `Diagnostics=1` 开启诊断日志（默认关）；也可在「设置 ▾ → 诊断日志」切换。
- `UpdateMirror` 是更新包下载镜像模板，留空表示直连 GitHub。
- 未知的节和键会被保留。

---

## 8. 组合按键写法速查

| 写法 | 含义 |
|---|---|
| `Down` / `Enter` / `Space` / `F7` | 普通按键 |
| `a` / `2` | 单字符 |
| `^a` / `!q` / `+s` / `#r` | Ctrl+A / Alt+Q / Shift+S / Win+R |
| `^+{Tab}` | Ctrl+Shift+Tab |
| `Ctrl+A` / `Alt+F4` | 常见组合键写法 |
| `{Tab}{Tab}` / `Down,Enter` | 连续动作 |
| `LButton` / `RButton` / `WheelUp` | 鼠标动作 |

---

## 9. 已知限制

- 仅支持 Windows（WPF + SendInput）。
- 只做「发送按键」，不做图像识别 / 窗口定位，需要用户先把目标窗口切到前台。
- 定时精度受系统调度影响；0.02 秒配置下实测频率符合预期。
- 未做代码签名，首次运行可能出现 SmartScreen 提示。
- 检查更新需要联网访问 GitHub；自动替换要求 exe 所在目录可写（`Program Files` 等只读目录会提示失败，需手动下载覆盖）。

---

## 相关文档

- [更新日志](CHANGELOG.md)
- [参与贡献](CONTRIBUTING.md)
- [安全说明](SECURITY.md)
- [使用说明](使用说明.md)
