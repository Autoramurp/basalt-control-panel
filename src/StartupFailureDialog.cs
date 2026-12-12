using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Centered, modal failure notice. The user must close it before continuing.
    /// Shares the dark chrome and DPI scaling of the other dialogs.
    /// </summary>
    internal sealed class StartupFailureDialog : ScaledForm
    {
        internal event EventHandler LogRequested;

        internal StartupFailureDialog(StartupFailure failure)
        {
            Text = "Basalt 控制台 · " + (failure == null ? "启动失败" : failure.Title);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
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

            const int width = 470;
            const int textWidth = 426;
            AddLabel(this, title, 22, 8, 320, 26, 16F, true,
                Color.FromArgb(246, 248, 251));
            AddLabel(this, subtitle, 22, 36, textWidth, 15, 8F, false,
                Color.FromArgb(201, 161, 96));
            AddLabel(this, HardwareLine(), 22, 53, textWidth, 14, 7.4F, false,
                Color.FromArgb(126, 139, 153));

            int causeHeight = MeasureHeight(cause, textWidth, 9.6F, false, 60);
            AddLabel(this, cause, 22, 71, textWidth, causeHeight, 9.6F, false,
                Color.FromArgb(242, 226, 226));

            int y = 71 + causeHeight + 6;
            int adviceHeight = MeasureHeight(adviceText.ToString(), textWidth, 8.4F, false, 78);
            if (adviceHeight > 0)
            {
                AddLabel(this, adviceText.ToString(), 22, y, textWidth, adviceHeight, 8.4F, false,
                    Color.FromArgb(178, 191, 204));
                y += adviceHeight + 6;
            }

            AddLabel(this, "原因与建议已写入运行日志（配置向导左下角“运行日志”）。",
                22, y, textWidth, 13, 7.2F, false, Color.FromArgb(126, 139, 153));
            y += 13 + 12;

            var logButton = MakeButton("查看日志", 246, y, 110, 30, false);
            logButton.Click += delegate
            {
                if (LogRequested != null) LogRequested(this, EventArgs.Empty);
            };
            Controls.Add(logButton);

            var okButton = MakeButton("知道了", 366, y, 82, 30, true);
            okButton.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(okButton);

            ClientSize = new Size(width, y + 42);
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

        private static int MeasureHeight(string text, int width, float size, bool bold, int cap)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            using (var font = new Font("Microsoft YaHei UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point))
            {
                Size measured = TextRenderer.MeasureText(text, font,
                    new Size(width, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                return Math.Min(cap, Math.Max(16, measured.Height));
            }
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int width,
            int height, float size, bool bold, Color color)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(width, height);
            label.Font = new Font("Microsoft YaHei UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.Text = text;
            label.UseMnemonic = false;
            label.TextAlign = ContentAlignment.TopLeft;
            parent.Controls.Add(label);
            return label;
        }

        private static FlatButton MakeButton(string text, int x, int y, int width, int height,
            bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, height);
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
            return button;
        }
    }
}