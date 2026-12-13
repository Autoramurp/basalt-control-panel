# Basalt 控制台 3.1.14

发布日期：2026-12-14

## 更新内容

- **自动调优：显存与内存两级预算**
  权重溢出量

  $$
  S=\max(0,\;W-\min(10.73,0.4W)-V_{\mathrm{base}}-V_{\mathrm{exp}})
  $$

  其中 $V_{\mathrm{exp}}$ 为专家可用显存；当 $S>0.85(\mathrm{RAM}-R_{\mathrm{reserve}})$ 时，自动切换文件映射并关闭投机解码。

- **KV 驻留与预留量**
  按档位计算可驻留位置数

  $$
  N=\min\left(N_{\mathrm{cap}},\left\lfloor\frac{\eta V_{\mathrm{free}}}{b_{\mathrm{kv}}}\right\rfloor\right)
  $$

  其中 $\eta=0.85/0.55/0.40/0.30$ 分别对应全权重上卡、质量、平衡、速度；预留量按 $R=\operatorname{clamp}(R_0k,R_{\min},R_{\max})$ 缩放。

- **虚拟内存与带宽感知**：系统预算纳入物理内存与页面文件，余量接近阈值时提示风险；按显存带宽选择 KV 精度，带宽受限时优先使用 fp8 / nvfp4。

- **调优与界面**：新增性能悬浮窗；支持 JSON 导出 / 导入 22 项参数；新增浅色模式。

## 适配范围

Windows 10/11 x64，需 .NET Framework 4.8；NVIDIA Blackwell（sm_120）主卡，覆盖 RTX 50 系列；不支持 AMD / Intel 显卡、macOS、Linux。
