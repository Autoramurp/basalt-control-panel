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
        private readonly Label minutesLabel;
        private readonly Label unitLabel;
        private readonly FlatButton offButton;
        private readonly FlatButton minutesButton;
        private bool autoStopOff;

        public AutoStopForm(int currentMinutes)
        {
            Text = UiLanguage.T("自动停止服务", "Auto-stop service");
            ClientSize = new Size(360, 248);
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
            subtitle.Text = UiLanguage.T("选择关闭，或设置空闲多少分钟后停止",
                "Turn it off, or stop after an idle time");
            Controls.Add(subtitle);

            var card = new CardPanel();
            card.Location = new Point(18, 64);
            card.Size = new Size(324, 116);
            card.BackColor = Color.FromArgb(19, 25, 33);
            card.BorderColor = Color.FromArgb(40, 51, 63);
            card.Radius = 14;
            Controls.Add(card);

            var modeLabel = new Label();
            modeLabel.AutoSize = false;
            modeLabel.Location = new Point(16, 14);
            modeLabel.Size = new Size(46, 24);
            modeLabel.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold, GraphicsUnit.Point);
            modeLabel.ForeColor = Color.FromArgb(226, 233, 241);
            modeLabel.BackColor = Color.Transparent;
            modeLabel.Text = UiLanguage.T("方式", "Mode");
            card.Controls.Add(modeLabel);

            offButton = MakeModeButton(UiLanguage.T("关闭自动停止", "Off"), 68, 10, 100);
            offButton.Click += delegate { SetAutoStopMode(true); };
            card.Controls.Add(offButton);

            minutesButton = MakeModeButton(UiLanguage.T("按分钟停止", "By minutes"), 176, 10, 100);
            minutesButton.Click += delegate { SetAutoStopMode(false); };
            card.Controls.Add(minutesButton);

            minutesLabel = new Label();
            minutesLabel.AutoSize = false;
            minutesLabel.Location = new Point(16, 54);
            minutesLabel.Size = new Size(40, 26);
            minutesLabel.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Bold, GraphicsUnit.Point);
            minutesLabel.ForeColor = Color.FromArgb(226, 233, 241);
            minutesLabel.BackColor = Color.Transparent;
            minutesLabel.Text = UiLanguage.T("空闲", "Idle");
            card.Controls.Add(minutesLabel);

            minutesInput = new SetupInput();
            minutesInput.Location = new Point(68, 50);
            minutesInput.Size = new Size(92, 30);
            minutesInput.Font = new Font("Microsoft YaHei UI", 8.6F, FontStyle.Regular, GraphicsUnit.Point);
            minutesInput.Text = (currentMinutes > 0 ? currentMinutes : 30)
                .ToString(CultureInfo.InvariantCulture);
            card.Controls.Add(minutesInput);

            unitLabel = new Label();
            unitLabel.AutoSize = false;
            unitLabel.Location = new Point(166, 54);
            unitLabel.Size = new Size(86, 26);
            unitLabel.Font = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular, GraphicsUnit.Point);
            unitLabel.ForeColor = Color.FromArgb(126, 139, 153);
            unitLabel.BackColor = Color.Transparent;
            unitLabel.Text = UiLanguage.T("分钟后停止", "minutes idle");
            card.Controls.Add(unitLabel);

            var note = new Label();
            note.AutoSize = false;
            note.Location = new Point(16, 86);
            note.Size = new Size(292, 24);
            note.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            note.ForeColor = Color.FromArgb(106, 119, 133);
            note.BackColor = Color.Transparent;
            note.Text = UiLanguage.T("关闭：不停止；按分钟：空闲后停止（1–10080）。",
                "Off: never; minutes: stop after idle (1–10080).");
            card.Controls.Add(note);

            statusLabel = new Label();
            statusLabel.AutoSize = false;
            statusLabel.Location = new Point(20, 188);
            statusLabel.Size = new Size(320, 18);
            statusLabel.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            statusLabel.ForeColor = Color.FromArgb(219, 132, 132);
            statusLabel.BackColor = Color.Transparent;
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(statusLabel);

            var cancel = MakeButton(UiLanguage.T("取消", "Cancel"), 186, 210, 74, 28, false);
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            Controls.Add(cancel);

            var save = MakeButton(UiLanguage.T("保存", "Save"), 272, 210, 74, 28, true);
            save.Click += delegate { SaveAndClose(); };
            Controls.Add(save);

            SetAutoStopMode(currentMinutes <= 0);

            Shown += delegate
            {
                if (autoStopOff)
                {
                    offButton.Focus();
                }
                else
                {
                    minutesInput.Focus();
                    minutesInput.SelectionStart = 0;
                    minutesInput.SelectionLength = minutesInput.Text.Length;
                }
            };
        }

        private void SetAutoStopMode(bool off)
        {
            autoStopOff = off;
            statusLabel.Text = "";
            minutesLabel.ForeColor = off
                ? Color.FromArgb(106, 119, 133) : Color.FromArgb(226, 233, 241);
            minutesInput.Enabled = !off;
            unitLabel.ForeColor = off
                ? Color.FromArgb(84, 97, 111) : Color.FromArgb(126, 139, 153);
            StyleModeButton(offButton, off);
            StyleModeButton(minutesButton, !off);
            if (!off)
            {
                minutesInput.Focus();
                minutesInput.SelectionStart = 0;
                minutesInput.SelectionLength = minutesInput.Text.Length;
            }
        }

        private static void StyleModeButton(FlatButton button, bool selected)
        {
            button.NormalBack = selected
                ? Color.FromArgb(240, 166, 58) : Color.FromArgb(29, 37, 46);
            button.HoverBack = selected
                ? Color.FromArgb(247, 183, 89) : Color.FromArgb(42, 53, 65);
            button.PressedBack = selected
                ? Color.FromArgb(219, 148, 46) : Color.FromArgb(23, 30, 38);
            button.BorderColor = selected
                ? Color.Transparent : Color.FromArgb(44, 55, 68);
            button.ForeColor = selected
                ? Color.FromArgb(27, 20, 9) : Color.FromArgb(190, 200, 211);
            button.Invalidate();
        }

        private void SaveAndClose()
        {
            int minutes = 0;
            if (!autoStopOff)
            {
                string raw = minutesInput.Text.Trim();
                if (raw.Length == 0 ||
                    !int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes) ||
                    minutes < 1 || minutes > 10080)
                {
                    statusLabel.Text = UiLanguage.T(
                        "请输入 1–10080 分钟；要关闭请选择“关闭自动停止”。",
                        "Enter 1–10080 minutes; choose Off to disable.");
                    return;
                }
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

        private FlatButton MakeModeButton(string text, int x, int y, int w)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, 28);
            button.Font = new Font("Microsoft YaHei UI", 8.1F, FontStyle.Bold, GraphicsUnit.Point);
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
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
