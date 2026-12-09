using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class AutoStopForm : ScaledForm
    {
        private readonly SetupInput minutesInput;
        private readonly Label statusLabel;

        public AutoStopForm(int currentMinutes)
        {
            Text = UiLanguage.T("自动停止服务", "Auto-stop service");
            ClientSize = new Size(360, 224);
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

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(20, 10);
            title.Size = new Size(300, 30);
            title.Font = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.FromArgb(246, 248, 251);
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("自动停止服务", "Auto-stop service");
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.Location = new Point(22, 40);
            subtitle.Size = new Size(316, 18);
            subtitle.Font = new Font("Microsoft YaHei UI", 7.4F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = Color.FromArgb(136, 148, 162);
            subtitle.BackColor = Color.Transparent;
            subtitle.Text = UiLanguage.T("服务空闲一段时间后停止，释放显存和内存",
                "Stop an idle service to release VRAM and RAM");
            Controls.Add(subtitle);

            var card = new CardPanel();
            card.Location = new Point(18, 64);
            card.Size = new Size(324, 92);
            card.BackColor = Color.FromArgb(19, 25, 33);
            card.BorderColor = Color.FromArgb(40, 51, 63);
            card.Radius = 14;
            Controls.Add(card);

            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(16, 14);
            label.Size = new Size(92, 30);
            label.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Bold, GraphicsUnit.Point);
            label.ForeColor = Color.FromArgb(226, 233, 241);
            label.BackColor = Color.Transparent;
            label.Text = UiLanguage.T("空闲分钟数", "Idle minutes");
            card.Controls.Add(label);

            minutesInput = new SetupInput();
            minutesInput.Location = new Point(112, 12);
            minutesInput.Size = new Size(112, 30);
            minutesInput.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            minutesInput.Text = Math.Max(0, currentMinutes).ToString(CultureInfo.InvariantCulture);
            card.Controls.Add(minutesInput);

            var unit = new Label();
            unit.AutoSize = false;
            unit.Location = new Point(232, 14);
            unit.Size = new Size(58, 30);
            unit.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            unit.ForeColor = Color.FromArgb(126, 139, 153);
            unit.BackColor = Color.Transparent;
            unit.Text = UiLanguage.T("分钟", "minutes");
            card.Controls.Add(unit);

            var note = new Label();
            note.AutoSize = false;
            note.Location = new Point(16, 54);
            note.Size = new Size(292, 22);
            note.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = Color.FromArgb(106, 119, 133);
            note.BackColor = Color.Transparent;
            note.Text = UiLanguage.T("0 = 不自动停止服务；范围 0–10080 分钟。",
                "0 = never; range 0–10080 minutes.");
            card.Controls.Add(note);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.Location = new Point(20, 164);
            statusLabel.Size = new Size(320, 18);
            statusLabel.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            statusLabel.ForeColor = Color.FromArgb(219, 132, 132);
            statusLabel.BackColor = Color.Transparent;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(statusLabel);

            var cancel = MakeButton(UiLanguage.T("取消", "Cancel"), 186, 186, 74, 28, false);
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);

            var save = MakeButton(UiLanguage.T("保存", "Save"), 272, 186, 74, 28, true);
            save.Click += delegate { SaveAndClose(); };
            Controls.Add(save);

            Shown += delegate
            {
                minutesInput.Focus();
            };
        }

        private void SaveAndClose()
        {
            string raw = minutesInput.Text.Trim();
            int minutes = 0;
            if (raw.Length > 0 &&
                (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes) ||
                 minutes < 0 || minutes > 10080))
            {
                statusLabel.Text = UiLanguage.T("请输入 0–10080 分钟；0 表示不自动停止服务。",
                    "Enter 0–10080 minutes; 0 disables auto-stop.");
                return;
            }

            try
            {
                EngineTuning.SaveAutoStopMinutes(minutes);
            }
            catch (Exception ex)
            {
                statusLabel.Text = ex.Message;
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        }

        private FlatButton MakeButton(string text, int x, int y, int w, int h, bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.Font = new Font("Microsoft YaHei UI", 8.1F,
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
    }
}
