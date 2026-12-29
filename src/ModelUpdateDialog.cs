using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Confirmation dialog before updating or re-downloading an installed model.
    /// Shows old vs new version/size/digest, disk headroom, minimum engine
    /// version compatibility, and backup retention guarantees.
    /// </summary>
    internal sealed class ModelUpdateDialog : ScaledForm
    {
        private readonly string notesUrl;

        private ModelUpdateDialog(ModelCatalogEntry entry, bool update,
            string modelsFolder, ModelFitAssessment fit, string engineVersion)
        {
            notesUrl = entry == null ? null : entry.NotesUrl;

            string title = update
                ? UiLanguage.T("更新模型", "Update model")
                : UiLanguage.T("重新下载模型", "Re-download model");
            Text = title;
            ClientSize = new Size(468, 220);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            int y = 16;
            AddLabel(this, entry.DisplayName, 20, y, 428, 24, 11.2F, true, DashboardPalette.Ink);
            y += 28;

            long localBytes = ReadInstalledBytes(entry, modelsFolder);
            string localSizeText = localBytes > 0 ? ModelCatalog.FormatSize(localBytes) : UiLanguage.T("未读取", "Unknown");
            string newDigestShort = !string.IsNullOrEmpty(entry.Digest) && entry.Digest.Length >= 12
                ? entry.Digest.Substring(0, 12) : "—";
            string verSummary = update
                ? UiLanguage.T(
                    "旧版 " + localSizeText + "  →  新版 " + entry.SizeText + "（摘要 " + newDigestShort + "）",
                    "Installed " + localSizeText + "  →  New " + entry.SizeText + " (SHA " + newDigestShort + ")")
                : UiLanguage.T(
                    "下载量 " + entry.SizeText + "（摘要 " + newDigestShort + "）",
                    "Download " + entry.SizeText + " (SHA " + newDigestShort + ")");
            AddLabel(this, verSummary, 20, y, 428, 18, 8.0F, false, DashboardPalette.Text);
            y += 20;

            long freeBytes = ModelFitHardwareContext.TryReadFreeDiskBytes(modelsFolder);
            bool diskInsufficient = freeBytes >= 0 && entry.Length > freeBytes;
            if (freeBytes >= 0)
            {
                string diskLine = UiLanguage.T(
                    "目标磁盘可用 " + ModelCatalog.FormatSize(freeBytes) +
                    " · 需下载约 " + entry.SizeText +
                    (diskInsufficient ? "（空间不足）" : ""),
                    "Disk free " + ModelCatalog.FormatSize(freeBytes) +
                    " · Download " + entry.SizeText +
                    (diskInsufficient ? " (Insufficient)" : ""));
                AddLabel(this, diskLine, 20, y, 428, 18, 7.8F, diskInsufficient,
                    diskInsufficient ? DashboardPalette.Red : DashboardPalette.Muted);
                y += 20;
            }

            if (!string.IsNullOrWhiteSpace(entry.MinEngineVersion))
            {
                string curEng = string.IsNullOrWhiteSpace(engineVersion)
                    ? UiLanguage.T("未检测", "unknown")
                    : engineVersion;
                Color engColor = fit != null && fit.Tier == ModelFitTier.Incompatible
                    ? DashboardPalette.Red : DashboardPalette.Muted;
                AddLabel(this,
                    UiLanguage.T(
                        "最低引擎 Basalt v" + entry.MinEngineVersion + "+ · 当前 " + curEng,
                        "Minimum engine Basalt v" + entry.MinEngineVersion + "+ · Installed " + curEng),
                    20, y, 428, 18, 7.8F, false, engColor);
                y += 20;
            }

            if (update && !string.IsNullOrWhiteSpace(entry.UpdatedAt))
            {
                AddLabel(this,
                    UiLanguage.T("审核/更新日期：" + entry.UpdatedAt + " UTC",
                        "Updated " + entry.UpdatedAt + " UTC"),
                    20, y, 428, 18, 7.8F, false, DashboardPalette.Warning);
                y += 20;
            }

            AddLabel(this,
                UiLanguage.T(
                    "校验通过后才切换文件；现有权重会保留为 .previous 备份，不会静默删除。",
                    "Verified before swap; your existing file is kept as a .previous backup."),
                20, y, 428, 30, 7.6F, false, DashboardPalette.Muted);
            y += 32;

            if (update && !string.IsNullOrWhiteSpace(notesUrl))
            {
                var link = new LinkLabel();
                link.AutoSize = false;
                link.AutoEllipsis = true;
                link.Location = new Point(20, y);
                link.Size = new Size(240, 18);
                link.Font = new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular, GraphicsUnit.Point);
                link.TabStop = true;
                link.ForeColor = DashboardPalette.Accent;
                link.LinkColor = DashboardPalette.Accent;
                link.ActiveLinkColor = DashboardPalette.Accent;
                link.VisitedLinkColor = DashboardPalette.Accent;
                link.LinkBehavior = LinkBehavior.HoverUnderline;
                link.BackColor = Color.Transparent;
                link.TextAlign = ContentAlignment.MiddleLeft;
                link.Text = UiLanguage.T("查看提交记录  ›", "View commit history  ›");
                link.LinkClicked += delegate { OpenNotes(); };
                Controls.Add(link);
                y += 24;
            }

            int buttonY = y + 6;
            int confirmWidth = update ? 104 : 124;
            const int cancelWidth = 78;
            const int right = 448;
            var confirmButton = MakeButton(
                update ? UiLanguage.T("确认更新", "Update")
                    : UiLanguage.T("重新下载", "Re-download"),
                right - cancelWidth - 8 - confirmWidth, buttonY, confirmWidth, 30, true);
            confirmButton.Enabled = !diskInsufficient;
            confirmButton.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(confirmButton);

            var cancelButton = MakeButton(UiLanguage.T("取消", "Cancel"),
                right - cancelWidth, buttonY, cancelWidth, 30, false);
            cancelButton.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancelButton);
            if (!diskInsufficient) AcceptButton = confirmButton;
            CancelButton = cancelButton;

            ClientSize = new Size(468, buttonY + 46);
        }

        private static long ReadInstalledBytes(ModelCatalogEntry entry, string modelsFolder)
        {
            if (entry == null || string.IsNullOrWhiteSpace(modelsFolder)) return 0;
            try
            {
                long total = 0;
                for (int i = 0; i < entry.FileCount; i++)
                {
                    string p = entry.FullPath(modelsFolder, entry.FileNameAt(i));
                    if (File.Exists(p)) total += new FileInfo(p).Length;
                }
                return total;
            }
            catch
            {
                return 0;
            }
        }

        internal static bool Confirm(IWin32Window owner, ModelCatalogEntry entry, bool update)
        {
            return Confirm(owner, entry, update, null, null, "");
        }

        internal static bool Confirm(IWin32Window owner, ModelCatalogEntry entry, bool update,
            string modelsFolder, ModelFitAssessment fit, string engineVersion)
        {
            if (entry == null) return false;
            using (var dialog = new ModelUpdateDialog(entry, update, modelsFolder, fit, engineVersion))
            {
                return dialog.ShowDialog(UiPrompt.TopOwner(owner)) == DialogResult.OK;
            }
        }

        private void OpenNotes()
        {
            if (string.IsNullOrWhiteSpace(notesUrl)) return;
            if (OfflineMode.IsEnabled)
            {
                UiPrompt.Show(this,
                    UiLanguage.T("已开启离线模式，已阻止打开外部链接：\n" + notesUrl,
                        "Offline mode is enabled; external link blocked:\n" + notesUrl),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(notesUrl) { UseShellExecute = true });
            }
            catch
            {
                UiPrompt.Show(this,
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
            button.B3Variant = accent ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            button.BackColor = Color.Transparent;
            return button;
        }
    }
}
