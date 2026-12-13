# Basalt 控制台

一个面向 Windows 的 Basalt 本地推理启动器/控制台。它是独立项目，不是 Basalt 官方客户端。

启动器只负责启动、停止、监控和配置 Basalt，不包含 Basalt 引擎源码、Python 运行环境或模型文件。

> 当前版本 `3.1.14`。安装包还没有代码签名，Windows 可能提示“未知发布者”，这不是安装失败。

## 3.1.14 更新内容

- **自动调优：显存与内存两级预算**：权重溢出量

  $$
  S=\max(0,\;W-\min(10.73,0.4W)-V_{\mathrm{base}}-V_{\mathrm{exp}})
  $$

  其中 $V_{\mathrm{exp}}$ 为专家可用显存；当 $S>0.85(\mathrm{RAM}-R_{\mathrm{reserve}})$ 时，自动切换文件映射并关闭投机解码。
- **KV 驻留与预留量**：按档位计算可驻留位置数

  $$
  N=\min\left(N_{\mathrm{cap}},\left\lfloor\frac{\eta V_{\mathrm{free}}}{b_{\mathrm{kv}}}\right\rfloor\right)
  $$

  其中 $\eta=0.85/0.55/0.40/0.30$ 分别对应全权重上卡、质量、平衡、速度；预留量按 $R=\operatorname{clamp}(R_0k,R_{\min},R_{\max})$ 缩放。
- **虚拟内存与带宽感知**：系统预算纳入物理内存与页面文件，余量接近阈值时提示风险；按显存带宽选择 KV 精度，带宽受限时优先使用 fp8 / nvfp4。
- **调优与界面**：新增性能悬浮窗；支持 JSON 导出 / 导入 22 项参数；新增浅色模式。

## 3.1.13 更新内容

- **智能自动调优升级**：按显卡显存、算力/带宽、物理内存与模型架构/实测体积给出 **质量 / 平衡 / 速度** 三档建议，覆盖 RTX 50 系列与 RTX PRO Blackwell 工作站卡，支持用户多卡偏好识别与 7 条硬不变量防呆校验。
- **性能调优 JSON 导入/导出**：支持在性能调优页面一键导出全部 22 项参数为 JSON，并支持跨模型安全导入与边界自动适配。
- **性能悬浮窗与主界面 UI 完善**：竖版性能悬浮窗支持 4 种模式、40%–100% 透明度与中英文切换；主界面集成 60 秒连续速度趋势图与紧凑设置页。

## 3.1.12 更新内容

- 支持在首页上下文菜单为符合条件的 Qwen3.6 35B A3B、Qwen3.8 27B 和 Qwen3.8 Flash-Next 手动选择 YaRN 扩展档位。模型库继续显示模型包声明的原生窗口。
- 仅在引擎支持对应参数、模型包名称、架构、层数和原生窗口匹配时显示扩展档。旧版偏好按原生上限处理。
- Qwen3.8-27B 的 nvfp4 / k8v5 为单卡专用精度：切换到双卡时提示冲突原因，可选择保留单卡；保留双卡则启动时自动回退模型默认精度（fp16），保存的精度不变，切回单卡仍生效。KV 精度菜单同步标注“仅单卡”。
- Qwen4 / Flash-Next 的 nvfp4、q4_0、k8v4、k8v5 现可开启 KV 驻留（从锁定内存流式读取），并按显存档位给出自动推荐；k8v4 标注“槽位轮流，速度略降”。Qwen3.8-27B / Qwen3.6-35B 的打包精度驻留限制保持不变。
- 投机解码显式档位改标“固定窗口 N”，与“跟随引擎”明确区分；说明固定值不随引擎默认变化。
- 高级设置页在投机解码关闭或选择 DFlash2 时，禁用对应草稿参数并显示生效条件提示（“投机解码已关闭”“仅启用 MTP 后生效”），用户选值保留。
- GPU 预检参数与实际启动参数对齐：新增显存预留、最大并发、CPU 专家线程、草稿器、MTP 上限/窗口、PLE 并发、内存会话缓存等计划阶段参数；服务阶段键（draft-experts、vision、fit-max-tokens）仍由服务启动时校验，预检成功不代表服务阶段配置已完整加载。

## 3.1.11 更新内容

