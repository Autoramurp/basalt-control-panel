using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Centered, modal failure notice. The user must close it before continuing.
    /// Layout is recomputed after every DPI change so each text block gets the
    /// height its scaled font really needs instead of leaving empty bands.
    /// </summary>
    internal sealed class StartupFailureDialog : ScaledForm
    {
        private const int DesignWidth = 470;
        private const int TextLeft = 22;
        private const int TextWidth = 426;

        internal event EventHandler LogRequested;

        private readonly Label titleLabel;
        private readonly Label subtitleLabel;
        private readonly Label hardwareLabel;
        private readonly Label causeLabel;
        private readonly Label adviceLabel;
        private readonly Label logNote;
        private readonly FlatButton logButton;
        private readonly FlatButton okButton;

        internal StartupFailureDialog(StartupFailure failure)
        {
            Text = "Basalt 控制台 · " + (failure == null ? "启动失败" : failure.Title);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            // A failure notice must be what the user sees first; another app or
            // the main window stealing focus used to hide it behind them.
            TopMost = true;
            BackColor = Color.FromArgb(12, 16, 22);
            ForeColor = Color.FromArgb(235, 239, 244);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            try
            {
                Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            var accent = new Panel();
            accent.Dock = DockStyle.Top;
            accent.Height = 3;
            accent.BackColor = Color.FromArgb(224, 132, 132);
            Controls.Add(accent);

            string title = failure == null ? "启动失败" : failure.Title;
            string who = failure == null ? "" : failure.Model;
            string ctx = failure == null ? "" : failure.Context;
            string subtitle = (string.IsNullOrWhiteSpace(who) ? "" : who) +
                (string.IsNullOrWhiteSpace(ctx) ? "" : (who.Length > 0 ? " · " : "") + ctx);
            string cause = failure == null ? "" : failure.Cause;
            var adviceText = new StringBuilder();
            if (failure != null)
            {
                int count = Math.Min(3, failure.Advice.Count);
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) adviceText.Append('\n');
                    adviceText.Append("· " + failure.Advice[i]);
                }
            }

            titleLabel = AddLabel(this, title, 16F, true, Color.FromArgb(246, 248, 251));
            subtitleLabel = AddLabel(this, subtitle, 8F, false, Color.FromArgb(201, 161, 96));
            hardwareLabel = AddLabel(this, HardwareLine(), 7.4F, false, Color.FromArgb(126, 139, 153));
            causeLabel = AddLabel(this, cause, 9.6F, false, Color.FromArgb(242, 226, 226));
            adviceLabel = AddLabel(this, adviceText.ToString(), 8.4F, false,
                Color.FromArgb(178, 191, 204));
            logNote = AddLabel(this, "原因与建议已写入运行日志（配置向导左下角“运行日志”）。",
                7.2F, false, Color.FromArgb(126, 139, 153));

            logButton = MakeButton(this, "查看日志", false);
            logButton.Click += delegate
            {
                if (LogRequested != null) LogRequested(this, EventArgs.Empty);
            };

            okButton = MakeButton(this, "知道了", true);
            okButton.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };

            LayoutContent(1f);
        }

        protected override void OnUiScaleApplied()
        {
            LayoutContent(EffectiveScale <= 0 ? 1f : EffectiveScale);
        }

        /// <summary>
        /// Places every block with the scaled font at the scaled width, so the
        /// measured height is what the label actually draws.
        /// </summary>
        private void LayoutContent(float scale)
        {
            int left = Px(TextLeft, scale);
            int width = Px(TextWidth, scale);
            int y = Px(9, scale);

            y = Place(titleLabel, left, y, width, Px(26, scale));
            y = Place(subtitleLabel, left, y, width, Px(15, scale));
            y = Place(hardwareLabel, left, y, width, Px(13, scale));
            y += Px(3, scale);
            y = Place(causeLabel, left, y, width, 0);
            y += Px(5, scale);
            y = Place(adviceLabel, left, y, width, 0);
            y += Px(6, scale);
            y = Place(logNote, left, y, width, Px(12, scale));
            y += Px(9, scale);

            int buttonHeight = Px(30, scale);
            okButton.SetBounds(Px(366, scale), y, Px(82, scale), buttonHeight);
            logButton.SetBounds(Px(246, scale), y, Px(110, scale), buttonHeight);

            ClientSize = new Size(Px(DesignWidth, scale), y + buttonHeight + Px(12, scale));
        }

        private static int Place(Label label, int left, int y, int width, int fixedHeight)
        {
            int height = fixedHeight > 0
                ? fixedHeight
                : MeasuredHeight(label.Text, label.Font, width);
            label.SetBounds(left, y, width, height);
            return y + height;
        }

        private static int MeasuredHeight(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            Size measured = TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            return Math.Max(1, measured.Height);
        }

        private static int Px(int value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        private static string HardwareLine()
        {
            string gpuText = "显卡 —";
            try
            {
                GpuReading best = null;
                foreach (GpuReading card in GpuInfo.Read())
                {
                    if (best == null || card.MemoryTotalMib > best.MemoryTotalMib) best = card;
                }
                if (best != null && best.MemoryTotalMib > 0)
                {
                    gpuText = "显卡 " + GpuInfo.FormatGiB(best.MemoryTotalMib) +
                        " · 已用 " + GpuInfo.FormatGiB(Math.Max(0, best.MemoryUsedMib));
                }
            }
            catch
            {
            }
            string ramText = "内存 —";
            double total, free;
            if (SystemMemory.TryRead(out total, out free))
            {
                ramText = "内存 " + SystemMemory.FormatGiB(total) +
                    " · 已用 " + SystemMemory.FormatGiB(Math.Max(0, total - free));
            }
            return gpuText + "　|　" + ramText;
        }

        private static Label AddLabel(Control parent, string text, float size, bool bold,
            Color color)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Font = new Font("Microsoft YaHei UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.Text = text ?? "";
            label.UseMnemonic = false;
            label.TextAlign = ContentAlignment.TopLeft;
            parent.Controls.Add(label);
            return label;
        }

        private static FlatButton MakeButton(Control parent, string text, bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Size = new Size(96, 30);
            button.Font = new Font("Microsoft YaHei UI", 8.2F,
                accent ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            if (accent)
            {
                button.NormalBack = Color.FromArgb(240, 166, 58);
                button.HoverBack = Color.FromArgb(247, 183, 89);
                button.PressedBack = Color.FromArgb(219, 148, 46);
                button.BorderColor = Color.Transparent;
                button.ForeColor = Color.FromArgb(27, 20, 9);
            }
            else
            {
                button.NormalBack = Color.FromArgb(29, 37, 46);
                button.HoverBack = Color.FromArgb(42, 53, 65);
                button.PressedBack = Color.FromArgb(23, 30, 38);
                button.BorderColor = Color.FromArgb(44, 55, 68);
                button.ForeColor = Color.FromArgb(190, 200, 211);
            }
            button.BackColor = Color.Transparent;
            parent.Controls.Add(button);
            return button;
        }
    }
}