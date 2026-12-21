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

## 长句翻译模型

内置词典只收录词和短语。长句和词典里没有的内容，需要在设置页“长句翻译模型”里选一个引擎，
填好后点“测试连接”，再点“保存并应用”。

| 引擎 | 说明 |
| --- | --- |
| 本地 llama 模型 | 离线，候选词不出本机。下载 [llama.cpp](https://github.com/ggml-org/llama.cpp/releases) 的 `llama-…-bin-win-cpu-x64.zip`（ARM 设备用 `win-cpu-arm64`），再准备一个 GGUF 模型（推荐 Qwen3-1.7B 或 Qwen3-4B 的 `Q4_K_M`）。在设置里选择 `llama-server.exe` 和 `.gguf` 文件，Glint 会在后台启动服务（只监听 127.0.0.1），退出 Glint 时一起关闭。已经在用 Ollama、LM Studio 或自己运行的 llama-server，可以把 exe 留空，直接填服务地址（如 `http://127.0.0.1:11434/v1`，只能是本机地址）和模型名称（如 `qwen3:4b`）。模型加载完成前停在候选上的句子会等加载好再翻译。 |
| 本地 Ollama 模型（推荐） | 离线，候选词不出本机。安装 [Ollama](https://ollama.com) 后运行 `ollama pull translategemma:4b`（约 3.3 GB），在设置里选“本地 Ollama 模型”，默认地址 `http://127.0.0.1:11434/v1`、模型 `translategemma:4b`，直接点“保存并应用”。Glint 对 TranslateGemma 自动使用它专用的翻译提示词（单条用户消息、标明源语言和目标语言代码），保存后会在后台预加载模型。也可以换成 `translategemma:12b`。 |
| DeepSeek API | 地址 `https://api.deepseek.com`，模型 `deepseek-flash`，请求时关闭思考模式以加快速度。需要 DeepSeek 开放平台的 API Key。 |
| Kimi Code API | 地址 `https://api.kimi.com/coding/v1`，模型 `kimi-for-coding`，需要 Kimi 会员的 Kimi Code API Key。该接口面向编程工具，如被拒绝可改用“其他 OpenAI 兼容服务”填月之暗面开放平台地址。 |
| 其他 OpenAI 兼容服务 | 任意 `/chat/completions` 兼容接口。 |

在线 API 走 Windows 系统代理（设置 → 网络和 Internet → 代理，支持手动代理、PAC 脚本和自动检测，用当前 Windows 账户做代理认证）；本地模型始终本机直连。“测试连接”会显示实际走的是哪个代理。修改系统代理后点一次“保存并应用”即可生效。

选 DeepSeek、Kimi 或其他在线服务时，可以把“在线不可用时改用”设成“本地 Ollama”：在线接口出错或 8 秒内没响应，就改用本机 Ollama 的 TranslateGemma，并在随后 60 秒内直接用本机模型，之后再试在线接口；两者都不可用就不显示译文。备用 Ollama 沿用“本地 Ollama 模型”里保存的地址和模型（默认 `127.0.0.1:11434`、`translategemma:4b`）。

API Key 用 Windows DPAPI 按当前用户加密后保存在 `settings.json`，换电脑或换账户需要重新填写。
使用在线 API 时，只有当前候选词会发给服务商；密码框中不读取候选。候选停留 250 ms 后才发送请求，
快速切换候选不会产生请求。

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
| Apple Translation、MLX 本地模型 | `src/Glint.Inference`：OpenAI 兼容接口，接本地 llama.cpp 或 DeepSeek、Kimi 等在线 API（提示词与输出清洗移植自 `MLXTranslationEngine`） |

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
