# Glint for Windows

Glint 的 Windows 11 版本。输入中文拼音时，译文显示在候选栏旁，不打断输入，不替换输入法。

> 状态：第 1 阶段（预览）。英语词典翻译、候选读取、悬浮窗、托盘和设置已实现；
> 本地模型翻译、朗读、插入译文和快捷键在后续阶段加入。

## 使用

1. 解压 `Glint-win-x64.zip`（ARM 设备用 `Glint-win-arm64.zip`），双击 `Glint.exe`。
   首次运行如被 SmartScreen 拦截，点“更多信息 → 仍要运行”（安装包未签名）。
2. 切换到 **微软拼音**，在任意输入框打“nihao”，候选栏旁出现 `hello` 即成功。
3. Glint 常驻系统托盘：左键打开设置，右键可暂停、导出诊断信息或退出。
4. 没有出现译文时：设置页点“导出候选窗口诊断信息”，10 秒内打拼音并每隔 1 秒按一次方向键切换候选，
   生成的 `glint-diagnostics-*.txt` 会记录候选窗口结构，用于适配你的输入法。

数据和日志位于 `%APPDATA%\Glint`。日志只记录启动、退出和错误类型，不记录候选文字或译文。

## 输入法支持

| 输入法 | 状态 |
| --- | --- |
| 微软拼音（Windows 11 自带） | 主要目标，从 TextInputHost 的 UI Automation 树和选中事件读取 |
| 小狼毫（Rime） | 尝试读取，需诊断验证 |
| 其他输入法 | 自动探测暴露 UI Automation 列表的候选窗；搜狗等自绘候选窗暂不支持 |

## 与 macOS 版的对应关系

| macOS | Windows |
| --- | --- |
| `GlintCore`（路由、词典清洗、停留判定、缓存） | `src/Glint.Core`（逐行移植，测试覆盖） |
| `GlintDictionary`（CC-CEDICT、ECDICT） | `src/Glint.Dictionary`（直接复用 `Resources/Plugins` 中同一份 SQLite） |
| Accessibility 候选读取、焦点、Secure Input | `src/Glint.Platform`：UI Automation、`GetGUIThreadInfo`、UIA `IsPassword` |
| `MonitoringController` | `src/Glint.App/CandidateMonitor.cs`（40/80 ms 轮询，100 ms 停留） |
| `NSPanel` HUD | `HudWindow`：置顶、不激活、鼠标穿透的 WPF 窗口 |
| 菜单栏、登录启动 | 系统托盘、`HKCU\...\Run` |
| Apple Translation、MLX | Windows 无对应，后续接入 CTranslate2 OPUS-MT |

## 构建

需要 .NET 8 SDK。在 Windows 上：

```powershell
cd Windows
dotnet test tests/Glint.Tests
dotnet run --project src/Glint.App
dotnet publish src/Glint.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o out/Glint
```

Linux/macOS 上可以编译并运行 `Glint.Tests`（核心逻辑与词典），但不能运行界面。
GitHub Actions 的 `Windows` 工作流会在 `windows-latest` 上测试、自检并产出 x64/arm64 压缩包。

`Glint.exe --self-check` 会加载内置词典并翻译“你好”，结果写入 `%TEMP%\glint-self-check.txt`。
