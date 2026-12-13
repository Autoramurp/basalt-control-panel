using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class StartupFailureDialog : NoticeDialog
    {
        internal StartupFailureDialog(StartupFailure failure)
            : base(470, 204, failure.Title,
                string.Join(" · ", new[] { failure.Model, failure.Context }).Trim(' ', '·'),
                HardwareLine(), failure.Cause, failure.Advice)
        {
        }

        private static string HardwareLine()
        {
            var values = new List<string>();
            try
            {
                foreach (GpuReading card in GpuInfo.Read())
                {
                    if (card.MemoryTotalMib <= 0) continue;
                    values.Add("GPU " + card.Index + "  " +
                        (card.MemoryUsedMib < 0 ? "—" : GpuInfo.FormatGiB(card.MemoryUsedMib)) +
                        " / " + GpuInfo.FormatGiB(card.MemoryTotalMib));
                }
            }
            catch { }
            double total, free;
            if (SystemMemory.TryRead(out total, out free))
            {
                values.Add(UiLanguage.T("内存 ", "RAM ") + SystemMemory.FormatGiB(Math.Max(0, total - free)) +
                    " / " + SystemMemory.FormatGiB(total));
            }
            return values.Count == 0 ? "" : UiLanguage.T("当前已用 / 总量　", "Current usage / total  ") + string.Join("　|　", values);
        }

    }

    // All notice types share a fixed footer. Only the text surface scrolls.
    internal class NoticeDialog : ScaledForm
    {
        internal event EventHandler LogRequested;
        internal readonly NoticeText Body;
        internal readonly string NoticeTitle;
        private readonly FlatButton ok, log, copy;
        private readonly Panel accent;

        internal NoticeDialog(int width, int height, string title, string subtitle, string hardware,
            string cause, IList<string> advice)
        {
            NoticeTitle = title ?? "";
            Text = "Basalt · " + UiLanguage.T("错误", "Error");
            ClientSize = new Size(width, height);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(12, 16, 22);
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleMode = AutoScaleMode.None;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            accent = new Panel { BackColor = Color.FromArgb(224, 108, 117) };
            Controls.Add(accent);
            Body = new NoticeText(title, subtitle, hardware, cause, advice) { BackColor = BackColor };
            Controls.Add(Body);
            copy = MakeButton(this, UiLanguage.T("复制信息", "Copy"), false);
            copy.Click += delegate { CopyNotice(); };
            log = MakeButton(this, UiLanguage.T("查看日志", "View log"), false);
            log.Click += delegate
            {
                if (LogRequested != null) LogRequested(this, EventArgs.Empty);
                else LogTableForm.Show(this, null, null);
            };
            ok = MakeButton(this, UiLanguage.T("知道了", "OK"), true);
            ok.Click += delegate { DialogResult = DialogResult.OK; Close(); };
            AcceptButton = ok;
            CancelButton = ok;
            LayoutContent();
        }

        private void CopyNotice()
        {
            try
            {
                string text = DiagnosticsLog.ForSharing(Body.AccessibleName);
                if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
                copy.Text = UiLanguage.T("已复制", "Copied");
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                copy.Text = UiLanguage.T("请重试", "Retry");
            }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Body.ScrollWheel(e.Delta);
            base.OnMouseWheel(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == (Keys.Control | Keys.C) || (key == Keys.Enter && copy.Focused)) { CopyNotice(); return true; }
            if (key == Keys.Enter && log.Focused)
            {
                if (LogRequested != null) LogRequested(this, EventArgs.Empty);
                else LogTableForm.Show(this, null, null);
                return true;
            }
            if (key == Keys.Escape || key == Keys.Enter)
            {
                DialogResult = DialogResult.OK; Close();
                return true;
            }
            return Body.Navigate(key) || base.ProcessCmdKey(ref msg, key);
        }

        protected override void OnUiScaleApplied() { LayoutContent(); }

        private void LayoutContent()
        {
            Func<int,int> px = v => (int)Math.Round(v * EffectiveScale);
            int bottom = ClientSize.Height - px(42);
            accent.SetBounds(0, 0, ClientSize.Width, px(2));
            Body.SetBounds(px(20), px(9), ClientSize.Width - px(28), bottom - px(16));
            copy.SetBounds(px(20), bottom, px(94), px(30));
            ok.SetBounds(ClientSize.Width - px(102), bottom, px(82), px(30));
            log.SetBounds(ok.Left - px(120), bottom, px(110), px(30));
            Body.Reflow(EffectiveScale);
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