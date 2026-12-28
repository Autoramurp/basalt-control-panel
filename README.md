# Basalt 控制台

一个面向 Windows 的 Basalt 本地推理启动器/控制台。它是独立项目，不是 Basalt 官方客户端。

启动器只负责启动、停止、监控和配置 Basalt，不包含 Basalt 引擎源码、Python 运行环境或模型文件。

> 当前版本 `3.1.30`。安装包还没有代码签名，Windows 可能提示“未知发布者”，这不是安装失败。

## 3.1.30 更新内容

- **全新单窗口界面**：重构侧栏单窗口布局，升级浅色/暗色主题与切页动画，优化冷启动体验。
- **空闲自动休眠与请求自动唤醒（实验性）**：空闲定时支持秒/分钟设置，休眠释放显存与内存后收到请求可自动唤醒。
- **局域网共享与 Kaelo 配对**：新增实时访问拓扑、扫码连接与本机 Web UI 免密入口，支持 Kaelo 手机端局域网发现与一键配对。
- **引擎更新链路修复**：修复旧版官方压缩包检查更新误报及社区渠道限流回退问题。

### 3.1.28 更新内容

- **三档求解器与跨架构路由收敛**：重构质量/速度档位预算边界——质量档在满足显存与主机内存余量下拓宽无损 FP16 KV 常驻与 MTP 投机注意环（受活动上下文上限钳制）；速度档收敛宽松投机验证阈值并引入基于架构能力与专家溢出占比（Spill Ratio）的分段路由偏置/尾跳过门禁，对非 Qwen4 MoE 架构及极度溢出拓扑自动回退架构标定默认值，兼顾吞吐拉伸与跨硬件稳定性。
- **内置基准评测管线与序列回溯**：运行记录模块集成原生四阶段基准测试引擎（`Conversation` / `Structured JSON` / `Prose` / `Prefill (16K)`），内置确定性 PRNG 语料填充、`/v1/models` 与 `/metrics` 双源就绪预检及可取消异步执行；支持基准序列特征识别与历史记录指标回溯聚合。
- **遥测统计口径与实时滤波校准**：对齐有效预填充 token 采样门限，通过 `/slots` 状态校验拦截批处理残留速率并融合引擎 `/metrics.best` 修正峰值偏差；收敛实时解码 EMA 平滑阻尼与请求边界跳变贴合，同步优化性能悬浮窗曲线插值张力。

<details>
<summary>历史版本更新（3.1.11 – 3.1.13）</summary>

### 3.1.13 更新内容

- **智能自动调优升级**：按显卡显存、算力/带宽、物理内存与模型架构/实测体积给出 **质量 / 平衡 / 速度** 三档建议，覆盖 RTX 50 系列与 RTX PRO Blackwell 工作站卡，支持用户多卡偏好识别与 7 条硬不变量防呆校验。
- **性能调优 JSON 导入/导出**：支持在性能调优页面一键导出全部 22 项参数为 JSON，并支持跨模型安全导入与边界自动适配。
- **性能悬浮窗与主界面 UI 完善**：竖版性能悬浮窗支持 4 种模式、40%–100% 透明度与中英文切换；主界面集成 60 秒连续速度趋势图与紧凑设置页。

### 3.1.12 更新内容

- 支持在首页上下文菜单为符合条件的 Qwen3.6 35B A3B、Qwen3.8 27B 和 Qwen3.8 Flash-Next 手动选择 YaRN 扩展档位。模型库继续显示模型包声明的原生窗口。
- 仅在引擎支持对应参数、模型包名称、架构、层数和原生窗口匹配时显示扩展档。旧版偏好按原生上限处理。
- Qwen3.8-27B 的 nvfp4 / k8v5 为单卡专用精度：切换到双卡时提示冲突原因，可选择保留单卡；保留双卡则启动时自动回退模型默认精度（fp16），保存的精度不变，切回单卡仍生效。KV 精度菜单同步标注“仅单卡”。
- Qwen4 / Flash-Next 的 nvfp4、q4_0、k8v4、k8v5 现可开启 KV 驻留（从锁定内存流式读取），并按显存档位给出自动推荐；k8v4 标注“槽位轮流，速度略降”。Qwen3.8-27B / Qwen3.6-35B 的打包精度驻留限制保持不变。
- 投机解码显式档位改标“固定窗口 N”，与“跟随引擎”明确区分；说明固定值不随引擎默认变化。
- 高级设置页在投机解码关闭或选择 DFlash2 时，禁用对应草稿参数并显示生效条件提示（“投机解码已关闭”“仅启用 MTP 后生效”），用户选值保留。
- GPU 预检参数与实际启动参数对齐：新增显存预留、最大并发、CPU 专家线程、草稿器、MTP 上限/窗口、PLE 并发、内存会话缓存等计划阶段参数；服务阶段键（draft-experts、vision、fit-max-tokens）仍由服务启动时校验，预检成功不代表服务阶段配置已完整加载。

