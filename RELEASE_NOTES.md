# Basalt 控制台 3.1.17

发布日期：2026-12-16

## 更新内容

- 优化 Basalt 0.8.0 支持：适配 pyproject.toml / uv.lock 依赖校验与托管环境识别，在线更新支持断点续传与自动重试。
- 优化性能自动调优：覆盖 8–96GB 显存与 16–256GB 内存，细化质量/平衡/速度三档调优。

## 适配范围

Windows 10/11 x64，需 .NET Framework 4.8；NVIDIA Blackwell（sm_120）主卡，覆盖 RTX 50 系列；不支持 AMD / Intel 显卡、macOS、Linux。
