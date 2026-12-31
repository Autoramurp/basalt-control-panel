# Basalt 控制台 3.1.32

- **模型切换与 KV 卸载**：首页模型改为下拉单击直接切换，复用元数据缓存并将兼容性预检移至后台，减少切换卡顿；性能调优新增 Muse Glimmer 1.5 的 KV 缓存卸载选项（`--kv-resident host / auto`，默认不传）。
- **首页生效参数**：思考强度旁新增「生效参数 ›」入口，点击悬浮窗查看 KV、上下文 Token、最大并发、投机解码、显存预留与实际监听端口，运行中显示实时上下文与并发。
- **请求唤醒与自动休眠**：请求唤醒可直接开启并自动开启空闲自动休眠；休眠到点保留监听端口待命唤醒，关闭请求唤醒后自动休眠到点完全停止并释放端口。
- **公网隧道与多模型目录**：网络共享新增 Cloudflare Tunnel（临时地址 / 自有域名）与 Tailscale Funnel，支持独立公网 API Key 与 Kaelo 扫码连接（Cloudflare 隧道暂仅支持 x64）；新增附加模型目录，可统一扫描管理多个目录。
- **设置页反馈**：左下角新增 GitHub 问题反馈入口。

适配 Windows 10/11 x64 与 Windows ARM64，以及 NVIDIA RTX 50 系（Blackwell）、RTX 40 系 / RTX 30 系社区渠道（含 RTX A3000 笔记本）。

## 安装包选择

- **`BasaltControlPanel-Setup-3.1.32.exe`**：Windows 10 / Windows 11 **x64** 用户（绝大多数 Intel / AMD 处理器电脑）。
- **`BasaltControlPanel-Install-3.1.32-arm64.exe`**：Windows 11 **ARM64** 用户（ARM 架构处理器设备，如 NVIDIA N1X / GB10 等）。