### 3.1.11 更新内容

- 上下文菜单按模型声明的上限过滤：256K 模型只显示 64K / 128K / 192K / 256K，1M 模型显示八档；旧版 512K / 1M 偏好在 256K 模型上会自动收敛到 256K。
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

</details>

## 适配范围

- **系统**：Windows 10/11 x64（.NET Framework 4.8）与 Windows ARM64（.NET Framework 4.8.1），分别使用独立安装包。
- **显卡与渠道**：官方 Basalt 在 x64 支持 NVIDIA Blackwell（sm_120）主卡，覆盖 RTX 50 系列；在 ARM64 本地推理仅面向带兼容 NVIDIA Blackwell（sm_121，如 RTX Spark N1X）的设备，普通骁龙等 ARM 笔记本不提供 CUDA 推理能力。Windows x64 上的 RTX 30 系（sm_86）可使用 Basalt-Ampere。Basalt-Ada 与 Basalt-RTX40 为 Windows x64 社区渠道，仅接受已确认的 sm_89（RTX 40 系）主卡；Basalt-Ada 作为默认社区推荐，Basalt-RTX40 作为备选。驱动要求按平台区分：Windows x64 需 NVIDIA R580 分支或更新（CUDA 13.0.x）；Windows 11 ARM64 本地推理需 NVIDIA R616 分支或更新（RTX Spark / CUDA 13.5，616.41 是 CUDA 13.4 的首个命名版本）。无法读取或解析驱动版本时，诊断会标记为“未验证”，不会视为已满足；实际可用性取决于模型、显存、上下文和启动前预检。
- **不支持**：AMD / Intel 显卡、未配备兼容 NVIDIA Blackwell GPU 的 ARM64 设备、ARM64 社区渠道、macOS、Linux。

### 引擎渠道与校验边界

