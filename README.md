# Basalt 控制台

一个面向 Windows 的 Basalt 本地推理启动器。它不是 Basalt 官方客户端。

它负责帮你启动和停止 Basalt、检查运行环境、生成配置、查看运行状态。它**不包含** Basalt 本体、Python 环境或模型文件。

支持 7 档上下文、配置向导、运行监控、局域网共享和 Basalt 在线更新。

> 当前版本 `3.1.6`。安装包还没有代码签名，Windows 可能提示“未知发布者”，这不是安装失败。

## 下载安装

1. 打开 [Releases](../../releases/latest)。
2. 普通用户下载 `BasaltControlPanel-Setup-3.1.6.exe`，双击安装。
3. 安装时可以选择安装目录；默认装在当前用户目录，不需要管理员权限。建议选择 `D:\Apps` 这类当前用户有写权限的目录。
4. 不想安装的话，下载 `BasaltControlPanel-3.1.6-portable.exe`，双击直接运行。
5. 安装包只带控制台，不带 Basalt 本体、Python 环境和模型。
6. 第一次启动会自动打开“配置向导”。

安装包不会安装模型，也不会修改你已有的模型文件。卸载时只删除控制台，不删除 Basalt 目录、模型和配置。

## 第一次使用

1. 准备一个 Basalt 运行目录，例如 `D:\Basalt`。  
   目录里应该有 `bin\basalt.exe`。
2. 把 `.basalt` 模型放进这个目录的 `models` 文件夹。  
   没有 `models` 就新建一个；`Models` 也可以。
3. 打开 Basalt 控制台，在配置向导里选择这个目录。
4. 如果目录里没有 Python 环境，点“安装 Python 环境”。
5. 选择上下文长度，点“保存配置”。
6. 回到主界面，点“启动服务”。

目录大概是这样：

```text
D:\Basalt\
  bin\basalt.exe
  serve\
  models\
    你的模型.basalt
```

## 你需要准备

- Windows 10/11 x64
- .NET Framework 4.8（Windows 10/11 通常已经自带）
- NVIDIA 显卡和可用的 NVIDIA 驱动
- 首次在线安装需要能访问 GitHub、PyPI 和 python.org

不需要单独安装 Python 或 CUDA Toolkit。配置向导会准备独立的 Python 环境和 CUDA 运行库；如果目录里已经有可用的 `.venv`，也可以直接使用。

## 模型放哪里

- 模型统一放在 Basalt 目录下的 `models` 文件夹。
- 支持 `.basalt` 模型，可以放多个。
- 启动器只读取模型，不会复制、移动或删除模型文件。
- 第一次创建或安装运行环境时，会自动创建 `models` 文件夹。

模型下载入口：

- [Hugging Face](https://huggingface.co/jesdga/Qwen4-35B-A3B-Basalt)
- [ModelScope](https://www.modelscope.cn/models)

内置下载器目前只带 `Qwen4-35B-A3B-NVFP4` 这个示例。其他兼容 Basalt 的 `.basalt` 模型可以直接放进 `models`。

## 常见问题

**双击后提示“未知发布者”**

安装包没有代码签名，Windows SmartScreen 会这样提示。确认文件来自本仓库的 Release 后，选择“仍要运行”。

**提示缺少 .NET Framework 4.8**

先安装 .NET Framework 4.8，再重新运行安装包。

**启动时提示找不到显卡或 CUDA**

先安装或更新 NVIDIA 驱动，确认 `nvidia-smi` 能识别显卡。启动器不会安装显卡驱动。

**在线安装很慢或失败**

首次安装需要访问 GitHub、PyPI 和 python.org。网络不通时，可以下载 [Basalt 官方 Windows 压缩包](https://github.com/jesdga95/basalt/releases)，手动准备 `.venv`，再在向导里选择该目录。

**想换一个 Basalt 目录**

打开控制台的“配置向导”，重新选择目录即可。

## 从源码构建

需要 Windows、.NET Framework 4.8；生成安装包还需要 Inno Setup 6。

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
powershell -ExecutionPolicy Bypass -File .\tests\check.ps1
```

生成安装包：

```powershell
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
```

## 说明

本项目使用 MIT License，详见 [LICENSE](LICENSE)。

Basalt 上游项目和第三方组件使用各自许可，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

本项目与 Basalt 官方无隶属关系；Basalt 名称和图标归上游项目所有。


