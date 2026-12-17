using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal enum EngineGpuRecommendationState
    {
        Pending,
        Recommended,
        NoCompatible
    }

    internal sealed class EngineGpuRecommendationResult
    {
        internal EngineGpuRecommendationState State;
        internal EngineChannelKind Recommended;
        internal EngineChannelKind Backup;
        internal GpuReading Primary;
        internal bool PrimaryExplicit;
    }

    internal static class EngineGpuRecommendation
    {
        internal static GpuReading FindExplicitPrimary(IList<GpuReading> gpus, string primaryUuid)
        {
            if (gpus == null || string.IsNullOrWhiteSpace(primaryUuid)) return null;
            string wanted = primaryUuid.Trim();
            if (wanted.Length < 8) return null;
            for (int i = 0; i < gpus.Count; i++)
            {
                GpuReading gpu = gpus[i];
                if (gpu == null || string.IsNullOrWhiteSpace(gpu.Uuid)) continue;
                if (string.Equals(gpu.Uuid.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return gpu;
                }
            }
            return null;
        }

        internal static bool IsOfficialCompatible(GpuReading gpu,
            WindowsArchitectureKind architecture)
        {
            if (gpu == null || gpu.ComputeCapability < 0) return false;
            bool arm64 = architecture == WindowsArchitectureKind.Arm64 || gpu.UnifiedMemory;
            if (arm64)
            {
                return Math.Abs(gpu.ComputeCapability - 12.1) < 0.05;
            }
            if (architecture != WindowsArchitectureKind.X64) return false;
            return gpu.ComputeCapability >= 11.9;
        }

        internal static bool IsCommunityCompatible(GpuReading gpu,
            WindowsArchitectureKind architecture)
        {
            if (gpu == null || gpu.ComputeCapability < 0) return false;
            if (architecture != WindowsArchitectureKind.X64 || gpu.UnifiedMemory) return false;
            return Math.Abs(gpu.ComputeCapability - 8.9) < 0.01;
        }

        /// <summary>
        /// Channel guidance only; never switches a channel silently and never
        /// treats unknown hardware or unsupported cards as official. An
        /// explicit physical main-card UUID wins over enumeration order.
        /// </summary>
        internal static EngineGpuRecommendationResult Evaluate(IList<GpuReading> gpus,
            WindowsArchitectureKind architecture, string primaryUuid)
        {
            var result = new EngineGpuRecommendationResult
            {
                State = EngineGpuRecommendationState.Pending,
                Recommended = EngineChannelKind.Unknown,
                Backup = EngineChannelKind.Unknown
            };
            var valid = new List<GpuReading>();
            if (gpus != null)
            {
                for (int i = 0; i < gpus.Count; i++)
                {
                    if (gpus[i] != null) valid.Add(gpus[i]);
                }
            }
            GpuReading explicitPrimary = FindExplicitPrimary(valid, primaryUuid);
            if (explicitPrimary != null)
            {
                result.Primary = explicitPrimary;
                result.PrimaryExplicit = true;
                if (explicitPrimary.ComputeCapability < 0)
                {
                    result.State = EngineGpuRecommendationState.Pending;
                    return result;
                }
                if (IsOfficialCompatible(explicitPrimary, architecture))
                {
                    result.State = EngineGpuRecommendationState.Recommended;
                    result.Recommended = EngineChannelKind.OfficialBlackwell;
                }
                else if (IsCommunityCompatible(explicitPrimary, architecture))
                {
                    result.State = EngineGpuRecommendationState.Recommended;
                    result.Recommended = EngineChannelKind.BasaltAda;
                    result.Backup = EngineChannelKind.BasaltRtx40;
                }
                else
                {
                    result.State = EngineGpuRecommendationState.NoCompatible;
                }
                return result;
            }

            if (valid.Count == 0)
            {
                result.State = EngineGpuRecommendationState.Pending;
                return result;
            }
            bool anyOfficial = false;
            bool anySm89 = false;
            bool anyUnknown = false;
            GpuReading firstOfficial = null;
            GpuReading firstSm89 = null;
            GpuReading firstUnknown = null;
            GpuReading firstKnown = null;
            for (int i = 0; i < valid.Count; i++)
            {
                GpuReading gpu = valid[i];
                if (gpu.ComputeCapability < 0)
                {
                    anyUnknown = true;
                    if (firstUnknown == null) firstUnknown = gpu;
                    continue;
                }
                if (firstKnown == null) firstKnown = gpu;
                if (IsOfficialCompatible(gpu, architecture))
                {
                    anyOfficial = true;
                    if (firstOfficial == null) firstOfficial = gpu;
                }
                else if (IsCommunityCompatible(gpu, architecture))
                {
                    anySm89 = true;
                    if (firstSm89 == null) firstSm89 = gpu;
                }
            }
            if (anyOfficial)
            {
                result.State = EngineGpuRecommendationState.Recommended;
                result.Recommended = EngineChannelKind.OfficialBlackwell;
                result.Primary = firstOfficial;
                return result;
            }
            if (anySm89)
            {
                result.State = EngineGpuRecommendationState.Recommended;
                result.Recommended = EngineChannelKind.BasaltAda;
                result.Backup = EngineChannelKind.BasaltRtx40;
                result.Primary = firstSm89;
                return result;
            }
            if (anyUnknown)
            {
                result.State = EngineGpuRecommendationState.Pending;
                result.Primary = firstUnknown;
                return result;
            }
            result.State = EngineGpuRecommendationState.NoCompatible;
            result.Primary = firstKnown;
            return result;
        }

        internal static EngineChannelKind Recommend(IList<GpuReading> gpus,
            WindowsArchitectureKind architecture)
        {
            return Evaluate(gpus, architecture, null).Recommended;
        }

        internal static EngineChannelKind Recommend(IList<GpuReading> gpus,
            WindowsArchitectureKind architecture, string primaryUuid)
        {
            return Evaluate(gpus, architecture, primaryUuid).Recommended;
        }

        internal static bool HighlightsCommunity(IList<GpuReading> gpus,
            WindowsArchitectureKind architecture, EngineChannelKind kind)
        {
            return HighlightsCommunity(gpus, architecture, null, kind);
        }

        internal static bool HighlightsCommunity(IList<GpuReading> gpus,
            WindowsArchitectureKind architecture, string primaryUuid, EngineChannelKind kind)
        {
            if (kind != EngineChannelKind.BasaltAda && kind != EngineChannelKind.BasaltRtx40)
            {
                return false;
            }
            return Evaluate(gpus, architecture, primaryUuid).Recommended == kind;
        }

        internal static bool IsCommunityBackup(IList<GpuReading> gpus,
            WindowsArchitectureKind architecture, string primaryUuid, EngineChannelKind kind)
        {
            if (kind != EngineChannelKind.BasaltRtx40) return false;
            EngineGpuRecommendationResult result = Evaluate(gpus, architecture, primaryUuid);
            return result.Recommended == EngineChannelKind.BasaltAda &&
                result.Backup == EngineChannelKind.BasaltRtx40;
        }

        internal static bool IsChannelCompatible(IList<GpuReading> gpus,
            WindowsArchitectureKind architecture, string primaryUuid, EngineChannelKind kind)
        {
            if (kind == EngineChannelKind.Unknown) return false;
            var valid = new List<GpuReading>();
            if (gpus != null)
            {
                for (int i = 0; i < gpus.Count; i++)
                {
                    if (gpus[i] != null) valid.Add(gpus[i]);
                }
            }
            GpuReading explicitPrimary = FindExplicitPrimary(valid, primaryUuid);
            if (kind == EngineChannelKind.OfficialBlackwell)
            {
                if (explicitPrimary != null)
                    return IsOfficialCompatible(explicitPrimary, architecture);
                for (int i = 0; i < valid.Count; i++)
                {
                    if (IsOfficialCompatible(valid[i], architecture)) return true;
                }
                return false;
            }
            if (kind == EngineChannelKind.BasaltAda || kind == EngineChannelKind.BasaltRtx40)
            {
                if (explicitPrimary != null)
                    return IsCommunityCompatible(explicitPrimary, architecture);
                for (int i = 0; i < valid.Count; i++)
                {
                    if (IsCommunityCompatible(valid[i], architecture)) return true;
                }
                return false;
            }
            return false;
        }

        internal static string Describe(EngineGpuRecommendationResult result, bool english)
        {
            if (result == null) return "";
            if (result.State == EngineGpuRecommendationState.Pending)
            {
                return english
                    ? "Pending detection: GPU information is incomplete or compute capability is unknown; no channel is marked as recommended."
                    : "待检测：显卡信息不足或算力未知，暂不标注推荐；请按实际预检结果或手动选择。";
            }
            if (result.State == EngineGpuRecommendationState.NoCompatible)
            {
                return english
                    ? "No compatible main GPU: no card matches official Blackwell/sm_121 or community sm_89; manual selection is still possible but launch preflight will reject it."
                    : "暂无兼容主卡：当前显卡不满足官方 Blackwell / ARM64 sm_121 或社区 sm_89 要求；仍可手动选择，但实际启动预检会拒绝。";
            }
            if (result.Recommended == EngineChannelKind.OfficialBlackwell)
            {
                return english
                    ? "Recommended: Official Basalt (compatible main GPU)."
                    : "推荐：官方 Basalt（当前主卡/可用显卡兼容官方要求）。";
            }
            if (result.Recommended == EngineChannelKind.BasaltAda)
            {
                return english
                    ? "Recommended: Basalt-Ada (confirmed sm_89 main GPU); Basalt-RTX40 is the backup."
                    : "推荐：Basalt-Ada（已确认 sm_89 主卡）；Basalt-RTX40 为备选。";
            }
            return "";
        }
    }

    /// <summary>
    /// Empty-directory online provisioning source chooser. Three channels
    /// share the same wizard; only the first install needs an explicit
    /// source decision. UI follows light/dark theme, bilingual labels and
    /// DPI scaling through ScaledForm.
    /// </summary>
    internal sealed class EngineChannelChoiceForm : ScaledForm
    {
        private readonly RadioButton officialRadio;
        private readonly RadioButton adaRadio;
        private readonly RadioButton rtxRadio;
        private readonly Label detail;
        private readonly string targetRoot;
        private readonly IList<GpuReading> gpus;
        private readonly WindowsArchitectureKind architecture;
        private readonly string primaryUuid;

        internal EngineChannelKind Choice { get; private set; }
        internal EngineChannelKind RecommendedKind { get; private set; }
        internal string RecommendationSummary { get; private set; }

        internal EngineChannelChoiceForm(string targetRoot, IList<GpuReading> gpus,
            WindowsArchitectureKind architecture)
            : this(targetRoot, gpus, architecture, null)
        {
        }

        internal EngineChannelChoiceForm(string targetRoot, IList<GpuReading> gpus,
            WindowsArchitectureKind architecture, string primaryUuid)
        {
            this.targetRoot = targetRoot ?? "";
            this.gpus = gpus;
            this.architecture = architecture;
            this.primaryUuid = primaryUuid ?? "";
            Choice = EngineChannelKind.Unknown;
            Text = UiLanguage.T("配置 Basalt · 选择引擎来源", "Basalt Setup · Choose engine source");
            ClientSize = new Size(640, 470);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = UiTheme.WindowBack;
            ForeColor = UiTheme.Ink(Color.FromArgb(235, 239, 244));
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(24, 16);
            title.Size = new Size(592, 30);
            title.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = UiTheme.Ink(Color.FromArgb(246, 248, 251));
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("选择引擎来源", "Choose engine source");
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.Location = new Point(26, 47);
            subtitle.Size = new Size(588, 32);
            subtitle.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = UiTheme.Ink(Color.FromArgb(126, 139, 153));
            subtitle.BackColor = Color.Transparent;
            subtitle.Text = UiLanguage.T(
                "将在线配置到空目录：" + targetRoot + "\n三个渠道共用同一向导；下载后都会配置对应的 Python 与 CUDA 环境。",
                "Provision into this empty folder: " + targetRoot +
                "\nAll three channels share this wizard and configure Python and CUDA after download.");
            Controls.Add(subtitle);

            EngineGpuRecommendationResult evaluation =
                EngineGpuRecommendation.Evaluate(gpus, architecture, primaryUuid);
            EngineChannelKind recommended = evaluation.Recommended;
            RecommendedKind = recommended;
            RecommendationSummary = EngineGpuRecommendation.Describe(
                evaluation, UiLanguage.English);
            CommunityEngineRelease ada = CommunityEngineCatalog.Find(EngineChannelKind.BasaltAda);
            CommunityEngineRelease rtx = CommunityEngineCatalog.Find(EngineChannelKind.BasaltRtx40);
            bool arm64 = architecture != WindowsArchitectureKind.X64;

            var recommendationLabel = new Label();
            recommendationLabel.AutoSize = false;
            recommendationLabel.Location = new Point(26, 83);
            recommendationLabel.Size = new Size(588, 22);
            recommendationLabel.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold, GraphicsUnit.Point);
            recommendationLabel.ForeColor = recommended == EngineChannelKind.Unknown
                ? UiTheme.Ink(Color.FromArgb(148, 160, 174))
                : Color.FromArgb(240, 180, 78);
            recommendationLabel.BackColor = Color.Transparent;
            recommendationLabel.Text = RecommendationSummary;
            Controls.Add(recommendationLabel);

            bool adaRecommended = recommended == EngineChannelKind.BasaltAda;
            bool rtxBackup = EngineGpuRecommendation.IsCommunityBackup(
                gpus, architecture, primaryUuid, EngineChannelKind.BasaltRtx40);
            officialRadio = AddOption(112, UiLanguage.T(
                "官方 Basalt（Blackwell）" + (recommended == EngineChannelKind.OfficialBlackwell ? " · 推荐" : ""),
                "Official Basalt (Blackwell)" + (recommended == EngineChannelKind.OfficialBlackwell ? " · Recommended" : "")),
                UiLanguage.T(
                    "仓库 jesdga95/basalt · 使用 MiniSign 签名清单校验，支持 x64 / ARM64。",
                    "Repo jesdga95/basalt · verified by signed release manifest, x64 / ARM64."));
            adaRadio = AddOption(168, UiLanguage.T(
                "Basalt-Ada · 第三方社区（RTX 40 系）" + (adaRecommended ? " · 推荐" : ""),
                "Basalt-Ada · third-party community (RTX 40)" + (adaRecommended ? " · Recommended" : "")),
                arm64 ? UiLanguage.T("ARM64 不提供社区 Windows x64 下载，请使用官方版或本地 ZIP。",
                    "Community Windows x64 downloads are unavailable on ARM64; use official or a local ZIP.")
                    : (ada == null ? UiLanguage.T("暂无已核验固定版本", "No verified pinned release")
                        : "KurrynDev13 · " + ada.Tag + " · Windows x64 · " +
                          Math.Round(ada.Size / 1048576.0, 1) + " MB · SHA-256"));
            rtxRadio = AddOption(224, UiLanguage.T(
                "Basalt-RTX40 · 第三方社区（RTX 40 系）" +
                (recommended == EngineChannelKind.BasaltRtx40 ? " · 推荐" :
                    (rtxBackup ? " · 备选" : "")),
                "Basalt-RTX40 · third-party community (RTX 40)" +
                (recommended == EngineChannelKind.BasaltRtx40 ? " · Recommended" :
                    (rtxBackup ? " · Backup" : ""))),
                arm64 ? UiLanguage.T("ARM64 不提供社区 Windows x64 下载，请使用官方版或本地 ZIP。",
                    "Community Windows x64 downloads are unavailable on ARM64; use official or a local ZIP.")
                    : (rtx == null ? UiLanguage.T("暂无已核验固定版本", "No verified pinned release")
                        : "FahadAlAlawi · " + rtx.Tag + " · Windows x64 · " +
                          Math.Round(rtx.Size / 1048576.0, 1) + " MB · SHA-256"));
            officialRadio.Checked = recommended == EngineChannelKind.OfficialBlackwell;
            adaRadio.Checked = recommended == EngineChannelKind.BasaltAda;
            rtxRadio.Checked = recommended == EngineChannelKind.BasaltRtx40;
            if (arm64)
            {
                adaRadio.Enabled = false;
                rtxRadio.Enabled = false;
            }
            if (ada == null) adaRadio.Enabled = false;
            if (rtx == null) rtxRadio.Enabled = false;

            detail = new Label();
            detail.AutoSize = false;
            detail.Location = new Point(26, 270);
            detail.Size = new Size(588, 128);
            detail.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            detail.ForeColor = UiTheme.Ink(Color.FromArgb(168, 180, 194));
            detail.BackColor = UiTheme.Surface(Color.FromArgb(18, 23, 31));
            detail.BorderStyle = BorderStyle.FixedSingle;
            detail.Text = DetailFor(selectedChoice());
            Controls.Add(detail);

            var ok = new FlatButton();
            ok.Text = UiLanguage.T("开始在线配置", "Provision online");
            ok.Location = new Point(416, 414);
            ok.Size = new Size(120, 32);
            ok.NormalBack = Color.FromArgb(240, 166, 58);
            ok.HoverBack = Color.FromArgb(248, 182, 82);
            ok.PressedBack = Color.FromArgb(214, 143, 42);
            ok.ForeColor = Color.FromArgb(18, 22, 28);
            ok.BorderColor = Color.FromArgb(240, 166, 58);
            ok.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Bold, GraphicsUnit.Point);
            ok.Enabled = recommended != EngineChannelKind.Unknown;
            ok.Click += delegate
            {
                Choice = selectedChoice();
                if (Choice == EngineChannelKind.Unknown) return;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(ok);

            EventHandler optionChanged = delegate
            {
                detail.Text = DetailFor(selectedChoice());
                ok.Enabled = selectedChoice() != EngineChannelKind.Unknown;
            };
            officialRadio.CheckedChanged += optionChanged;
            adaRadio.CheckedChanged += optionChanged;
            rtxRadio.CheckedChanged += optionChanged;

            var cancel = new FlatButton();
            cancel.Text = UiLanguage.T("取消", "Cancel");
            cancel.Location = new Point(548, 414);
            cancel.Size = new Size(68, 32);
            cancel.NormalBack = UiTheme.Surface(Color.FromArgb(29, 37, 46));
            cancel.HoverBack = UiTheme.Surface(Color.FromArgb(42, 53, 65));
            cancel.PressedBack = UiTheme.Surface(Color.FromArgb(23, 30, 38));
            cancel.ForeColor = UiTheme.Ink(Color.FromArgb(214, 224, 234));
            cancel.BorderColor = UiTheme.Border(Color.FromArgb(44, 55, 68));
            cancel.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        private RadioButton AddOption(int y, string title, string note)
        {
            var radio = new RadioButton();
            radio.AutoSize = false;
            radio.Location = new Point(26, y);
            radio.Size = new Size(588, 46);
            radio.Text = title + "\n" + note;
            radio.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            radio.ForeColor = UiTheme.Ink(Color.FromArgb(222, 229, 238));
            radio.BackColor = Color.Transparent;
            radio.UseVisualStyleBackColor = false;
            radio.Padding = new Padding(6, 2, 0, 0);
            Controls.Add(radio);
            return radio;
        }

        private EngineChannelKind selectedChoice()
        {
            if (officialRadio != null && officialRadio.Checked) return EngineChannelKind.OfficialBlackwell;
            if (adaRadio != null && adaRadio.Checked) return EngineChannelKind.BasaltAda;
            if (rtxRadio != null && rtxRadio.Checked) return EngineChannelKind.BasaltRtx40;
            return EngineChannelKind.Unknown;
        }

        private string DetailFor(EngineChannelKind kind)
        {
            string path = Path.Combine(targetRoot ?? "",
                kind == EngineChannelKind.OfficialBlackwell ? "（官方直接写入该目录 / written directly）" : "（解压为新子目录 / extracted into a new subfolder）");
            string text;
            CommunityEngineRelease release = CommunityEngineCatalog.Find(kind);
            if (kind == EngineChannelKind.OfficialBlackwell)
            {
                text = UiLanguage.T(
                    "官方 Basalt\n作者：jesdga95 · 仓库：github.com/jesdga95/basalt\n校验：官方签名清单 release.json + MiniSign + SHA-256\n保存位置：" + path + "\n保持官方自动更新与在线修复规则；不会触碰模型和已有配置。",
                    "Official Basalt\nAuthor: jesdga95 · Repo: github.com/jesdga95/basalt\nVerification: signed release.json + MiniSign + SHA-256\nLocation: " + path +
                    "\nOfficial auto-update and online repair rules stay unchanged; models and settings are untouched.");
            }
            else if (release == null)
            {
                text = UiLanguage.T("该渠道暂无已核验的固定版本，请改用本地 ZIP 导入。",
                    "No verified pinned release for this channel; import a local ZIP instead.");
            }
            else
            {
                text = (kind == EngineChannelKind.BasaltAda ? "Basalt-Ada" : "Basalt-RTX40") +
                    "\n" + UiLanguage.T("作者：", "Author: ") + release.Author +
                    " · " + UiLanguage.T("版本：", "Tag: ") + release.Tag +
                    " · " + WindowsArchitecture.Label(release.Architecture) +
                    "\n" + UiLanguage.T("仓库：", "Repo: ") + release.RepositoryUrl +
                    " · " + release.AssetName + " · " + release.Size + " bytes" +
                    "\nSHA-256: " + release.Sha256 +
                    "\n" + UiLanguage.T(
                        "第三方声明：社区构建并非官方 Basalt，不受官方 MiniSign 签名保护；仅做固定资产 SHA-256 完整性校验。下载后解压到：" + path + "，不会覆盖已有目录。",
                        "Third-party notice: community builds are not official Basalt and are not covered by MiniSign; only the pinned asset SHA-256 is verified. Extracts to: " + path + " without overwriting any existing folder.");
            }
            if (kind != EngineChannelKind.Unknown &&
                !EngineGpuRecommendation.IsChannelCompatible(gpus, architecture, primaryUuid, kind))
            {
                text += "\n" + UiLanguage.T(
                    "提示：当前显卡信息不足/算力待检测，或所选主卡与该渠道不兼容；可保持手动选择，但实际启动预检会拒绝不兼容主卡。",
                    "Note: GPU data is incomplete/pending, or the selected main card is incompatible with this channel; you may keep this manual choice, but launch preflight will reject an incompatible main card.");
            }
            return text;
        }

        internal static EngineChannelKind Ask(IWin32Window owner, string targetRoot,
            IList<GpuReading> gpus, WindowsArchitectureKind architecture)
        {
            return Ask(owner, targetRoot, gpus, architecture, null);
        }

        internal static EngineChannelKind Ask(IWin32Window owner, string targetRoot,
            IList<GpuReading> gpus, WindowsArchitectureKind architecture, string primaryUuid)
        {
            using (var form = new EngineChannelChoiceForm(targetRoot, gpus, architecture, primaryUuid))
            {
                return form.ShowDialog(owner) == DialogResult.OK
                    ? form.Choice : EngineChannelKind.Unknown;
            }
        }
    }

    /// <summary>
    /// One-time local package channel confirmation for packages whose probe
    /// output cannot distinguish the channel. The choice is saved for this
    /// root + exe identity only and never authenticates a package.
    /// </summary>
    internal sealed class EngineLocalChannelForm : ScaledForm
    {
        private readonly RadioButton officialRadio;
        private readonly RadioButton adaRadio;
        private readonly RadioButton rtxRadio;
        internal EngineChannelKind Choice { get; private set; }

        internal EngineLocalChannelForm(string root, string packageName)
        {
            Choice = EngineChannelKind.Unknown;
            Text = UiLanguage.T("确认本地引擎渠道", "Confirm local engine channel");
            ClientSize = new Size(560, 340);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = UiTheme.WindowBack;
            ForeColor = UiTheme.Ink(Color.FromArgb(235, 239, 244));
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(22, 16);
            title.Size = new Size(516, 30);
            title.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = UiTheme.Ink(Color.FromArgb(246, 248, 251));
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("无法自动区分这个引擎目录的渠道", "Could not auto-distinguish this engine folder's channel");
            Controls.Add(title);

            var note = new Label();
            note.AutoSize = false;
            note.Location = new Point(24, 50);
            note.Size = new Size(512, 66);
            note.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = UiTheme.Ink(Color.FromArgb(150, 162, 176));
            note.BackColor = Color.Transparent;
            note.Text = (packageName ?? "") + "\n" + root +
                "\n" + UiLanguage.T(
                    "请一次性确认渠道。该选择绑定当前目录与 exe 摘要，只控制兼容策略与预检，不是签名认证，也不会授予官方原位更新权限；切换目录或替换 exe 后旧选择失效。",
                    "Choose the channel once. This choice is bound to this folder and exe digest, only drives compatibility and preflight, is not signature authentication, and never grants official in-place updates. Switching folders or replacing the exe invalidates it.");
            Controls.Add(note);

            officialRadio = AddRadio(128, UiLanguage.T("官方 Basalt（Blackwell）", "Official Basalt (Blackwell)"));
            adaRadio = AddRadio(170, "Basalt-Ada");
            rtxRadio = AddRadio(212, "Basalt-RTX40");

            var ok = new FlatButton();
            ok.Text = UiLanguage.T("确认渠道", "Confirm");
            ok.Location = new Point(330, 286);
            ok.Size = new Size(110, 32);
            ok.NormalBack = Color.FromArgb(240, 166, 58);
            ok.HoverBack = Color.FromArgb(248, 182, 82);
            ok.PressedBack = Color.FromArgb(214, 143, 42);
            ok.ForeColor = Color.FromArgb(18, 22, 28);
            ok.BorderColor = Color.FromArgb(240, 166, 58);
            ok.Click += delegate
            {
                if (officialRadio.Checked) Choice = EngineChannelKind.OfficialBlackwell;
                else if (adaRadio.Checked) Choice = EngineChannelKind.BasaltAda;
                else if (rtxRadio.Checked) Choice = EngineChannelKind.BasaltRtx40;
                if (Choice == EngineChannelKind.Unknown) return;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(ok);

            var cancel = new FlatButton();
            cancel.Text = UiLanguage.T("取消", "Cancel");
            cancel.Location = new Point(452, 286);
            cancel.Size = new Size(72, 32);
            cancel.NormalBack = UiTheme.Surface(Color.FromArgb(29, 37, 46));
            cancel.HoverBack = UiTheme.Surface(Color.FromArgb(42, 53, 65));
            cancel.PressedBack = UiTheme.Surface(Color.FromArgb(23, 30, 38));
            cancel.ForeColor = UiTheme.Ink(Color.FromArgb(214, 224, 234));
            cancel.BorderColor = UiTheme.Border(Color.FromArgb(44, 55, 68));
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        private RadioButton AddRadio(int y, string text)
        {
            var radio = new RadioButton();
            radio.AutoSize = true;
            radio.Location = new Point(26, y);
            radio.Text = text;
            radio.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            radio.ForeColor = UiTheme.Ink(Color.FromArgb(222, 229, 238));
            radio.BackColor = Color.Transparent;
            radio.UseVisualStyleBackColor = true;
            Controls.Add(radio);
            return radio;
        }

        internal static EngineChannelKind Ask(IWin32Window owner, string root, string packageName)
        {
            using (var form = new EngineLocalChannelForm(root, packageName))
            {
                return form.ShowDialog(owner) == DialogResult.OK ? form.Choice : EngineChannelKind.Unknown;
            }
        }
    }

    internal enum OfficialRecoveryPromptChoice
    {
        None,
        ChooseZip,
        Download
    }

    internal sealed class OfficialRecoveryChoiceForm : ScaledForm
    {
        internal OfficialRecoveryPromptChoice Choice { get; private set; }
        private readonly FlatButton downloadButton;

        internal OfficialRecoveryChoiceForm(string root, string suggestedTag, string reason)
        {
            Choice = OfficialRecoveryPromptChoice.None;
            Text = UiLanguage.T("验证当前官方版本", "Verify current official version");
            ClientSize = new Size(620, 360);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = UiTheme.WindowBack;
            ForeColor = UiTheme.Ink(Color.FromArgb(235, 239, 244));
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(24, 16);
            title.Size = new Size(572, 30);
            title.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = UiTheme.Ink(Color.FromArgb(246, 248, 251));
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("恢复当前目录的官方更新资格", "Restore official updates for this folder");
            Controls.Add(title);

            var info = new Label();
            info.AutoSize = false;
            info.Location = new Point(26, 52);
            info.Size = new Size(568, 58);
            info.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            info.ForeColor = UiTheme.Ink(Color.FromArgb(150, 162, 176));
            info.BackColor = Color.Transparent;
            info.Text = (string.IsNullOrWhiteSpace(suggestedTag)
                    ? UiLanguage.T("当前版本：未探测到可用的官方版本号", "Detected version: no usable official version")
                    : UiLanguage.T("当前探测版本：" + suggestedTag, "Detected version: " + suggestedTag)) +
                "\n" + (root ?? "");
            Controls.Add(info);

            var note = new Label();
            note.AutoSize = false;
            note.Location = new Point(26, 116);
            note.Size = new Size(568, 184);
            note.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = UiTheme.Ink(Color.FromArgb(176, 188, 202));
            note.BackColor = UiTheme.Surface(Color.FromArgb(18, 23, 31));
            note.BorderStyle = BorderStyle.FixedSingle;
            note.Padding = new Padding(10);
            note.Text = (string.IsNullOrWhiteSpace(reason) ? "" : reason.Trim() + "\n\n") +
                UiLanguage.T(
                    "验证只读核对当前目录的 exe 与启动核心文件（serve 入口、依赖声明），不会修改引擎本体、模型或配置，也不会重新下载模型。" +
                    "验证通过后仅恢复当前目录的官方基线更新资格，真正升级前仍会再次确认。优先选择原版 ZIP；若联网下载同版完整包，会先显示版本、架构和大小并在确认后保存到隔离临时目录。",
                    "Verification compares the installed exe and core startup files (serve entry, dependency declarations) read-only without changing the engine body, models or configs, and never re-downloads models. " +
                    "Success only restores official update eligibility for this folder; real upgrades still ask for confirmation. Prefer the original ZIP; downloading the matching full package shows version, architecture and size first, requires confirmation, and uses an isolated temporary folder.");
            Controls.Add(note);

            var zip = MakeButton(UiLanguage.T("选择原版 ZIP…", "Choose original ZIP…"), 24, 314, 176, true);
            zip.Click += delegate
            {
                Choice = OfficialRecoveryPromptChoice.ChooseZip;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(zip);
            AcceptButton = zip;

            downloadButton = MakeButton(
                UiLanguage.T("下载同版官方包…", "Download matching package…"),
                214, 314, 196, false);
            downloadButton.Enabled = !string.IsNullOrWhiteSpace(suggestedTag);
            downloadButton.Click += delegate
            {
                if (string.IsNullOrWhiteSpace(suggestedTag)) return;
                Choice = OfficialRecoveryPromptChoice.Download;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(downloadButton);

            var cancel = MakeButton(UiLanguage.T("保持现状", "Keep current"), 524, 314, 72, false);
            cancel.Click += delegate
            {
                Choice = OfficialRecoveryPromptChoice.None;
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);
            CancelButton = cancel;
        }

        private FlatButton MakeButton(string text, int x, int y, int width, bool primary)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 32);
            if (primary)
            {
                button.NormalBack = Color.FromArgb(240, 166, 58);
                button.HoverBack = Color.FromArgb(248, 182, 82);
                button.PressedBack = Color.FromArgb(214, 143, 42);
                button.ForeColor = Color.FromArgb(18, 22, 28);
                button.BorderColor = Color.FromArgb(240, 166, 58);
                button.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Bold, GraphicsUnit.Point);
            }
            else
            {
                button.NormalBack = UiTheme.Surface(Color.FromArgb(29, 37, 46));
                button.HoverBack = UiTheme.Surface(Color.FromArgb(42, 53, 65));
                button.PressedBack = UiTheme.Surface(Color.FromArgb(23, 30, 38));
                button.ForeColor = UiTheme.Ink(Color.FromArgb(214, 224, 234));
                button.BorderColor = UiTheme.Border(Color.FromArgb(44, 55, 68));
                button.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            }
            return button;
        }

        internal static OfficialRecoveryPromptChoice Ask(IWin32Window owner, string root,
            string suggestedTag, string reason)
        {
            using (var form = new OfficialRecoveryChoiceForm(root, suggestedTag, reason))
            {
                return form.ShowDialog(owner) == DialogResult.OK
                    ? form.Choice : OfficialRecoveryPromptChoice.None;
            }
        }
    }

    internal sealed class OfficialRecoveryDownloadConfirmForm : ScaledForm
    {
        internal OfficialRecoveryDownloadConfirmForm(string tag, BasaltReleaseAsset asset)
        {
            Text = UiLanguage.T("确认下载官方同版包", "Confirm matching official package download");
            ClientSize = new Size(560, 310);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = UiTheme.WindowBack;
            ForeColor = UiTheme.Ink(Color.FromArgb(235, 239, 244));
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(22, 16);
            title.Size = new Size(516, 30);
            title.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = UiTheme.Ink(Color.FromArgb(246, 248, 251));
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("确认下载官方同版完整包？", "Download the matching official package?");
            Controls.Add(title);

            string sizeText = asset == null ? "?" : Math.Round(asset.Size / 1048576.0, 1).ToString("0.0") +
                " MB (" + asset.Size + " bytes)";
            var detail = new Label();
            detail.AutoSize = false;
            detail.Location = new Point(24, 54);
            detail.Size = new Size(512, 164);
            detail.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            detail.ForeColor = UiTheme.Ink(Color.FromArgb(176, 188, 202));
            detail.BackColor = UiTheme.Surface(Color.FromArgb(18, 23, 31));
            detail.BorderStyle = BorderStyle.FixedSingle;
            detail.Padding = new Padding(10);
            detail.Text = UiLanguage.T("版本：", "Version: ") + (tag ?? "") + "\n" +
                UiLanguage.T("架构：", "Architecture: ") +
                WindowsArchitecture.Label(asset == null ? WindowsArchitectureKind.Unknown : asset.Architecture) + "\n" +
                UiLanguage.T("文件名：", "File: ") + (asset == null ? "" : asset.FileName) + "\n" +
                UiLanguage.T("下载大小：", "Download size: ") + sizeText + "\n\n" +
                UiLanguage.T(
                    "下载只保存到隔离临时目录，用于只读核对，不会自动安装旧包，也不会改动引擎本体、模型、配置或当前运行服务。核对通过后仍会再次检查可用更新。",
                    "The download is saved only to an isolated temporary folder for a read-only comparison. It never installs the old package automatically and never changes the engine body, models, configs or running services. Available updates are checked again after verification.");
            Controls.Add(detail);

            var ok = new FlatButton();
            ok.Text = UiLanguage.T("确认下载并验证", "Download and verify");
            ok.Location = new Point(334, 262);
            ok.Size = new Size(136, 32);
            ok.NormalBack = Color.FromArgb(240, 166, 58);
            ok.HoverBack = Color.FromArgb(248, 182, 82);
            ok.PressedBack = Color.FromArgb(214, 143, 42);
            ok.ForeColor = Color.FromArgb(18, 22, 28);
            ok.BorderColor = Color.FromArgb(240, 166, 58);
            ok.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Bold, GraphicsUnit.Point);
            ok.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(ok);
            AcceptButton = ok;

            var cancel = new FlatButton();
            cancel.Text = UiLanguage.T("取消", "Cancel");
            cancel.Location = new Point(480, 262);
            cancel.Size = new Size(60, 32);
            cancel.NormalBack = UiTheme.Surface(Color.FromArgb(29, 37, 46));
            cancel.HoverBack = UiTheme.Surface(Color.FromArgb(42, 53, 65));
            cancel.PressedBack = UiTheme.Surface(Color.FromArgb(23, 30, 38));
            cancel.ForeColor = UiTheme.Ink(Color.FromArgb(214, 224, 234));
            cancel.BorderColor = UiTheme.Border(Color.FromArgb(44, 55, 68));
            cancel.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);
            CancelButton = cancel;
        }

        internal static bool Ask(IWin32Window owner, string tag, BasaltReleaseAsset asset)
        {
            using (var form = new OfficialRecoveryDownloadConfirmForm(tag, asset))
            {
                return form.ShowDialog(owner) == DialogResult.OK;
            }
        }
    }
}