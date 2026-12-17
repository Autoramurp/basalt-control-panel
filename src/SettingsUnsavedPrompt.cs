using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Compact three-choice prompt shown when the settings dialog is closed
    /// with live-previewed changes that have not been saved yet.
    /// </summary>
    internal sealed class SettingsUnsavedPrompt : ScaledForm
    {
        protected internal override bool AllowCloseToTray { get { return false; } }

        internal static DialogResult Show(IWin32Window owner)
        {
            using (var prompt = new SettingsUnsavedPrompt())
            {
                return owner == null ? prompt.ShowDialog() : prompt.ShowDialog(owner);
            }
        }

        private SettingsUnsavedPrompt()
        {
            Text = "Basalt";
            AccessibleName = UiLanguage.T("尚未保存的设置", "Unsaved settings");
            ClientSize = new Size(368, 144);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(12, 16, 22);
            ForeColor = Color.FromArgb(235, 239, 244);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            KeyPreview = true;

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(59, 16);
            title.Size = new Size(290, 22);
            title.Font = new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.FromArgb(246, 248, 251);
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("尚未保存的设置", "Unsaved settings");
            Controls.Add(title);

            var body = new Label();
            body.AutoSize = false;
            body.Location = new Point(59, 44);
            body.Size = new Size(290, 20);
            body.Font = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular, GraphicsUnit.Point);
            body.ForeColor = Color.FromArgb(197, 208, 222);
            body.BackColor = Color.Transparent;
            body.Text = UiLanguage.T("要保存对设置的更改吗？", "Do you want to save your changes?");
            Controls.Add(body);

            var save = MakeButton(UiLanguage.T("保存", "Save"), 88, 96, 76, 30, true);
            save.Click += delegate
            {
                DialogResult = DialogResult.Yes;
                Close();
            };
            Controls.Add(save);

            var discard = MakeButton(UiLanguage.T("不保存", "Don't save"), 172, 96, 94, 30, false);
            discard.Click += delegate
            {
                DialogResult = DialogResult.No;
                Close();
            };
            Controls.Add(discard);

            var cancel = MakeButton(UiLanguage.T("取消", "Cancel"), 274, 96, 76, 30, false);
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);

            AcceptButton = save;
            CancelButton = cancel;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
            };
        }

        private static FlatButton MakeButton(string text, int x, int y, int w, int h, bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.Font = new Font("Microsoft YaHei UI", 8.8F,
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
            button.Cursor = Cursors.Hand;
            return button;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            UiTheme.PaintNoticeBackground(e.Graphics, ClientRectangle, MessageBoxIcon.Question);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = EffectiveScale;
            Color ink = UiTheme.FocusRing;
            using (var wash = new SolidBrush(Color.FromArgb(26, ink)))
            using (var ring = new Pen(ink, 1.5f * scale))
            using (var glyph = new Font("Segoe UI", 12.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                graphics.FillEllipse(wash, 17 * scale, 15 * scale, 32 * scale, 32 * scale);
                graphics.DrawEllipse(ring, 25 * scale, 23 * scale, 16 * scale, 16 * scale);
                TextRenderer.DrawText(graphics, "?", glyph,
                    Rectangle.Round(new RectangleF(17 * scale, 15 * scale, 32 * scale, 32 * scale)),
                    ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding);
            }
        }
    }
}