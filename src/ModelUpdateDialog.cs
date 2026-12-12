using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Dark confirmation for re-downloading an installed model. When the row
    /// is an update it also carries the release date and a link to the
    /// repository history, so the changelog stays on Hugging Face instead of
    /// being copied into the client.
    /// </summary>
    internal sealed class ModelUpdateDialog : ScaledForm
    {
        private readonly string notesUrl;

        private ModelUpdateDialog(ModelCatalogEntry entry, bool update)
        {
            notesUrl = entry == null ? null : entry.NotesUrl;

            string title = update
                ? UiLanguage.T("更新模型", "Update model")
                : UiLanguage.T("重新下载模型", "Re-download model");
            Text = title;
            ClientSize = new Size(440, 148);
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
            accent.BackColor = Color.FromArgb(240, 166, 58);
            Controls.Add(accent);

            int y = 14;
            AddLabel(this, entry.DisplayName, 20, y, 400, 24, 12F, true,
                Color.FromArgb(246, 248, 251));
            y += 28;
            AddLabel(this,
                entry.SizeText + UiLanguage.T(" · 旧文件会保留备份。",
                    " · the old file is kept as a backup."),
                20, y, 400, 16, 8F, false, Color.FromArgb(178, 191, 204));
            y += 20;

            if (update && !string.IsNullOrWhiteSpace(entry.UpdatedAt))
            {
                AddLabel(this,
                    UiLanguage.T("模型更新于 " + entry.UpdatedAt,
                        "Model updated " + entry.UpdatedAt) + " UTC",
                    20, y, 400, 16, 8F, false, Color.FromArgb(240, 188, 116));
                y += 20;
            }

            if (update && !string.IsNullOrWhiteSpace(notesUrl))
            {
                var link = new LinkLabel();
                link.AutoSize = false;
                link.AutoEllipsis = true;
                link.Location = new Point(20, y);
                link.Size = new Size(220, 18);
                link.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular,
                    GraphicsUnit.Point);
                link.TabStop = false;
                link.ForeColor = Color.FromArgb(240, 166, 58);
                link.LinkColor = Color.FromArgb(240, 166, 58);
                link.ActiveLinkColor = Color.FromArgb(247, 183, 89);
                link.VisitedLinkColor = Color.FromArgb(240, 166, 58);
                link.LinkBehavior = LinkBehavior.HoverUnderline;
                link.BackColor = Color.Transparent;
                link.TextAlign = ContentAlignment.MiddleLeft;
                link.Text = UiLanguage.T("查看更新内容  ›", "View what's new  ›");
                link.LinkClicked += delegate { OpenNotes(); };
                Controls.Add(link);
                y += 22;
            }

            int buttonY = y + 4;
            int confirmWidth = update ? 104 : 124;
            const int cancelWidth = 74;
            const int right = 420;
            var confirmButton = MakeButton(
                update ? UiLanguage.T("更新", "Update")
                    : UiLanguage.T("重新下载", "Re-download"),
                right - cancelWidth - 8 - confirmWidth, buttonY, confirmWidth, 28, true);
            confirmButton.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(confirmButton);

            var cancelButton = MakeButton(UiLanguage.T("取消", "Cancel"),
                right - cancelWidth, buttonY, cancelWidth, 28, false);
            cancelButton.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancelButton);

            ClientSize = new Size(440, buttonY + 40);

            KeyPreview = true;
            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape)
                {
                    DialogResult = DialogResult.Cancel;
                    Close();
                }
                else if (e.KeyCode == Keys.Enter)
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            };
        }

        internal static bool Confirm(IWin32Window owner, ModelCatalogEntry entry, bool update)
        {
            if (entry == null)
            {
                return false;
            }
            using (var dialog = new ModelUpdateDialog(entry, update))
            {
                return dialog.ShowDialog(owner) == DialogResult.OK;
            }
        }

        private void OpenNotes()
        {
            if (string.IsNullOrWhiteSpace(notesUrl))
            {
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(notesUrl) { UseShellExecute = true });
            }
            catch
            {
                MessageBox.Show(this,
                    UiLanguage.T("无法打开浏览器，请手动访问：\n" + notesUrl,
                        "Could not open the browser. Open this URL manually:\n" + notesUrl),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private static Label AddLabel(Control parent, string text, int x, int y, int width,
            int height, float size, bool bold, Color color)
        {
            var label = new Label();
            label.AutoSize = false;
            label.AutoEllipsis = true;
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