- 上下文菜单按模型声明的上限过滤：256K 模型只显示 128K / 192K / 256K，1M 模型显示七档；旧版 512K / 1M 偏好在 256K 模型上会自动收敛到 256K。
- 主界面、保存的偏好、GPU 预检和实际启动参数共用同一套上限计算；重复选择同一个有效值不会重启服务。
- 自导入模型不再只读 meta 前 64 KiB：较大的合法 JSON 前缀仍能读到后面的架构和上下文声明；超过扫描上限时提示无法验证，而不是把未读完当成未声明。
- 模型库卡片显示最大上下文。下载前使用已核实的目录值，安装后以本地文件元数据为准；本地头未声明时不显示数字上限，也不会沿用旧目录的结论。目录上限按文件摘要和长度绑定，README 等无关提交不会清掉标注。
- 上下文读取失败不会被长期缓存，文件锁释放或模型文件替换后会自动重新读取；服务运行时会优先显示实际窗口。
- DeepSeek Harness 一键配置使用运行服务实际的 n_ctx；服务未运行时使用当前已校正档位和模型上限，不再固定写 512K。
- 切换模型后再切回来，可恢复该模型和别名下各档上下文的调优设置。
- 性能调优先暂存，点击向导中的“保存配置”后应用。放弃修改不会重启服务。
- 切换上下文或显卡配置失败时，控制台会尝试恢复原设置和服务。重启期间的进度、按钮和提示同步更新。
- 自动换端口时只更新可识别的 Basalt 配置。保存其他偏好时保留无法解密的 API Key。

旧版遗留的 `.previous-*` 备份不会自动导入。旧版 WorkBuddy 条目如果没有控制台管理标记，自动换端口后请手动核对连接地址。

## 适配范围

- **系统**：Windows 10/11 x64，需要 .NET Framework 4.8。
- **显卡**：NVIDIA Blackwell（sm_120）主卡，覆盖 RTX 50 系列；实际可用性取决于模型、显存、上下文和启动前预检。
- **不支持**：AMD / Intel 显卡、macOS、Linux。

## 功能

- 启动 / 停止 Basalt 服务，监控显存、内存、专家数量、上下文占用和解码/预填充速度
- 128K / 192K / 256K / 384K / 512K / 768K / 1M 七档上下文切换，主界面与配置向导共用同一组预设和配置文件
- 配置向导内置中文 / English 切换
- 配置向导与主界面始终跟随 Windows 系统缩放，并按屏幕可用空间限制实际比例，不提供手动缩放设置。

| 档位 | 配置文件 | 最大 token |
| --- | --- | --- |
| 128K | `basalt_config_128k.json` | 131,072 |
| 192K | `basalt_config_192k.json` | 196,608 |
| 256K | `basalt_config_256k.json` | 262,144 |
| 384K | `basalt_config_384k.json` | 393,216 |
| 512K（默认） | `basalt_config.json` | 524,288 |
| 768K | `basalt_config_768k.json` | 786,432 |
| 1M | `basalt_config_1m.json` | 1,048,576 |

主界面按模型声明的上限过滤原生档位。原生 1M 模型提供全部七档，Gemma 4 的 256K 模型提供前三档。低于 128K 时显示实际上限并禁用切档。

### 使用 YaRN

点击首页「上下文」，选择带 YaRN 的 384K（1.5×）、512K（2×）、768K（3×）或 1M（4×）并确认。切回 128K、192K 或 256K 即可关闭扩展。服务运行时切档会重启服务并中断请求。当前选择与运行目录、模型、别名和档位绑定。

