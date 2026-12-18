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
            ClientSize = new Size(540, 396);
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
            title.Size = new Size(492, 30);
            title.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = UiTheme.Ink(Color.FromArgb(246, 248, 251));
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("选择引擎版本", "Choose an engine version");
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.Location = new Point(26, 331);
            subtitle.Size = new Size(270, 40);
            subtitle.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = UiTheme.Ink(Color.FromArgb(126, 139, 153));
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
            bool arm64 = architecture != WindowsArchitectureKind.X64;

            var recommendationLabel = new Label();
            recommendationLabel.AutoSize = false;
            recommendationLabel.Location = new Point(26, 52);
            recommendationLabel.Size = new Size(490, 26);
            recommendationLabel.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold, GraphicsUnit.Point);
            recommendationLabel.ForeColor = recommended == EngineChannelKind.Unknown
                ? UiTheme.Ink(Color.FromArgb(148, 160, 174))
                : Color.FromArgb(240, 180, 78);
            recommendationLabel.BackColor = Color.Transparent;
            recommendationLabel.AutoEllipsis = true;
            recommendationLabel.UseMnemonic = false;
            recommendationLabel.Text = RecommendationSummary;
            Controls.Add(recommendationLabel);

            bool adaRecommended = recommended == EngineChannelKind.BasaltAda;
            bool rtxBackup = EngineGpuRecommendation.IsCommunityBackup(
                gpus, architecture, primaryUuid, EngineChannelKind.BasaltRtx40);
            officialRadio = AddOption(90, UiLanguage.T("Basalt 官方版", "Official Basalt"),
                UiLanguage.T("适合 RTX 50 系等 Blackwell 显卡", "For RTX 50 series and other Blackwell GPUs"),
                recommended == EngineChannelKind.OfficialBlackwell, false);
            adaRadio = AddOption(158, "Basalt-Ada",
                CommunityNote(ada, arm64), adaRecommended, false);
            rtxRadio = AddOption(226, "Basalt-RTX40",
                CommunityNote(rtx, arm64), false, rtxBackup);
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
            detail.Location = new Point(26, 293);
            detail.Size = new Size(490, 25);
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
            ok.Location = new Point(304, 334);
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
            cancel.Location = new Point(448, 334);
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

        private RadioButton AddOption(int y, string title, string note, bool recommended, bool backup)
        {
            var radio = new EngineOption(title, note, recommended, backup);
            radio.Location = new Point(24, y);
            radio.Size = new Size(492, 60);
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
                bool light = UiTheme.IsLight;
                Color accent = light ? Color.FromArgb(158,86,8) : Color.FromArgb(247,179,78);
                Color muted = light ? Color.FromArgb(84,96,111) : Color.FromArgb(165,178,194);
                Color ink = !Enabled ? muted : light ? Color.FromArgb(28,36,46) : Color.FromArgb(240,244,249);
                Color fill = Checked ? (light ? Color.FromArgb(255,247,231) : Color.FromArgb(40,34,26))
                    : UiTheme.Surface(hover ? Color.FromArgb(31,40,51) : Color.FromArgb(20,26,34));
                Color edge = Checked || (Focused && ShowFocusCues) ? accent :
                    hover ? muted : UiTheme.Border(Color.FromArgb(45,55,69));
                using (var path = CardPanel.RoundRect(new Rectangle(px(1),px(1),Width-px(2),Height-px(2)),px(11)))
                using (var brush = new SolidBrush(fill))
                using (var pen = new Pen(edge, Math.Max(1f,scale * (Focused && ShowFocusCues ? 2 : 1))))
                {
                    g.FillPath(brush,path);
                    g.DrawPath(pen,path);
                }
                using (var pen = new Pen(Checked ? accent : muted, 1.4f*scale))
                    g.DrawEllipse(pen,px(16),px(23),px(14),px(14));
                if (Checked)
                    using (var dot = new SolidBrush(accent))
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
                    using (var tint = new SolidBrush(Color.FromArgb(30,tone)))
                        g.FillPath(tint,pill);
                    TextRenderer.DrawText(g,badge,small,rect,tone,flags | TextFormatFlags.HorizontalCenter);
                }
            }
        }

        private EngineChannelKind selectedChoice()
        {
            if (officialRadio != null && officialRadio.Checked) return EngineChannelKind.OfficialBlackwell;
            if (adaRadio != null && adaRadio.Checked) return EngineChannelKind.BasaltAda;
            if (rtxRadio != null && rtxRadio.Checked) return EngineChannelKind.BasaltRtx40;
            return EngineChannelKind.Unknown;
        }

        private static string CommunityNote(CommunityEngineRelease release, bool arm64)
        {
            if (arm64) return UiLanguage.T("此版本仅支持 Windows x64。", "Windows x64 only.");
            if (release == null) return UiLanguage.T("暂无可下载的版本。", "No download available.");
            return UiLanguage.T("社区版  ·  适合 RTX 40 系", "Community build  ·  RTX 40 series") +
                "  ·  " + Math.Round(release.Size / 1048576.0, 1) + " MB";
        }

        private string DetailFor(EngineChannelKind kind)
        {
            if (kind == EngineChannelKind.Unknown)
                return UiLanguage.T("选择版本后才能继续。", "Select a version to continue.");
            if (!EngineGpuRecommendation.IsChannelCompatible(gpus, architecture, primaryUuid, kind))
                return UiLanguage.T("如果显卡与此版本不兼容，安装后也无法启动。",
                    "This version won’t run on an incompatible GPU.");
            return kind == EngineChannelKind.OfficialBlackwell
                ? UiLanguage.T("官方版支持自动更新和在线修复。", "The official version supports automatic updates and online repair.")
                : UiLanguage.T("社区版由第三方提供，后续只检查该版本的更新。", "Updates come from this community project only.");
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
