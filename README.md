<p align="center">
  <img src="docs/assets/glint-logo.png" width="160" alt="Glint">
</p>

<p align="center">
  <a href="https://github.com/Leo-zzl/Glint/releases/tag/v1.0"><img alt="Windows 11 v1.0" src="https://img.shields.io/badge/Windows_11-x64_%7C_ARM64-2F7DFF?style=flat-square"></a>
  <img alt="macOS 15+" src="https://img.shields.io/badge/macOS-15%2B-24292F?logo=apple&logoColor=white&style=flat-square">
  <img alt="Apple Silicon" src="https://img.shields.io/badge/Apple_Silicon-arm64-57606A?style=flat-square">
</p>

Glint 是一款为中文母语者打造的英语学习工具，也支持其他目标语言。输入中文拼音时，译文会出现在候选栏旁，不打断输入。它不替换输入法，也不会改变你的输入习惯。

[![Glint 45 秒产品演示](docs/assets/glint-video-cover-clean.jpg)](https://www.bilibili.com/video/BV1spnb6kEtW/)

本仓库在 [jsogn/Glint](https://github.com/jsogn/Glint) 的基础上增加了 Windows 版本。下方的 Windows 构建来自本仓库，macOS 安装包和 Homebrew 配方由上游提供。

## Windows 11 v1.0

1. 从 [Windows 11 v1.0 发布页](https://github.com/Leo-zzl/Glint/releases/tag/v1.0) 下载压缩包。Intel 或 AMD 电脑选 `Glint-v1.0-win-x64.zip`，ARM 电脑选 `Glint-v1.0-win-arm64.zip`。
2. 解压到新文件夹，保留 `Glint` 目录中的词典和其他文件，双击 `Glint.exe`。程序未签名，可用发布页的 `SHA256SUMS.txt` 校验下载文件。
3. 切换到微软拼音，输入 `nihao`，在候选栏选中“你好”即可看到英文释义。

默认只使用本地英语词典。翻译长句或学习其他语言时，可安装 [Ollama](https://ollama.com)，运行 `ollama pull translategemma:4b`，再到 **长句翻译模型** 选择本地 Ollama，点击 **保存并应用**。

**隐私提示**　使用本地词典和本地 TranslateGemma 时，候选词留在本机。在线翻译默认关闭。启用在线 API 后，需要模型翻译的当前候选词会发送给所选服务商，即使你还没有确认上屏。详情见 [Windows 使用与构建指南](Windows/README.md)。

## macOS 安装

需要 **macOS 15 或更高版本**，仅支持 **Apple Silicon Mac**。

### 通过 Homebrew 安装

推荐已安装 Homebrew 的用户使用，后续可以直接通过 Homebrew 更新：

```bash
brew tap jsogn/glint
brew trust --cask jsogn/glint/glint
brew install --cask jsogn/glint/glint
```

### 直接下载

从上游[下载 macOS 安装包](https://github.com/jsogn/Glint/releases/latest)，
推荐选择 `Glint-*-macOS-arm64.pkg`。如果 macOS 首次阻止打开，请在
**系统设置 → 隐私与安全性** 中允许一次，再重新打开安装包。

Glint 通过 GitHub 发布无 Developer ID 签名的安装包。macOS 的首次安全提示是
该分发方式的预期行为，不代表安装包损坏。

也可以在下载页选择 DMG，打开后将 Glint 拖入“应用程序”文件夹。不要直接从
DMG 或“下载”目录运行。

### macOS 首次使用

1. 从“应用程序”打开 Glint。
2. 在 **系统设置 → 隐私与安全性 → 辅助功能** 中打开 Glint 的开关，然后重新打开
   Glint。
3. 切换到中文拼音，输入“你好”；候选栏旁出现英语译文即表示安装成功。
4. 默认学习英语；如需其他语言，可在“语言与翻译”中切换，首次使用对应 Apple
   翻译方向时安装语言包。

## macOS 功能

- **随手可见**：在拼音候选旁显示当前目标语言译文，不打断输入。
- **覆盖词句**：支持常用词语、短语和短句翻译。
- **词性提示**：英语模式下选中单词时显示简洁的英文词性缩写。
- **离线可用**：系统翻译、内置词典和本地模型均可在本机运行。
- **按需增强**：可选安装 OPUS-MT 或 MLX 模型，灵活切换翻译来源。
- **插入与朗读**：可将译文插入当前位置，也可手动或自动朗读；切换音色时可即时试听。
- **自由调整**：显示数量、快捷键、朗读语速和登录启动均可配置。
- **隐私友好**：仅读取当前候选，不读取正文，也不保存输入历史。

## macOS 输入法支持

| 输入法 | 支持程度 | 说明 |
| --- | --- | --- |
| Apple 简体拼音 | ⭐⭐⭐⭐⭐ | 开箱即用 |
| 微信输入法 | ⭐⭐⭐⭐⭐ | 开箱即用 |
| 豆包输入法 | ⭐⭐⭐⭐⭐ | 开箱即用 |
| 讯飞输入法 | ⭐⭐⭐⭐⭐ | 开箱即用 |
| 搜狗输入法 | ⭐⭐⭐⭐ | 开箱即用 |
| Rime / 鼠须管 | ⭐⭐⭐⭐ | 需在软件内安装候选读取支持 |
| 其他输入法 | ⭐⭐⭐ | 视候选结构而定 |

## macOS 隐私

- 无需账号，不收集候选文本、翻译结果或输入历史。
- 核心词典和模型推理完全在本机完成，日常翻译无需联网。
- 仅在获取可选模型目录、下载或更新模型，或自动/手动检查 App 更新时联网；App
  启动后最多每 24 小时检查一次新版本，不会上传输入内容。
- 只读取输入法候选，不读取输入框正文或选中文字内容。
- 朗读只使用当前候选已经生成的译文，不录音、不保存音频，也不联网。
- 不截图，不安装键盘事件监听；插入译文时不写入系统剪贴板。
- 在密码框、终端安全输入等场景中自动跳过。

## 从源码构建 macOS 版

需要 macOS 26、Apple Silicon、Xcode 26 和 XcodeGen：

```bash
git clone https://github.com/Leo-zzl/Glint.git
cd Glint
./scripts/run.sh
```

首次运行测试会准备并校验线上分发的轻量翻译模型数据。修改代码前，建议先阅读
[架构设计](docs/ARCHITECTURE.md)和
[macOS 兼容性](docs/MACOS-COMPATIBILITY.md)。

## 上游项目 Star 趋势

<p align="center">
  <a href="https://www.star-history.com/#jsogn/Glint&amp;Date">
    <img
      src="https://api.star-history.com/svg?repos=jsogn/Glint&amp;type=Date"
      alt="Glint Star 趋势"
    >
  </a>
</p>

## 许可证

Glint 源代码采用 [MIT License](LICENSE)。内置词典、可选翻译模型和第三方运行库
继续遵循各自随附的许可证与署名要求。
