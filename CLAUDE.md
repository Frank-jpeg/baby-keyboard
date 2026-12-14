# BabyKeyboard — Agent 规则手册

给幼儿随意敲键盘的 Windows 全屏互动软件。C# / .NET 10 / WPF，Windows 11 x64，无第三方 NuGet 依赖。

- 公开仓库：https://github.com/Frank-jpeg/baby-keyboard （账号 `Frank-jpeg`，默认分支 `main`）
- 面向使用者/访客的说明在 `README.md`；验证证据在 `docs/`。**本文件只写"改代码时必须知道"的规则。**

## 构建与测试

本机 SDK：`../tools/dotnet10/dotnet.exe`（.NET SDK 10.0.400）。系统只安装 .NET 6/8 Runtime；测试运行器和发布 EXE 均使用自包含部署。

```powershell
$dotnet = "..\tools\dotnet10\dotnet.exe"
$version = "1.3.1" # 从 src/BabyKeyboard.App/BabyKeyboard.App.csproj 读取当前版本
$testDir = "artifacts/test-publish/v$version"
& $dotnet build BabyKeyboard.slnx -v q --nologo
& $dotnet publish tests/BabyKeyboard.Tests/BabyKeyboard.Tests.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $testDir
& "$testDir/BabyKeyboard.Tests.exe"
.\build.ps1                         # 完整发布
```

测试需自包含运行（系统只安装 .NET 6/8 Runtime）。`build.ps1 -NativeTests` / `Tests.exe --integration` 会接管真实键鼠和桌面，仅在用户可控环境运行；不要在 Agent 沙箱中运行。
- `--render-preview <png>` 会短暂起一个隐藏的 WPF 窗口；不安装全局钩子，不接管键鼠。

## 红线

- **`TreatWarningsAsErrors = true`**（`Directory.Build.props`）。警告即编译失败——不要靠 `#pragma` 绕，
  找到根因。构建输出必须是 0 警告 0 错误。
- **输入钩子线程里不许做任何阻塞操作**：不碰磁盘、不做音频/绘图、不调 UI、不拿锁。
  `src/BabyKeyboard.App/InputInterceptor.cs` 的 LL 钩子回调一旦超过系统 300ms 上限会被静默摘掉，键直接漏出去。
- **`src/BabyKeyboard.Core` 不依赖界面框架。改 Core 不许引入 WPF/System.Windows 依赖。
- 构建与测试会产生 `artifacts/`、`**/bin|obj/`、`.packages/`，均由 `.gitignore` 忽略，不要加入索引。当前交付版本和验证入口见 README 与 `docs/VERIFICATION.md`。

## 版本与发布

- 版本号唯一来源：`src/BabyKeyboard.App/BabyKeyboard.App.csproj` 的 `<Version>`。
  改它 → `build.ps1` 会在 `artifacts/release/v<版本>/` 下建新目录（旧版保留）。
- **`docs/使用说明.txt` 是发布包内说明的唯一来源**（`build.ps1` 从 `docs/` 取第一个 `*.txt` 拷进包）。
  改版本号时**三处一起改**：csproj、`docs/使用说明.txt` 首行标题、README 的版本历史段与产物路径。
  > 教训：2026-09-26 接手时发现 README 正文已写 v1.1.3，但标题、exe 名、release 路径还留 v1.1.1/v1.1.2。
- 发布包 = exe + 使用说明.txt + preview.png + sound-preview.wav + RUNTIME-NOTICES.txt 的 zip。

## 结构

| 路径 | 职责 |
|---|---|
| `src/BabyKeyboard.Core` | 解锁状态机、键帽名称、离线音色、启蒙语音键映射（无 UI 依赖） |
| `src/BabyKeyboard.App` | 全屏窗口、Win32 键鼠钩子、看护进程、PCM 音效、后台 SAPI 语音与动画 |
| `tests/BabyKeyboard.Tests` | 核心断言 + Windows 原生集成测试 |
| `docs/plans/` | 每个版本的实现计划（按 `YYYY-MM-DD-vX.Y.Z-主题.md`） |
| `docs/VERIFICATION.md` | 当前验证记录入口，指向 `VERIFICATION-v<版本>.md` 和历史记录 |

## 协作

- **改完就推**：`git add -A` → 扫描暂存区 → commit → `push origin main` → 比对 SHA。
  不问、不攒。命令与踩坑见技能 `github-private-push`。
- 跨逻辑主题的改动拆成多个 commit。