扩展窗口会增加内存需求，也可能影响短文本质量。1M 实验档为 1,048,576 个 token，可能超过模型发布方的建议长度。实际可用性取决于模型、显存、系统内存和负载。详见 [Basalt 参数说明](https://github.com/jesdga95/basalt/blob/v0.7.3/docs/configuration/index.md)。

七个预设文件保留原生值。控制台在生成 `.basalt-launch.json` 和 GPU 预检命令时应用所选倍率，并按扩展档位隔离对话缓存。直接使用预设文件启动引擎时只使用预设中保存的值。

- 从 `models` 目录识别可用的 `.basalt` 模型
- 多显卡配置：支持主显卡、副显卡和停用角色，保存前检查模型与 GPU 约束
- 首次启动配置向导：选择本地 Basalt 目录，或从官方 Release 在线安装运行时
- 自动检查 `bin\basalt.exe`、`serve`、Python 环境（`.venv` 或 `.basalt-runtime`）、配置和模型；同模型会保留有效调优，切换模型时将单模型预设按路径、别名和上下文保存到运行目录的 `console-profiles/`
- 模型库内置官方目录与社区目录：官方页保留 12 个可下载的主目录包，社区页列出 7 个第三方 Basalt v2 构建；卡片显示最大上下文，下载前来自已核实目录，安装后以本地文件元数据为准。社区包不属于官方发布，下载前请自行确认来源、许可和安全风险
- 按模型架构自动校正 `kv`、`vision`、`prefill`、专家常驻/文件映射和草稿参数，避免换模型后被引擎拒绝
- Agent 配置查看与复制
- 在 GUI 内检查并安装 Basalt 上游更新
- 可选的“启动时打开 Web UI”开关
- 自动寻找 Basalt 根目录；找不到时打开配置向导

## 运行前提

- Windows 10/11 x64，.NET Framework 4.8。
- 主卡要求 NVIDIA Blackwell（sm_120），当前界面最多两张卡；RTX 50 系列中符合该架构的显卡可用。实际显存、模型和上下文组合以启动前 `--gpu-plan` 预检为准。
- 不需要用户单独安装 Python 或 CUDA Toolkit。配置向导支持 Python 3.12 及以上 x64，优先复用兼容环境，需要下载解释器时默认使用 Python 3.13。向导会检查服务依赖和 CUDA 运行库（`nvidia-cuda-runtime` / `nvidia-cublas`）；如果目录已有可用 `.venv` 也可以直接使用。
- 首次在线安装默认优先使用国内镜像；镜像不可用时回退 GitHub、PyPI、python.org 等官方源。

## 最简单的手动配置

1. 下载 Basalt Windows x64 压缩包并解压到任意目录，例如 `D:\Basalt`。确认目录里能看到 `bin\basalt.exe`。
   如果解压后多了一层文件夹，选择里面包含 `bin\basalt.exe` 的那一层。
2. 把下载好的 `.basalt` 模型文件放进 `D:\Basalt\models`。没有 `models` 文件夹就新建一个；Windows 下 `Models` 也可以。
3. 双击 `Basalt控制台.exe`。首次启动会自动打开“配置向导”。没有手动选择过目录时，默认使用 `D:\Basalt`；如果本机没有 D 盘，会回退到 `%LOCALAPPDATA%\Basalt`。
4. 在“运行环境”里选择刚解压的目录；模型会自动出现在“模型”列表里。
5. 如果目录没有 `.venv`，点“安装 Python 环境”；完成后选择上下文，点“保存配置”。缺失的 `basalt_config*.json` 会自动生成；切回已保存的模型时自动恢复匹配的预设。
6. 回到主界面，点“启动服务”。

目录结构应该是这样：

```text
D:\Basalt\
  bin\basalt.exe
  serve\
  models\
    Qwen4-35B-A3B-NVFP4.basalt
```

启动器不会复制、移动或修改模型文件，只读取 `models` 目录。只有扩展名为 `.basalt` 且通过 `BASALTMF` 文件头校验的模型才会显示；无效文件不会出现在列表里。首次创建或安装运行环境时会自动创建 `models` 文件夹；如果目录里已有 `Models`，则沿用现有目录。

### 也可以在线安装运行环境

如果没有本地 Basalt 压缩包，可以在配置向导里选择目标目录，点“立即在线配置”。启动器会从官方 Release 下载 Windows x64 运行时并校验 SHA-256，模型仍然需要按上面的方式放进 `models`。

在已有完整引擎的目录中，“修复 / 更新环境”会检查 Python、固定版本依赖及 CUDA，必要时新建托管环境，保留用户的 .venv。向导会运行 `basalt.exe --version` 验证引擎。若确认 `bin` 中的 CUDA 13 DLL 与可用运行库冲突，修复会将冲突文件保存在 `.basalt-runtime/dll-backups/`，失败时尝试还原。引擎版本更新请使用主界面的在线更新功能。

在线更新会替换 `bin`、`serve`、`data` 等运行时文件，不会修改 `models` 文件夹、已有模型文件或 `basalt_config*.json` 配置；更新 `data` 时会保留新包中不存在的用户 profile 文件。更新包下载后会校验 SHA-256，解压时会拒绝包含 `../` 等路径穿越条目的 ZIP。

> 首次安装和更新默认优先国内镜像；镜像不可用时会回退 GitHub、PyPI / python.org。若仍然无法访问，请使用手动 ZIP + 本地 `.venv`，或配置可用的网络代理。

官方 Release 下载地址：<https://github.com/jesdga95/basalt/releases>

### 控制台放在哪里

控制台可以放在 Basalt 根目录，也可以放在任意目录。启动器会按以下顺序寻找：

1. 自己所在目录是否存在 `bin\basalt.exe`
2. `launcher_paths.ini` 中记录的 Basalt 根目录
3. 同级目录中的 `Basalt` 文件夹
4. 打开配置向导，让用户选择或在线安装

选择成功后，路径会写入启动器同目录的 `launcher_paths.ini`（目录只读时回退到 `%LOCALAPPDATA%\Basalt`），下次直接使用。要更换目录，点主界面的“配置向导”即可。

模型下载入口：

- 官方 Basalt 目录：<https://huggingface.co/jesdga>
- 社区模型页：<https://huggingface.co/models?search=Basalt>
- ModelScope：<https://www.modelscope.cn/models>

内置下载器包含 12 个官方主目录包和 7 个社区包；每一条都固定 revision、文件名、字节数和 Hugging Face LFS SHA-256，只扫描用户选定 Basalt 根目录下的 `models` 文件夹。社区包由第三方发布，控制台不代表其授权、安全对齐或回答质量；模型发布者与来源链接保留在模型库卡片中。

本控制台当前只声明支持 Windows x64 和 NVIDIA 主 GPU；上游 Basalt 支持的其他平台不等于本控制台已支持。

## 构建

需要 Windows 和 .NET Framework 4.8（Windows 10/11 通常已自带）。

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

输出：

```text
Basalt控制台.exe
```

## 生成 Windows 安装包

安装包使用 Inno Setup 6 构建，只包含启动器、README、许可和文档，不包含 Basalt 引擎、Python 环境或模型。安装完成后首次启动仍会打开配置向导，由向导安装运行时并选择模型目录。

前提：已安装 [Inno Setup 6](https://jrsoftware.org/isinfo.php)，或把 `ISCC.exe` 加入 `PATH`。本机默认查找 `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe` 和 `Program Files` 下的安装目录。

```powershell
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
```

输出：

```text
dist\BasaltControlPanel-Setup-3.1.14.exe
dist\SHA256SUMS.txt
```

安装包行为：

- 按当前用户安装到 `%LOCALAPPDATA%\Programs\BasaltControlPanel`，不触发 UAC，不需要管理员权限。
- 创建开始菜单快捷方式；桌面快捷方式为可选项。
- 安装前检查 .NET Framework 4.8；缺少时给出提示并中止。
- 卸载器只删除安装目录内的启动器和文档，不删除用户选择的 Basalt 运行时目录、模型、配置或用户数据。
- 安装包未做代码签名，Windows SmartScreen 可能显示“未知发布者”；这是当前发布边界，不是安装失败。

> 安装包不会把 34.4GB 模型或约 272MB 引擎打进安装程序。用户仍需有可用的 NVIDIA 驱动，并在首次向导中准备运行时和模型；在线安装需要访问 GitHub、PyPI 和 python.org。

## 仓库边界

本仓库**不包含**：

- `bin/`：Basalt 引擎二进制
- `serve/`、`.venv/`：Basalt 的 Python 服务与虚拟环境
- `models/`、`*.basalt`：模型权重
- `cache/`、`console-profiles/`、日志和用户配置
- 上游 Basalt 的源码与文档

这些内容应从 Basalt 官方 Release 获取，或使用用户自己的本地文件。

## 反馈问题时如何导出日志

复现后打开「配置向导 → 运行日志」，选择全部级别、清空搜索，再点「导出日志」保存 TXT。请同时说明出错时间、当时的操作和能否稳定复现。导出只包含当前筛选结果，旧版本未记录的信息需要在新版中重新复现。

控制台为每次服务启动生成独立的操作编号。错误详情会保留可用的预检输出、资源采样、最近服务状态和部分引擎输出。内存与显存统计来自离散采样，进程退出前的瞬时峰值可能未被捕获。导出时会尝试匹配前后 60 秒的 Basalt 应用程序崩溃事件，时间相近不能单独证明因果关系。

日志保存在本机。导出时会遮盖常见凭据和 Windows 用户目录中的用户名。公开上传前请检查自定义路径、模型名称和第三方程序输出，删除不希望公开的内容。

## 后续计划

- 启动器自身更新（当前仅支持更新上游 Basalt，启动器自身更新尚未实现）
- 代码签名和安装包自动发布（当前可本地生成安装包，但未签名）
- 更细的模型兼容性提示（显存、上下文、量化格式）

## 许可

本项目使用 MIT License，详见 [LICENSE](LICENSE)。

Basalt 上游项目及其第三方组件使用各自许可，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

本项目与 Basalt 官方无隶属关系；Basalt 名称和图标归上游项目所有。开源控制台、下载模型权重、随安装包再分发权重是三种不同场景；本次没有逐份审查社区模型授权，也没有验证社区修改后的回答质量。

