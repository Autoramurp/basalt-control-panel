using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class UiPrompt : ScaledForm
    {
        private readonly NoticeText body;
        private readonly MessageBoxIcon kind;
        protected internal override bool AllowCloseToTray { get { return false; } }

        internal static DialogResult Show(string message, string title, MessageBoxButtons buttons,
            MessageBoxIcon icon, MessageBoxDefaultButton focus = MessageBoxDefaultButton.Button1)
        {
            return Show(Form.ActiveForm ?? ControlForm.ActiveInstance, message, title, buttons, icon, focus);
        }

        internal static IWin32Window TopOwner(IWin32Window owner)
        {
            if (owner == null) return null;
            if (owner is Form) return owner;
            Control control = owner as Control;
            if (control != null)
            {
                Form top = control.FindForm();
                if (top != null) return top;
            }
            return owner;
        }

        internal static DialogResult Show(IWin32Window owner, string message, string title,
            MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.Information,
            MessageBoxDefaultButton focus = MessageBoxDefaultButton.Button1,
            string primaryButtonText = null, string cancelButtonText = null, string noButtonText = null)
        {
            using (var prompt = new UiPrompt(message, title, buttons, icon, focus, primaryButtonText, cancelButtonText, noButtonText))
            {
                IWin32Window topOwner = TopOwner(owner);
                if (topOwner == null) prompt.StartPosition = FormStartPosition.CenterScreen;
                return prompt.ShowDialog(topOwner);
            }
        }

        internal UiPrompt(string message, string title, MessageBoxButtons buttons,
            MessageBoxIcon icon, MessageBoxDefaultButton focus,
            string primaryButtonText = null, string cancelButtonText = null, string noButtonText = null)
        {
            kind = icon;
            Text = "Basalt";
            AccessibleName = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowIcon = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = DashboardPalette.WorkspaceBack;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            bool yesNo = buttons == MessageBoxButtons.YesNo || buttons == MessageBoxButtons.YesNoCancel;
            bool cancel = buttons == MessageBoxButtons.OKCancel || buttons == MessageBoxButtons.YesNoCancel;
            int count = 1 + (yesNo ? 1 : 0) + (cancel ? 1 : 0);
            var results = new DialogResult[count];
            var labels = new string[count];
            bool customLabels = !string.IsNullOrEmpty(primaryButtonText) ||
                !string.IsNullOrEmpty(cancelButtonText) || !string.IsNullOrEmpty(noButtonText);
            int maxLabelWidth = 0;
            for (int i = 0; i < count; i++)
            {
                DialogResult result = i == 0 ? (yesNo ? DialogResult.Yes : DialogResult.OK)
                    : i == 1 && yesNo ? DialogResult.No : DialogResult.Cancel;
                results[i] = result;
                string label = result == DialogResult.Yes ? (string.IsNullOrEmpty(primaryButtonText) ? UiLanguage.T("是", "Yes") : primaryButtonText)
                    : result == DialogResult.No
                        ? (!string.IsNullOrEmpty(noButtonText) ? noButtonText
                            : (string.IsNullOrEmpty(cancelButtonText) ? UiLanguage.T("否", "No") : cancelButtonText))
                    : result == DialogResult.Cancel ? (string.IsNullOrEmpty(cancelButtonText) ? UiLanguage.T("取消", "Cancel") : cancelButtonText)
                    : (string.IsNullOrEmpty(primaryButtonText) ? UiLanguage.T("确定", "OK") : primaryButtonText);
                labels[i] = label;
                if (customLabels)
                    maxLabelWidth = Math.Max(maxLabelWidth, TextRenderer.MeasureText(label, Font).Width);
            }
            int buttonWidth = customLabels ? Math.Max(76, maxLabelWidth + 32) : 76;
            int width = customLabels
                ? Math.Min(680, Math.Max(380, count * buttonWidth + (count - 1) * 8 + 24))
                : 380;
            if (customLabels)
                buttonWidth = Math.Min(buttonWidth, (width - 24 - (count - 1) * 8) / Math.Max(1, count));
            body = new NoticeText(title, null, null, message, null) {
                BackColor = Color.Transparent,
                Bounds = new Rectangle(54, 14, width - 54 - 12, 110),
                TabStop = false
            };
            Controls.Add(body);
            body.Reflow(1f, true);
            int height = Math.Min(230, Math.Max(36, body.ContentHeight + 4));
            body.Height = height;
            body.Reflow(1f, true);
            int buttonTop = 14 + height + 14;
            int buttonHeight = 30;
            ClientSize = new Size(width, buttonTop + buttonHeight + 12);
            int index = focus == MessageBoxDefaultButton.Button2 && count > 1 ? 1 : 0;
            for (int i = 0; i < count; i++)
            {
                DialogResult result = results[i];
                var button = NoticeDialog.MakeButton(this, labels[i], i == index);
                int left = width - 12 - (count - i) * buttonWidth - (count - 1 - i) * 8;
                button.SetBounds(left, buttonTop, buttonWidth, buttonHeight);
                button.TabIndex = i;
                button.DialogResult = result;
                button.Click += delegate { DialogResult = result; };
                if (i == index) { AcceptButton = button; ActiveControl = button; }
                if (i == count - 1 && buttons != MessageBoxButtons.YesNo) CancelButton = button;
            }
            // A Yes/No decision has no implicit third result.
            if (buttons == MessageBoxButtons.YesNo) ControlBox = false;
        }

        protected override void OnUiScaleApplied() { body.Reflow(EffectiveScale, true); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            UiTheme.PaintNoticeBackground(e.Graphics, ClientRectangle, kind);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            body.ScrollWheel(e.Delta);
            base.OnMouseWheel(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == (Keys.Control | Keys.C))
            {
                try { Clipboard.SetText(body.AccessibleName); }
                catch (System.Runtime.InteropServices.ExternalException) { }
                return true;
            }
            return body.Navigate(key) || base.ProcessCmdKey(ref msg, key);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = EffectiveScale;
            bool error = kind == MessageBoxIcon.Error;
            Color ink = error ? DashboardPalette.Red
                : (kind == MessageBoxIcon.Information ? DashboardPalette.Accent : DashboardPalette.Warning);
            using (var wash = new SolidBrush(Color.FromArgb(15, ink)))
            using (var ring = new Pen(ink, 1.25f * s))
            using (var glyph = new Font("Segoe UI", 13 * s, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                g.FillEllipse(wash, 14*s, 13*s, 30*s, 30*s);
                g.DrawEllipse(ring, 21*s, 20*s, 16*s, 16*s);
                TextRenderer.DrawText(g, kind == MessageBoxIcon.Information ? "i" :
                    kind == MessageBoxIcon.Question ? "?" : "!", glyph,
                    Rectangle.Round(new RectangleF(14*s, 13*s, 30*s, 30*s)), ink,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }
    }
}
