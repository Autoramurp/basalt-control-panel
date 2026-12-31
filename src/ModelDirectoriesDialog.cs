using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Lists the primary model folder and editable extra read-only scan folders.
    /// Extra folders are saved immediately so canceling later never loses them;
    /// the opener refreshes model discovery only when <see cref="Changed"/> is set.
    /// </summary>
    internal sealed class ModelDirectoriesDialog : ScaledForm
    {
        private readonly string primaryFolder;
        private readonly List<string> extraFolders = new List<string>();
        private readonly SetupInput primaryBox;
        private readonly ListBox extraList;
        private readonly FlatButton addButton;
        private readonly FlatButton removeButton;
        private readonly FlatButton openButton;
        private readonly FlatButton closeButton;
        private readonly Label statusLabel;

        internal bool Changed { get; private set; }

        internal ModelDirectoriesDialog(string primaryFolder)
        {
            this.primaryFolder = LauncherStorage.NormalizeConfiguredDirectory(primaryFolder);
            foreach (string dir in ModelDirectories.ReadExtraDirectories())
            {
                if (!string.Equals(dir, this.primaryFolder, StringComparison.OrdinalIgnoreCase))
                    extraFolders.Add(dir);
            }

            Text = UiLanguage.T("模型目录", "Model folders");
            ClientSize = new Size(600, 356);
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

            var primaryCaption = MakeLabel(UiLanguage.T(
                "主目录（下载、更新与离线包目标）", "Primary folder (downloads, updates, offline bundles)"), 18, 14, 564, 18);
            Controls.Add(primaryCaption);

            primaryBox = new SetupInput();
            primaryBox.Location = new Point(18, 36);
            primaryBox.Size = new Size(564, 30);
            primaryBox.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            primaryBox.ReadOnly = true;
            primaryBox.Text = this.primaryFolder;
            Controls.Add(primaryBox);

            var extraCaption = MakeLabel(UiLanguage.T(
                "附加扫描目录（只读，模型不会复制或移动）", "Extra scan folders (read-only; files are never copied or moved)"), 18, 78, 564, 18);
            Controls.Add(extraCaption);

            extraList = new ListBox();
            extraList.Location = new Point(18, 100);
            extraList.Size = new Size(430, 190);
            extraList.Font = B3Fonts.TextPx(12f, FontStyle.Regular);
            extraList.BackColor = DashboardPalette.CardBack;
            extraList.ForeColor = DashboardPalette.Ink;
            extraList.BorderStyle = BorderStyle.FixedSingle;
            extraList.IntegralHeight = false;
            extraList.DrawMode = DrawMode.OwnerDrawFixed;
            extraList.ItemHeight = 28;
            extraList.DrawItem += DrawExtraItem;
            extraList.SelectedIndexChanged += delegate { UpdateButtonState(); };
            extraList.DoubleClick += delegate { OpenSelectedFolder(); };
            Controls.Add(extraList);

            addButton = MakeButton(UiLanguage.T("添加目录…", "Add folder…"), B3ButtonVariant.Secondary);
            addButton.Location = new Point(460, 100);
            addButton.Size = new Size(122, 30);
            addButton.Click += delegate { AddFolder(); };
            Controls.Add(addButton);

            removeButton = MakeButton(UiLanguage.T("移除选中", "Remove selected"), B3ButtonVariant.Secondary);
            removeButton.Location = new Point(460, 136);
            removeButton.Size = new Size(122, 30);
            removeButton.Click += delegate { RemoveSelectedFolder(); };
            Controls.Add(removeButton);

            openButton = MakeButton(UiLanguage.T("打开选中目录", "Open selected"), B3ButtonVariant.Secondary);
            openButton.Location = new Point(460, 172);
            openButton.Size = new Size(122, 30);
            openButton.Click += delegate { OpenSelectedFolder(); };
            Controls.Add(openButton);

            statusLabel = MakeLabel("", 18, 300, 420, 18);
            statusLabel.ForeColor = DashboardPalette.Muted;
            Controls.Add(statusLabel);

            closeButton = MakeButton(UiLanguage.T("完成", "Done"), B3ButtonVariant.Primary);
            closeButton.Location = new Point(502, 304);
            closeButton.Size = new Size(80, 30);
            closeButton.Click += delegate
            {
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(closeButton);
            AcceptButton = closeButton;
            CancelButton = closeButton;

            RefreshList();
            UpdateButtonState();
        }

        private static Label MakeLabel(string text, int x, int y, int width, int height)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(width, height);
            label.Font = B3Fonts.TextPx(11f, FontStyle.Regular);
            label.ForeColor = DashboardPalette.Muted;
            label.BackColor = Color.Transparent;
            label.AutoEllipsis = true;
            label.Text = text;
            return label;
        }

        private static FlatButton MakeButton(string text, B3ButtonVariant variant)
        {
            var button = new FlatButton();
            button.Text = text;
            button.B3Variant = variant;
            button.Font = B3Fonts.TextPx(11.5f, FontStyle.Regular);
            button.Cursor = Cursors.Hand;
            button.BackColor = Color.Transparent;
            return button;
        }

        private void DrawExtraItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= extraFolders.Count) return;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color back = selected ? DashboardPalette.SelectionBack : DashboardPalette.CardBack;
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
            Rectangle textRect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, Math.Max(1, e.Bounds.Width - 16), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, extraFolders[e.Index],
                e.Font, textRect, DashboardPalette.Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void RefreshList(int selectedIndex = -1)
        {
            extraList.BeginUpdate();
            try
            {
                extraList.Items.Clear();
                for (int i = 0; i < extraFolders.Count; i++) extraList.Items.Add(extraFolders[i]);
                if (selectedIndex >= 0 && selectedIndex < extraFolders.Count)
                    extraList.SelectedIndex = selectedIndex;
            }
            finally
            {
                extraList.EndUpdate();
            }
            UpdateButtonState();
        }

        private void UpdateButtonState()
        {
            bool hasSelection = extraList.SelectedIndex >= 0 && extraList.SelectedIndex < extraFolders.Count;
            removeButton.Enabled = hasSelection;
            openButton.Enabled = hasSelection;
        }

        private void AddFolder()
        {
            string initial = extraFolders.Count > 0 ? extraFolders[extraFolders.Count - 1] : primaryFolder;
            string picked = FolderPicker.PickFolder(this,
                UiLanguage.T("选择附加模型扫描目录", "Choose extra model scan folder"),
                initial);
            if (string.IsNullOrWhiteSpace(picked)) return;
            string normalized = LauncherStorage.NormalizeConfiguredDirectory(picked);
            if (string.IsNullOrWhiteSpace(normalized) || !Directory.Exists(normalized))
            {
                SetStatus(UiLanguage.T("所选目录不存在。", "The selected folder does not exist."), true);
                return;
            }
            if (string.Equals(normalized, primaryFolder, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus(UiLanguage.T("该目录已是主目录。", "That folder is already the primary folder."), true);
                return;
            }
            if (ModelDirectories.ContainsPath(extraFolders, normalized))
            {
                SetStatus(UiLanguage.T("该目录已在附加目录列表中。", "That folder is already in the extra folder list."), true);
                return;
            }
            var next = new List<string>(extraFolders);
            next.Add(normalized);
            if (!SaveExtra(next))
            {
                SetStatus(UiLanguage.T("无法保存模型目录，请检查写入权限。", "Could not save model folders. Check write permissions."), true);
                return;
            }
            extraFolders.Clear();
            extraFolders.AddRange(next);
            RefreshList(extraFolders.Count - 1);
        }

        private void RemoveSelectedFolder()
        {
            int index = extraList.SelectedIndex;
            if (index < 0 || index >= extraFolders.Count) return;
            var next = new List<string>(extraFolders);
            next.RemoveAt(index);
            if (!SaveExtra(next))
            {
                SetStatus(UiLanguage.T("无法保存模型目录，请检查写入权限。", "Could not save model folders. Check write permissions."), true);
                return;
            }
            extraFolders.Clear();
            extraFolders.AddRange(next);
            RefreshList(Math.Min(index, extraFolders.Count - 1));
        }

        private void OpenSelectedFolder()
        {
            int index = extraList.SelectedIndex;
            if (index < 0 || index >= extraFolders.Count) return;
            string folder = extraFolders[index];
            try
            {
                if (!Directory.Exists(folder))
                {
                    SetStatus(UiLanguage.T("目录不存在或已断开。", "The folder is missing or disconnected."), true);
                    return;
                }
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch
            {
                SetStatus(UiLanguage.T("无法打开目录。", "Could not open the folder."), true);
            }
        }

        private bool SaveExtra(List<string> next)
        {
            if (!ModelDirectories.WriteExtraDirectories(next)) return false;
            Changed = true;
            SetStatus(UiLanguage.T("附加扫描目录已更新。", "Extra scan folders updated."), false);
            return true;
        }

        private void SetStatus(string text, bool error)
        {
            statusLabel.Text = text ?? "";
            statusLabel.ForeColor = error ? DashboardPalette.Red : DashboardPalette.Muted;
        }
    }
}
