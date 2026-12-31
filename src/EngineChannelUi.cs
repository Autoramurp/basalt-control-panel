using System;
using System.Collections.Generic;
using System.Drawing;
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
            WindowsArchitectureKind architecture, EngineChannelKind kind = EngineChannelKind.BasaltAda)
        {
            return GpuInfo.CommunityMainEligible(gpu, kind, architecture);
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
                else if (IsCommunityCompatible(explicitPrimary, architecture, EngineChannelKind.BasaltAmpere))
                {
                    result.State = EngineGpuRecommendationState.Recommended;
                    result.Recommended = EngineChannelKind.BasaltAmpere;
                    result.Backup = EngineChannelKind.BasaltAmpereNext;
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
            GpuReading firstSm86 = null;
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
                else if (firstSm86 == null && IsCommunityCompatible(gpu, architecture, EngineChannelKind.BasaltAmpere))
                    firstSm86 = gpu;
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
            if (firstSm86 != null)
            {
                result.State = EngineGpuRecommendationState.Recommended;
                result.Recommended = EngineChannelKind.BasaltAmpere;
                result.Backup = EngineChannelKind.BasaltAmpereNext;
                result.Primary = firstSm86;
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
            if (!EngineChannelSnapshot.IsCommunityKind(kind))
            {
                return false;
            }
            return Evaluate(gpus, architecture, primaryUuid).Recommended == kind;
        }

        internal static bool IsCommunityBackup(IList<GpuReading> gpus,
            WindowsArchitectureKind architecture, string primaryUuid, EngineChannelKind kind)
        {
            if (kind != EngineChannelKind.BasaltRtx40 && kind != EngineChannelKind.BasaltAmpereNext)
                return false;
            EngineGpuRecommendationResult result = Evaluate(gpus, architecture, primaryUuid);
            return result.Backup == kind &&
                ((kind == EngineChannelKind.BasaltRtx40 && result.Recommended == EngineChannelKind.BasaltAda) ||
                 (kind == EngineChannelKind.BasaltAmpereNext && result.Recommended == EngineChannelKind.BasaltAmpere));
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
            if (EngineChannelSnapshot.IsCommunityKind(kind))
            {
                if (explicitPrimary != null)
                    return IsCommunityCompatible(explicitPrimary, architecture, kind);
                for (int i = 0; i < valid.Count; i++)
                {
                    if (IsCommunityCompatible(valid[i], architecture, kind)) return true;
                }
                return false;
            }
            return false;
        }

        internal static string Describe(EngineGpuRecommendationResult result, bool english)
        {
            if (result == null) return "";
            if (result.State == EngineGpuRecommendationState.Pending)
                return english ? "Couldn’t identify your GPU. Choose a version manually."
                    : "无法识别显卡，请手动选择版本。";
            string name = result.Primary == null ? "" : (result.Primary.Name ?? "").Trim();
            if (result.State == EngineGpuRecommendationState.NoCompatible)
                return (name.Length == 0 ? "" : name + " · ") +
                    (english ? "No compatible version found." : "没有适合这张显卡的版本。");
            if (name.Length > 0) return (english ? "GPU   " : "显卡   ") + name;
            return english ? "A compatible version is selected." : "已选中适合你的版本。";
        }
    }

    /// <summary>
    /// Empty-directory online provisioning source chooser. Four channels
    /// share the same wizard; only the first install needs an explicit
    /// source decision. UI follows light/dark theme, bilingual labels and
    /// DPI scaling through ScaledForm.
    /// </summary>
    internal sealed class EngineChannelChoiceForm : ScaledForm
    {
        private readonly RadioButton officialRadio;
        private readonly RadioButton ampereRadio;
        private readonly RadioButton ampereNextRadio;
        private readonly RadioButton adaRadio;
        private readonly RadioButton rtxRadio;
        private readonly Label detail;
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
            this.gpus = gpus;
            this.architecture = architecture;
            this.primaryUuid = primaryUuid ?? "";
            Choice = EngineChannelKind.Unknown;
            Text = UiLanguage.T("配置 Basalt · 选择引擎版本", "Basalt Setup · Choose an engine version");
            ClientSize = new Size(540, 496);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(24, 14);
            title.Size = new Size(492, 28);
            title.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("选择引擎版本", "Choose an engine version");
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.Location = new Point(26, 434);
            subtitle.Size = new Size(270, 40);
            subtitle.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = DashboardPalette.Muted;
            subtitle.BackColor = Color.Transparent;
            subtitle.TextAlign = ContentAlignment.MiddleLeft;
            subtitle.UseMnemonic = false;
            subtitle.AutoEllipsis = true;
            subtitle.Text = UiLanguage.T("安装位置   ", "Install to   ") + targetRoot;
            Controls.Add(subtitle);

            EngineGpuRecommendationResult evaluation =
                EngineGpuRecommendation.Evaluate(gpus, architecture, primaryUuid);
            EngineChannelKind recommended = evaluation.Recommended;
            RecommendedKind = recommended;
            RecommendationSummary = EngineGpuRecommendation.Describe(
                evaluation, UiLanguage.English);
            CommunityEngineRelease ada = CommunityEngineCatalog.Find(EngineChannelKind.BasaltAda);
            CommunityEngineRelease rtx = CommunityEngineCatalog.Find(EngineChannelKind.BasaltRtx40);
            CommunityEngineRelease ampere = CommunityEngineCatalog.Find(EngineChannelKind.BasaltAmpere);
            CommunityEngineRelease ampereNext = CommunityEngineCatalog.Find(EngineChannelKind.BasaltAmpereNext);
            bool arm64 = architecture != WindowsArchitectureKind.X64;

            var recommendationLabel = new Label();
            recommendationLabel.AutoSize = false;
            recommendationLabel.Location = new Point(26, 48);
            recommendationLabel.Size = new Size(490, 24);
            recommendationLabel.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold, GraphicsUnit.Point);
            recommendationLabel.ForeColor = recommended == EngineChannelKind.Unknown
                ? DashboardPalette.Muted
                : DashboardPalette.Accent;
            recommendationLabel.BackColor = Color.Transparent;
            recommendationLabel.AutoEllipsis = true;
            recommendationLabel.UseMnemonic = false;
            recommendationLabel.Text = RecommendationSummary;
            Controls.Add(recommendationLabel);

            bool adaRecommended = recommended == EngineChannelKind.BasaltAda;
            bool rtxBackup = EngineGpuRecommendation.IsCommunityBackup(
                gpus, architecture, primaryUuid, EngineChannelKind.BasaltRtx40);
            bool ampereNextBackup = EngineGpuRecommendation.IsCommunityBackup(
                gpus, architecture, primaryUuid, EngineChannelKind.BasaltAmpereNext);
            officialRadio = AddOption(82, UiLanguage.T("Basalt 官方版", "Official Basalt"),
                UiLanguage.T("适合 RTX 50 系等 Blackwell 显卡", "For RTX 50 series and other Blackwell GPUs"),
                recommended == EngineChannelKind.OfficialBlackwell, false);
            adaRadio = AddOption(144, "Basalt-Ada",
                CommunityNote(ada, arm64), adaRecommended, false);
            rtxRadio = AddOption(206, "Basalt-RTX40",
                CommunityNote(rtx, arm64), false, rtxBackup);
            ampereRadio = AddOption(268, "Basalt-Ampere", CommunityNote(ampere, arm64),
                recommended == EngineChannelKind.BasaltAmpere, false);
            ampereNextRadio = AddOption(330, "Basalt-Ampere-Next", CommunityNote(ampereNext, arm64),
                recommended == EngineChannelKind.BasaltAmpereNext, ampereNextBackup);
            ampereRadio.Enabled = !arm64 && ampere != null;
            ampereNextRadio.Enabled = !arm64 && ampereNext != null;
            ampereRadio.Checked = recommended == EngineChannelKind.BasaltAmpere;
            ampereNextRadio.Checked = recommended == EngineChannelKind.BasaltAmpereNext;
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
            detail.Location = new Point(26, 396);
            detail.Size = new Size(490, 26);
            detail.Font = new Font("Microsoft YaHei UI", 8.3F, FontStyle.Regular, GraphicsUnit.Point);
            detail.ForeColor = UiTheme.Ink(Color.FromArgb(168, 180, 194));
            detail.BackColor = Color.Transparent;
            detail.Name = "engineDetail";
            detail.UseMnemonic = false;
            detail.TextAlign = ContentAlignment.MiddleLeft;
            detail.Text = DetailFor(selectedChoice());
            Controls.Add(detail);

            var ok = new FlatButton();
            ok.Text = UiLanguage.T("下载并安装", "Download");
            ok.Location = new Point(304, 438);
            ok.Size = new Size(120, 32);
            ok.B3Variant = B3ButtonVariant.Primary;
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
            ampereRadio.CheckedChanged += optionChanged;
            ampereNextRadio.CheckedChanged += optionChanged;
            adaRadio.CheckedChanged += optionChanged;
            rtxRadio.CheckedChanged += optionChanged;

            var cancel = new FlatButton();
            cancel.Text = UiLanguage.T("取消", "Cancel");
            cancel.Location = new Point(448, 438);
            cancel.Size = new Size(68, 32);
            cancel.B3Variant = B3ButtonVariant.Secondary;
            cancel.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);
            AcceptButton = ok;
            CancelButton = cancel;
        }

        private RadioButton AddOption(int y, string title, string note, bool recommended, bool backup)
        {
            var radio = new EngineOption(title, note, recommended, backup);
            radio.Location = new Point(24, y);
            radio.Size = new Size(492, 56);
            Controls.Add(radio);
            return radio;
        }

        private sealed class EngineOption : RadioButton
        {
            private readonly string title, note, badge;
            private readonly bool recommended;
            private bool hover;

            internal EngineOption(string title, string note, bool recommended, bool backup)
            {
                this.title = title;
                this.note = note;
                this.recommended = recommended;
                badge = recommended ? UiLanguage.T("推荐", "Recommended") :
                    backup ? UiLanguage.T("备选", "Backup") : "";
                Text = (title + " " + badge).TrimEnd() + "\n" + note;
                AccessibleName = Text;
                AutoSize = false;
                DoubleBuffered = true;
                SetStyle(ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
                BackColor = Color.Transparent;
                Cursor = Cursors.Hand;
                Font = new Font("Microsoft YaHei UI", 9.4F, FontStyle.Bold);
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
            protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float scale = Height / 60f;
                Func<int,int> px = v => (int)Math.Round(v * scale);
                Color accent = DashboardPalette.Accent;
                Color muted = DashboardPalette.Muted;
                Color ink = !Enabled ? muted : DashboardPalette.Ink;
                Color fill = Checked ? DashboardPalette.SelectionBack
                    : (hover ? DashboardPalette.ButtonHoverBack : DashboardPalette.CardBack);
                Color edge = Checked
                    ? DashboardPalette.SelectionEdge
                    : hover ? DashboardPalette.Stroke : DashboardPalette.Line;
                using (var path = CardPanel.RoundRect(new Rectangle(px(1),px(1),Width-px(2),Height-px(2)),px(6)))
                using (var brush = new SolidBrush(fill))
                using (var pen = new Pen(edge, Math.Max(1f,scale)))
                {
                    g.FillPath(brush,path);
                    g.DrawPath(pen,path);
                }
                using (var pen = new Pen(Checked ? ink : muted, 1.4f*scale))
                    g.DrawEllipse(pen,px(16),px(23),px(14),px(14));
                if (Checked)
                    using (var dot = new SolidBrush(DashboardPalette.PrimaryFill))
                        g.FillEllipse(dot,px(19),px(26),px(8),px(8));
                var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(g,title,Font,new Rectangle(px(44),px(8),Width-px(170),px(23)),ink,flags);
                using (var small = new Font(Font.FontFamily,Font.Size * .86f,FontStyle.Regular,Font.Unit))
                {
                    TextRenderer.DrawText(g,note,small,new Rectangle(px(44),px(30),Width-px(172),px(21)),muted,flags);
                    if (badge.Length == 0) return;
                    int w = TextRenderer.MeasureText(g,badge,small,new Size(Width,Height),TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width + px(18);
                    var rect = new Rectangle(Width-px(16)-w,px(19),w,px(22));
                    Color tone = recommended ? accent : muted;
                    using (var pill = CardPanel.RoundRect(rect,px(11)))
                    using (var tint = new SolidBrush(recommended ? DashboardPalette.SelectionBack : DashboardPalette.Track))
                        g.FillPath(tint,pill);
                    TextRenderer.DrawText(g,badge,small,rect,tone,flags | TextFormatFlags.HorizontalCenter);
                }
            }
        }

        private EngineChannelKind selectedChoice()
        {
            if (officialRadio != null && officialRadio.Checked) return EngineChannelKind.OfficialBlackwell;
            if (ampereRadio != null && ampereRadio.Checked) return EngineChannelKind.BasaltAmpere;
            if (ampereNextRadio != null && ampereNextRadio.Checked) return EngineChannelKind.BasaltAmpereNext;
            if (adaRadio != null && adaRadio.Checked) return EngineChannelKind.BasaltAda;
            if (rtxRadio != null && rtxRadio.Checked) return EngineChannelKind.BasaltRtx40;
            return EngineChannelKind.Unknown;
        }

        private static string CommunityNote(CommunityEngineRelease release, bool arm64)
        {
            if (arm64) return UiLanguage.T("此版本仅支持 Windows x64。", "Windows x64 only.");
            if (release == null) return UiLanguage.T("暂无可下载的版本。", "No download available.");
            if (release.Channel == EngineChannelKind.BasaltAmpere)
                return UiLanguage.T("社区版  ·  RTX 30 系 / RTX A3000（sm_86），上游 v0.11", "Community  ·  RTX 30 / RTX A3000 (sm_86), upstream v0.11");
            if (release.Channel == EngineChannelKind.BasaltAmpereNext)
                return UiLanguage.T("社区版  ·  RTX 30/40 系（独立分支，内置 CUDA 13）", "Community build  ·  RTX 30/40 series (independent fork, CUDA 13)");
            return UiLanguage.T("社区版  ·  适合 RTX 40 系", "Community build  ·  RTX 40 series");
        }

        private string DetailFor(EngineChannelKind kind)
        {
            if (kind == EngineChannelKind.Unknown)
                return UiLanguage.T("选择版本后才能继续。", "Select a version to continue.");
            if (!EngineGpuRecommendation.IsChannelCompatible(gpus, architecture, primaryUuid, kind))
                return UiLanguage.T("如果显卡与此版本不兼容，安装后也无法启动。",
                    "This version won’t run on an incompatible GPU.");
            return kind == EngineChannelKind.OfficialBlackwell
                ? UiLanguage.T("官方版支持自动更新和在线修复；配置后模型库将按引擎版本校验模型兼容性。", "Official build supports auto-updates and repair; Model Library validates compatibility against it.")
                : UiLanguage.T("社区版由第三方提供，支持在线更新该版本；配置后模型库将结合引擎版本校验兼容性。",
                    "Third-party community build with online updates; Model Library validates compatibility against it.");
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
                return form.ShowDialog(UiPrompt.TopOwner(owner)) == DialogResult.OK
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
        private readonly RadioButton ampereRadio;
        private readonly RadioButton ampereNextRadio;
        private readonly RadioButton adaRadio;
        private readonly RadioButton rtxRadio;
        internal EngineChannelKind Choice { get; private set; }

        internal EngineLocalChannelForm(string root, string packageName)
        {
            Choice = EngineChannelKind.Unknown;
            Text = UiLanguage.T("确认本地引擎渠道", "Confirm local engine channel");
            ClientSize = new Size(560, 416);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(22, 16);
            title.Size = new Size(516, 30);
            title.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("无法自动区分这个引擎目录的渠道", "Could not auto-distinguish this engine folder's channel");
            Controls.Add(title);

            var note = new Label();
            note.AutoSize = false;
            note.Location = new Point(24, 50);
            note.Size = new Size(512, 66);
            note.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = DashboardPalette.Muted;
            note.BackColor = Color.Transparent;
            note.Text = (packageName ?? "") + "\n" + root +
                "\n" + UiLanguage.T(
                    "请一次性确认渠道。该选择绑定当前目录与 exe 摘要，只控制兼容策略与预检，不是签名认证，也不会授予官方原位更新权限；切换目录或替换 exe 后旧选择失效。",
                    "Choose the channel once. This choice is bound to this folder and exe digest, only drives compatibility and preflight, is not signature authentication, and never grants official in-place updates. Switching folders or replacing the exe invalidates it.");
            Controls.Add(note);

            officialRadio = AddRadio(124, UiLanguage.T("官方 Basalt（Blackwell）", "Official Basalt (Blackwell)"));
            adaRadio = AddRadio(160, "Basalt-Ada");
            rtxRadio = AddRadio(196, "Basalt-RTX40");
            ampereRadio = AddRadio(232, "Basalt-Ampere (RTX 30)");
            ampereNextRadio = AddRadio(268, "Basalt-Ampere-Next (RTX 30/40)");

            var ok = new FlatButton();
            ok.Text = UiLanguage.T("确认渠道", "Confirm");
            ok.Location = new Point(330, 362);
            ok.Size = new Size(110, 32);
            ok.B3Variant = B3ButtonVariant.Primary;
            ok.Click += delegate
            {
                if (officialRadio.Checked) Choice = EngineChannelKind.OfficialBlackwell;
                else if (ampereRadio.Checked) Choice = EngineChannelKind.BasaltAmpere;
                else if (ampereNextRadio.Checked) Choice = EngineChannelKind.BasaltAmpereNext;
                else if (adaRadio.Checked) Choice = EngineChannelKind.BasaltAda;
                else if (rtxRadio.Checked) Choice = EngineChannelKind.BasaltRtx40;
                if (Choice == EngineChannelKind.Unknown) return;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(ok);

            var cancel = new FlatButton();
            cancel.Text = UiLanguage.T("取消", "Cancel");
            cancel.Location = new Point(452, 362);
            cancel.Size = new Size(72, 32);
            cancel.B3Variant = B3ButtonVariant.Secondary;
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
                return form.ShowDialog(UiPrompt.TopOwner(owner)) == DialogResult.OK ? form.Choice : EngineChannelKind.Unknown;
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
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(24, 16);
            title.Size = new Size(572, 30);
            title.Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("恢复当前目录的官方更新资格", "Restore official updates for this folder");
            Controls.Add(title);

            var info = new Label();
            info.AutoSize = false;
            info.Location = new Point(26, 52);
            info.Size = new Size(568, 58);
            info.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular, GraphicsUnit.Point);
            info.ForeColor = DashboardPalette.Muted;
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
            note.ForeColor = DashboardPalette.Text;
            note.BackColor = DashboardPalette.CardBack;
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
            button.B3Variant = primary ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 8.4F,
                primary ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            return button;
        }

        internal static OfficialRecoveryPromptChoice Ask(IWin32Window owner, string root,
            string suggestedTag, string reason)
        {
            using (var form = new OfficialRecoveryChoiceForm(root, suggestedTag, reason))
            {
                return form.ShowDialog(UiPrompt.TopOwner(owner)) == DialogResult.OK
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
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(22, 16);
            title.Size = new Size(516, 30);
            title.Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = DashboardPalette.Ink;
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
            detail.ForeColor = DashboardPalette.Text;
            detail.BackColor = DashboardPalette.CardBack;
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
            ok.B3Variant = B3ButtonVariant.Primary;
            ok.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Bold, GraphicsUnit.Point);
            ok.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(ok);
            AcceptButton = ok;

            var cancel = new FlatButton();
            cancel.Text = UiLanguage.T("取消", "Cancel");
            cancel.Location = new Point(480, 262);
            cancel.Size = new Size(60, 32);
            cancel.B3Variant = B3ButtonVariant.Secondary;
            cancel.Font = new Font("Microsoft YaHei UI", 8.4F, FontStyle.Regular, GraphicsUnit.Point);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);
            CancelButton = cancel;
        }

        internal static bool Ask(IWin32Window owner, string tag, BasaltReleaseAsset asset)
        {
            using (var form = new OfficialRecoveryDownloadConfirmForm(tag, asset))
            {
                return form.ShowDialog(UiPrompt.TopOwner(owner)) == DialogResult.OK;
            }
        }
    }
}