| 渠道 | 适用主卡 | 校验与更新方式 |
| --- | --- | --- |
| 官方 Basalt（`jesdga95/basalt`） | x64：Blackwell sm_120（RTX 50 系）；ARM64：兼容 sm_121 设备 | 官方签名清单 `release.json` + MiniSign + SHA-256；保留官方在线更新与恢复机制 |
| Basalt-Ampere（第三方社区，[dunkman/Basalt-Ampere](https://github.com/dunkman/Basalt-Ampere/releases)） | Windows x64 已确认 sm_86（RTX 30 系）主卡 | 同仓库正式版更新，校验 GitHub SHA-256，单主卡 |
| Basalt-Ada（第三方社区，`KurrynDev13/Basalt-Ada`） | Windows x64 已确认 sm_89（RTX 40 系）主卡 | 同仓库正式版更新，校验 GitHub SHA-256，单主卡 |
| Basalt-RTX40（第三方社区，`FahadAlAlawi/basalt-RTX40`） | Windows x64 已确认 sm_89（RTX 40 系）主卡，Basalt-Ada 的备选 | 同仓库正式版更新，校验 GitHub SHA-256，单主卡 |

选择空目录在线配置时会优先采用当前明确保存且可识别的物理主卡 UUID：没有明确主卡时，有兼容 Blackwell 推荐官方，否则有已确认 sm_89 推荐 Basalt-Ada 并标注 RTX40 为备选，只有 sm_86 兼容时推荐 Basalt-Ampere；仅不兼容卡显示“暂无兼容主卡”，信息不足显示“待检测”，不会默认推荐官方或自动下载。用户仍可手动选择渠道，切换不兼容渠道会明确提示，实际启动预检仍按当前渠道主卡规则拒绝不兼容显卡。每个渠道的识别、下载、来源记录、选卡偏好与更新互不覆盖。

## 功能

- 启动 / 停止 Basalt 服务，监控显存、内存、专家数量、上下文占用和 60 秒连续解码/预填充速度趋势图
- 智能自动调优与 25 项性能参数调优：按显卡显存、算力/带宽、物理内存与页面文件两级预算提供 **质量 / 平衡 / 速度** 三档建议，支持 25 项参数 JSON 一键导出与跨模型安全导入
- 竖版性能悬浮窗（全部 / 仅速度 / 仅硬件 / 精简 4 种模式、40%–100% 透明度）与 **跟随系统 / 浅色模式 / 暗色模式** 主题切换
- 64K / 128K / 192K / 256K / 384K / 512K / 768K / 1M 八档上下文切换，主界面与配置向导共用同一组预设和配置文件
- 设置页支持中文 / English 语言切换、界面缩放、空闲自动停止（支持秒/分钟）与 **请求自动唤醒（实验性功能）**；局域网共享支持扫码连接与 Kaelo 手机端自动发现及一键免密配对

| 档位 | 配置文件 | 最大 token |
| --- | --- | --- |
| 64K | `basalt_config_64k.json` | 65,536 |
| 128K | `basalt_config_128k.json` | 131,072 |
| 192K | `basalt_config_192k.json` | 196,608 |
| 256K | `basalt_config_256k.json` | 262,144 |
| 384K | `basalt_config_384k.json` | 393,216 |
| 512K（默认） | `basalt_config.json` | 524,288 |
| 768K | `basalt_config_768k.json` | 786,432 |
| 1M | `basalt_config_1m.json` | 1,048,576 |

主界面按模型声明的上限过滤原生档位。原生 1M 模型提供全部八档，Gemma 4 的 256K 模型提供前四档。低于 64K 时显示实际上限并禁用切档。

### 使用 YaRN

点击首页「上下文」，选择带 YaRN 的 384K（1.5×）、512K（2×）、768K（3×）或 1M（4×）并确认。切回 64K、128K、192K 或 256K 即可关闭扩展。服务运行时切档会重启服务并中断请求。当前选择与运行目录、模型、别名和档位绑定。

扩展窗口会增加内存需求，也可能影响短文本质量。1M 实验档为 1,048,576 个 token，可能超过模型发布方的建议长度。实际可用性取决于模型、显存、系统内存和负载。详见 [Basalt 参数说明](https://github.com/jesdga95/basalt/blob/v0.7.3/docs/configuration/index.md)。

八个预设文件保留原生值。控制台在生成 `.basalt-launch.json` 和 GPU 预检命令时应用所选倍率，并按扩展档位隔离对话缓存。直接使用预设文件启动引擎时只使用预设中保存的值。

- 从 `models` 目录识别可用的 `.basalt` 模型
- 多显卡配置：支持主显卡、副显卡和停用角色，保存前检查模型与 GPU 约束
- 首次启动配置向导：选择已有运行目录、选择空目录立即在线配置，或导入本地 ZIP 到指定目录；统一支持官方 Basalt、Basalt-Ampere、Basalt-Ada、Basalt-RTX40 四个渠道，自动配置对应的 Python 与 CUDA 运行环境。空目录在线配置会按物理主卡给出渠道建议并保留手动选择，详情与操作说明见 `assets/guide.html`（安装后位于 `Docs\guide.html`）
- 官方引擎恢复：对未认证的旧官方目录，可用同版官方 ZIP 或同版官方下载在只读核对后恢复官方身份；历史版本缺少签名清单时准确提示并保留旧目录，可继续使用旧目录或在新空目录安装已签名官方最新版并指向原 models，不绕过 MiniSign 签名
- 自动检查 `bin\basalt.exe`、`serve`、Python 环境（`.venv` 或 `.basalt-runtime`）、配置和模型；同模型会保留有效调优，切换模型时将单模型预设按路径、别名和上下文保存到运行目录的 `console-profiles/`
- 模型库内置官方目录与社区目录：官方页保留 16 个可下载的主目录包，社区页列出 7 个第三方 Basalt v2 构建；卡片显示最大上下文，下载前来自已核实目录，安装后以本地文件元数据为准。社区包不属于官方发布，下载前请自行确认来源、许可和安全风险
- 运行记录保存在本地，支持导出 CSV 与内置 4 项顺序基准测试（日常对话 / 结构化 JSON / 长文写作 / 预填充 16K）；显示输入、输出、总量与缓存命中率（重复上下文计入输入）
- 按模型架构自动校正 `kv`、`vision`、`prefill`、专家常驻/文件映射和草稿参数，避免换模型后被引擎拒绝；RTX 40 社区渠道按 sm_89 参与模型识别、调优、三档建议与单卡限制
- Agent 配置查看与复制
- 自动检查当前引擎的更新，确认后安装。官方版、Basalt-Ampere、Basalt-Ada 和 Basalt-RTX40 各自更新，不会互相替换
- 可选的“启动时打开 Web UI”开关
- 自动寻找 Basalt 根目录；找不到时打开配置向导

## 运行前提

- Windows 10/11 x64 + .NET Framework 4.8，或 Windows ARM64 + .NET Framework 4.8.1。
- x64 主卡要求 NVIDIA Blackwell（sm_120）与 R580 分支或更新驱动（官方渠道），或已确认的 sm_86（RTX 30 系）、sm_89（RTX 40 系）主卡（社区渠道）；官方渠道 Muse 最多支持 8 张卡（split）、Mistral 最多支持 6 张卡（peer），其余模型最多 2 张卡，社区渠道仅支持单主卡。ARM64 仅面向兼容的 NVIDIA Blackwell（sm_121，如 RTX Spark N1X）、R616 分支或更新驱动并采用统一内存预算，最多单卡。实际显存、模型和上下文组合以启动前 `--gpu-plan` 预检为准。
- 不需要用户单独安装 Python 或 CUDA Toolkit。配置向导会按所选渠道和原生架构选择对应的 Python 3.12 及以上环境（默认 3.13）与 CUDA 运行库（x64 CUDA 13.0.x，ARM64 CUDA 13.5.x）；优先复用兼容环境，现有 `.venv` 只要架构与版本匹配也可直接使用。
- 首次在线安装默认优先使用国内镜像；镜像不可用时回退 GitHub、PyPI、python.org 等官方源。ARM64 环境使用独立的 `uv`、CUDA wheel 与运行环境缓存，不与 x64 混用；社区渠道使用固定 Windows x64 资产与固定资产 SHA-256 校验。

## 三种安装入口

配置向导提供三种并列入口，四个引擎渠道均可使用：

1. **选择已有运行目录**：识别目录内的引擎与渠道来源；官方、Basalt-Ampere、Basalt-Ada、Basalt-RTX40 的来源记录相互隔离，冲突或不完整目录不会被其他渠道覆盖。缺少运行环境时可自动配置 Python 与 CUDA。
2. **选择空目录，立即在线配置**：按当前主卡给出官方 / Basalt-Ampere / Basalt-Ada / Basalt-RTX40 建议并允许手动选择；官方版使用官方签名清单与 MiniSign 校验，社区版优先获取对应仓库最新正式版，获取失败时回退到内置版本，下载后校验 SHA-256，随后自动配置对应 Python 与 CUDA 环境。四个版本都直接安装到所选空目录。
3. **导入本地 ZIP，指定安装目录**：选择本地压缩包并指定安装目标，先确认渠道来源和架构，再校验与解压并自动配置对应 Python、CUDA 环境；不属于该渠道或架构不匹配的包会被拒绝，不进行跨渠道覆盖。

旧版未认证官方目录的恢复只做只读核对，不修改引擎本体、模型和配置。若该历史版本 Release 未提供签名清单 `release.json / release.json.minisig`，控制台会明确说明并保留当前目录：旧目录可继续使用，或在新空目录安装已签名的官方最新版并把模型目录指向原 `models`，不会绕过 MiniSign 签名、也不会用 GitHub 摘要代替官方签名；这类旧版本目前不能宣称自动原地升级。

## 最简单的手动配置

1. 下载与系统原生架构匹配的 Basalt Windows 压缩包（x64 或 ARM64），并解压到任意目录，例如 `D:\Basalt`。确认目录里能看到 `bin\basalt.exe`。
   如果解压后多了一层文件夹，选择里面包含 `bin\basalt.exe` 的那一层。
2. 把下载好的 `.basalt` 模型文件放进 `D:\Basalt\models`。没有 `models` 文件夹就新建一个；Windows 下 `Models` 也可以。
3. 双击 `Basalt控制台.exe`。首次启动会自动打开“配置向导”。没有手动选择过目录时，默认使用 `D:\Basalt`；如果本机没有 D 盘，会回退到 `%LOCALAPPDATA%\Basalt`。
4. 在“运行环境”里选择刚解压的目录；模型会自动出现在“模型”列表里。
5. 如果目录没有 `.venv`，点“安装 Python 环境”（或“修复 / 更新环境”）；选中模型后点“保存配置”。缺失的 `basalt_config*.json` 会自动生成；切回已保存的模型时自动恢复匹配的预设，上下文档位可在主界面首页切换。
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

如果没有本地 Basalt 压缩包，可以在配置向导里选择空目录，按主卡建议选择渠道后点“下载并安装”。官方 Basalt 会从官方 Release 下载与原生系统架构匹配的 Windows 运行时（x64 或 ARM64），并以官方签名清单 `release.json` + MiniSign + SHA-256 验证；Basalt-Ampere、Basalt-Ada、Basalt-RTX40 下载各自的 Windows x64 社区包并验证 SHA-256，后续只检查当前项目的正式版本，更新前校验 GitHub 提供的 SHA-256。社区版没有官方签名。模型仍然需要按上面的方式放进 `models`。已有运行目录和本地 ZIP 也会在替换前校验 `bin\basalt.exe` 的 PE 架构与渠道规则，错误架构或跨渠道内容会被拒绝。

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

选择成功后，路径会写入配置文件，下次直接使用。要更换目录，点主界面的“配置向导”即可。

安装版将用户数据集中放在程序目录下：偏好 `Config\control_prefs.ini`、路径 `Config\launcher_paths.ini`、最近运行记录 `Data\run_history.json`、错误日志 `Logs\control_error.log`，随包说明位于 `Docs\`。从旧版原位覆盖升级时会自动识别并保留旧版根目录或 `%LOCALAPPDATA%\Basalt` 回退目录中的偏好、路径、历史与日志，按旧版读取优先级选择一个来源，不覆盖另一份，也不会在首次正常启动前删除旧文件。安装目录不可写时使用按安装位置隔离的用户级回退；便携版仍沿用旧约定，存在 `Config` 或 `Docs` 不会被误判为安装版。

模型下载入口：

- 官方 Basalt 目录：<https://huggingface.co/jesdga>
- 社区模型页：<https://huggingface.co/models?search=Basalt>
- ModelScope：<https://www.modelscope.cn/models>

内置下载器包含 16 个官方主目录包和 7 个社区包；每一条都固定 revision、文件名、字节数和 Hugging Face LFS SHA-256，只扫描用户选定 Basalt 根目录下的 `models` 文件夹。社区包由第三方发布，控制台不代表其授权、安全对齐或回答质量；模型发布者与来源链接保留在模型库卡片中。

本控制台提供 Windows x64 与 Windows ARM64 两个安装包；ARM64 本地推理需要 ARM64 版 Windows、兼容的 NVIDIA Blackwell（sm_121）GPU 和可用的 ARM64 运行环境，不代表普通骁龙等 ARM 笔记本可以获得 CUDA 推理能力。上游 Basalt 和本控制台支持的其他平台不自动等同。

## 构建

需要 Windows 和 .NET Framework 4.8（Windows 10/11 通常已自带）。

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

输出：

```text
Basalt控制台.exe
```

快速测试与发布流水线说明：开发阶段可运行 `pwsh -File .\tests\check.ps1 -Suite Engines`（引擎渠道专项）和 `pwsh -File .\tests\check.ps1 -Tray`（托盘专项）；收尾运行 `pwsh -File .\tests\check.ps1` 全量回归（已包含 Engines、Startup、Tuning 等）。仓库 `.github/workflows/build.yml` 在 main / PR 上构建、跑全量测试并生成双架构安装包；`.github/workflows/release.yml` 在推送 `vX.Y.Z` 标签时构建并测试一次，随后用 `-SkipBuild -LauncherSha256` 复用同一份已构建且已测试的启动器打包，校验 `SHA256SUMS.txt` 与两个安装包后发布 GitHub Release。推送标签会触发正式发布，必须由维护者明确授权后执行。安装后说明位于 `Docs\guide.html`；源码说明与详细操作见 `assets/guide.html` 与 <https://github.com/Autoramurp/basalt-control-panel>。

## 生成 Windows 安装包

安装包使用 Inno Setup 6 构建，只包含启动器、`Docs` 目录下的 README、许可、第三方声明和使用说明，不包含 Basalt 引擎、Python 环境或模型，也不会分发默认 INI、空历史或空日志。安装完成后首次启动仍会打开配置向导，由向导安装运行时并选择模型目录。

前提：已安装 [Inno Setup 6](https://jrsoftware.org/isinfo.php)，或把 `ISCC.exe` 加入 `PATH`。本机默认查找 `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe` 和 `Program Files` 下的安装目录。

```powershell
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
```

脚本默认先重新运行 `build.ps1`，不会直接打包同版本的旧 EXE；编译前检查必需文档、图标、界面说明、架构标记与 Inno 脚本资产，编译后校验安装包文件名、文件版本、输出非空与本次编译时间，并只把本次实际生成的两个安装包写入 `SHA256SUMS.txt`。流水线使用 `-SkipBuild -LauncherSha256 <构建后记录的哈希>` 显式复用同一次已构建并已测试的启动器，哈希或文件版本不匹配会直接失败。

默认依次生成 x64 与 ARM64 安装包（可用 `-Architectures x64` 或 `-Architectures arm64` 只构建单个架构）：

```text
dist\BasaltControlPanel-Setup-3.1.30.exe
dist\BasaltControlPanel-Install-3.1.30-arm64.exe
dist\SHA256SUMS.txt
```

安装包行为：

- 按当前用户安装到 `%LOCALAPPDATA%\Programs\BasaltControlPanel`，不触发 UAC，不需要管理员权限；x64 与 ARM64 包沿用同一 `AppId` 与默认安装目录。
- x64 包只允许原生 x64（不接受 ARM64）；ARM64 包只允许原生 ARM64。装错架构会在安装开始前被拒绝，不影响现有文件、偏好或卸载记录。
- 创建开始菜单快捷方式；桌面快捷方式为可选项。
- 安装前检查 .NET Framework 版本：x64 需要 4.8，ARM64 需要 4.8.1；缺少时给出提示并中止。
- 控制台自身更新从同一 `SHA256SUMS.txt` 核对精确文件名与 SHA-256，并按系统原生架构选择本版本对应的安装包；缺少对应版本/架构安装包或架构未知时明确提示并保留当前版本，不跨架构回退。正式发布仅提供 x64 与 ARM64 两个安装包，不提供便携版包；便携版副本不会自动更新、也不会误下安装版，请手动下载对应架构安装包迁移，现有配置、历史、模型和运行目录保留。
- 随包说明安装到 `Docs\`；升级时只清理能够确认属于旧安装包原件（已知旧版 SHA-256 且新版 `Docs` 副本可读）的根目录旧说明，用户修改过的 README、`*.exe.bak-*`、`.old`、未知文件和其他数据一律保留。
- 卸载器只删除自己安装的启动器、架构标记、`Docs` 和卸载器文件，不删除安装目录内的 `Config`、`Data`、`Logs`，也不删除用户选择的 Basalt 运行时目录、模型、配置或用户数据。
- 从旧版原位覆盖升级无需先卸载，不会丢失偏好、路径、历史或日志；新版本仅在偏好读取、可选向导、首次刷新与必要保存全部成功完成后，才整理已验证归属的根目录旧数据文件，启动中断或异常不会确认清理。旧版 `%LOCALAPPDATA%\Basalt` 回退副本和任何未确认/失败/冲突/被修改的文件始终保留。单个文件迁移失败只影响该文件，其余文件的读写路径独立判定。迁移状态持久化失败时，新版会撤销未确认副本并禁止继续迁移及自动清理旧文件（降级保护），但正常保存仍写入已验证的旧有效位置，并非整个程序都不能保存；重新启动通常会重试迁移。
- 手动回滚准备（仅在确认要退回旧版时执行；普通启动、升级安装和卸载都不会自动回滚）：
  1. 先完全退出控制台和正在运行的服务，备份实际安装目录（默认 `%LOCALAPPDATA%\Programs\BasaltControlPanel`）及 `%LOCALAPPDATA%\Basalt`。
  2. 按实际安装目录设置 `$dir`（ARM64 使用同一命令），用下面命令等待 GUI 进程退出并读取**该进程**的退出码：
     ```powershell
     $dir = "$env:LOCALAPPDATA\Programs\BasaltControlPanel"
     $proc = Start-Process -FilePath (Join-Path $dir 'Basalt控制台.exe') -ArgumentList '--prepare-legacy-rollback' -Wait -PassThru -WindowStyle Hidden -ErrorAction Stop
     $proc.ExitCode
     ```
  3. 命令会先校验授权目录（安装根或旧用户回退）、`Backups`、本次批次目录和报告文件的路径安全性，并独占创建本次 `Backups\rollback-<时间>\report.txt`，再恢复文件；遇到 junction/symlink 等重解析点、路径被占用或无法确认落点时，会在恢复任何文件前失败，不换路径绕过，也不删除联接或其指向内容。退出码 `0` 仅表示本次报告独占创建、写入并回读一致且没有失败项（不代表冲突已解决）；`1` 表示未安装、数据目录处于迁移降级保护状态、锁定、权限不足、回滚路径不安全，或报告创建/写入/刷新/关闭/回读失败。最终报告写失败时可能已有文件被部分处理，错误信息会明确提示，不能直接视为已降级。
  4. 检查**本次命令新生成**的报告（不要读取旧报告）；安装目录只读时，报告和备份位于旧版实际读取的 `%LOCALAPPDATA%\Basalt\Backups\rollback-<时间>\`。文件归属与恢复验证：旧版只读取安装根目录（根目录只读时为 `%LOCALAPPDATA%\Basalt`）中的同名 `control_prefs.ini`、`launcher_paths.ini`、`run_history.json`，不能读取 `Config\`、`Data\`。报告结果为“已恢复到旧版可读位置”或“已在旧版位置且内容一致”的文件，旧版可直接读到最新新版内容；复制后已做格式与 SHA-256 回读校验。
  5. 冲突处理：报告为“检测到旧版位置已有不同文件，未覆盖；最新新版数据已保全”时，旧版仍读取原来的冲突文件（不是新值），最新新版副本保存在同一报告目录的同名文件中，写入前独占新建并复验落点，报告会写明具体路径。请先备份两份文件并人工核对，再决定是否用副本替换旧位置文件；不能把“备份已生成”理解为“旧版已读到新值”。
  6. 旧版数据文件本身包含重解析点时仍会保守跳过并在报告注明；遇到冲突时保留两份文件，不覆盖旧版位置。回滚完成后请先用旧版 EXE 启动并核对偏好/路径/历史，再决定是否降级及删除备份。
- 安装包未做代码签名，Windows SmartScreen 可能显示“未知发布者”；这是当前发布边界，不是安装失败。

> 旧版没有架构分支：老 x64 用户可继续用原文件名 `BasaltControlPanel-Setup-{version}.exe` 自动更新。曾在 ARM64 电脑上通过 x64 兼容层装过旧版控制台的用户不会自动切到 ARM64 包，请先备份偏好与路径，再手动卸载旧版并安装 `BasaltControlPanel-Install-{version}-arm64.exe`；否则可能保留 x64 模拟安装。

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

## 验证边界

发布前已通过离线夹具与模拟发布/托管服务验证渠道隔离、选卡与启动预检、历史版本缺签名清单提示、双架构打包与 `SHA256SUMS.txt` 校验以及托盘窗口职责；尚未在真实 Windows 虚拟机中执行安装、升级、卸载实测，也未在实机验证 Basalt-Ampere（RTX 30 系）、Basalt-Ada / Basalt-RTX40（RTX 40 系）、官方 RTX 50 系、ARM64 设备或具体模型的完整加载与推理。上述项目需在目标硬件与正式签名后纳入人工发布复核。

## 后续计划

- 启动器自身更新已支持按原生架构校验并选择安装包；安装包代码签名尚未完成，发布由推送 `v*` 标签的 GitHub Actions 工作流在明确授权后触发
- 更细的模型兼容性提示（显存、上下文、量化格式）

## 许可

本项目使用 MIT License，详见 [LICENSE](LICENSE)。

Basalt 上游项目及其第三方组件使用各自许可，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

本项目与 Basalt 官方无隶属关系；Basalt 名称和图标归上游项目所有。开源控制台、下载模型权重、随安装包再分发权重是三种不同场景；本次没有逐份审查社区模型授权，也没有验证社区修改后的回答质量。

