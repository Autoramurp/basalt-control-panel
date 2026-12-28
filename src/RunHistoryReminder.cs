using System;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class RunHistoryReminder : ScaledForm
    {
        private const string Preference = "hide_run_history_reminder";
        private readonly ChoiceCheck remember;
        internal bool DoNotRemind { get { return remember.Checked; } }
        protected internal override bool AllowCloseToTray { get { return false; } }

        internal static bool Suppressed
        {
            get { return LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, Preference) == "1"; }
        }

        internal static bool Suppress()
        {
            return LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath, Preference, "1");
        }

        internal RunHistoryReminder()
        {
            Text = UiLanguage.T("运行记录", "Run history");
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(382, 134);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = MinimizeBox = MaximizeBox = false;
            BackColor = DashboardPalette.WorkspaceBack;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            var clock = new HistoryIconButton {
                Bounds = new Rectangle(12, 12, 32, 32),
                AccessibleName = UiLanguage.T("立即查看", "View now"), TabIndex = 3
            };
            clock.Click += delegate { DialogResult = DialogResult.OK; };
            Controls.Add(clock);
            Controls.Add(new Label {
                Bounds = new Rectangle(46, 13, 320, 29),
                Font = new Font("Microsoft YaHei UI", 11.5F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = Color.Transparent,
                ForeColor = DashboardPalette.Ink,
                Text = UiLanguage.T("本次运行记录已保存", "Run saved")
            });
            Controls.Add(new Label {
                Bounds = new Rectangle(17, 45, 348, 39),
                BackColor = Color.Transparent,
                ForeColor = DashboardPalette.Muted,
                Text = UiLanguage.T("点击主界面左侧的“运行记录”，可查看最近 30 次运行的\r\n解码速度、显存和内存占用。",
                    "Use Run history on the left of the main window to see speed and hardware usage for your last 30 runs.")
            });

            remember = new ChoiceCheck(UiLanguage.T("以后不再提醒", "Don't show again")) {
                Bounds = new Rectangle(18, 90, 146, 30), TabIndex = 2
            };
            Controls.Add(remember);
            var later = CloseChoiceForm.MakeActionButton(
                UiLanguage.T("暂不查看", "Not now"), 175, 89, 88, 32, false);
            var view = CloseChoiceForm.MakeActionButton(
                UiLanguage.T("立即查看", "View now"), 272, 89, 92, 32, true);
            later.TabIndex = 1;
            view.TabIndex = 0;
            later.Click += delegate { DialogResult = DialogResult.Cancel; };
            view.Click += delegate { DialogResult = DialogResult.OK; };
            Controls.Add(later);
            Controls.Add(view);
            AcceptButton = view;
            CancelButton = later;
        }
    }
}
