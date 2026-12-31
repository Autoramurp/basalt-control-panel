using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal sealed class RecordLimit
    {
        internal static readonly RecordLimit Runs = new RecordLimit("run_history_limit", 30, 500);
        internal static readonly RecordLimit Days = new RecordLimit("diagnostics_retention_days", 7, 365);
        internal static readonly RecordLimit Rows = new RecordLimit("log_display_limit", 4000, 20000);
        internal readonly string Key;
        internal readonly int DefaultValue, Maximum;

        private RecordLimit(string key, int initial, int maximum)
        {
            Key = key;
            DefaultValue = initial;
            Maximum = maximum;
        }

        internal bool TryParse(string text, out int value)
        {
            return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value >= 1 && value <= Maximum;
        }

        internal int Value
        {
            get
            {
                int value;
                // Portable installs may initially read a legacy fallback until restart.
                string write = LauncherStorage.PrefsWritePath;
                string raw = LauncherStorage.ReadValue(write, Key);
                if (raw.Length == 0 && !string.Equals(write, LauncherStorage.PrefsReadPath, StringComparison.OrdinalIgnoreCase))
                    raw = LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, Key);
                return TryParse(raw, out value)
                    ? value : DefaultValue;
            }
        }
    }

    internal sealed class RecordLimitDialog : ScaledForm
    {
        protected internal override bool AllowCloseToTray { get { return false; } }
        private readonly RecordLimit[] limits;
        private readonly SetupInput[] inputs;

        internal RecordLimitDialog(bool history)
        {
            limits = history ? new[] { RecordLimit.Runs } : new[] { RecordLimit.Days, RecordLimit.Rows };
            inputs = new SetupInput[limits.Length];
            Text = history ? UiLanguage.T("运行记录上限", "Run history limit")
                : UiLanguage.T("运行日志上限", "Log limits");
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = MinimizeBox = MaximizeBox = false;
            BackColor = DashboardPalette.WorkspaceBack;
            Font = B3Fonts.TextPx(12.5f, FontStyle.Regular);
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;
            int footer = 28 + limits.Length * 48;
            ClientSize = new Size(368, footer + 48);
            for (int i = 0; i < limits.Length; i++)
            {
                string name = history ? UiLanguage.T("保留最近记录（条）", "Recent runs to keep")
                    : i == 0 ? UiLanguage.T("诊断日志保留天数", "Days to keep diagnostic logs")
                    : UiLanguage.T("列表最多显示（条）", "Maximum rows to display");
                int y = 14 + i * 48;
                Controls.Add(new Label {
                    Bounds = new Rectangle(16, y, 228, 20), Text = name, ForeColor = DashboardPalette.Ink
                });
                Controls.Add(new Label {
                    Bounds = new Rectangle(16, y + 20, 228, 20), ForeColor = DashboardPalette.Muted,
                    Text = "1–" + limits[i].Maximum + UiLanguage.T("  ·  默认 ", "  ·  Default ") + limits[i].DefaultValue
                });
                inputs[i] = new SetupInput {
                    Bounds = new Rectangle(250, y + 3, 102, 32), TabIndex = i, AccessibleName = name,
                    Text = limits[i].Value.ToString(CultureInfo.InvariantCulture)
                };
                Controls.Add(inputs[i]);
            }
            var reset = CloseChoiceForm.MakeActionButton(UiLanguage.T("恢复默认", "Defaults"), 16, footer, 98, 32, false);
            reset.Click += delegate {
                for (int i = 0; i < inputs.Length; i++)
                    inputs[i].Text = limits[i].DefaultValue.ToString(CultureInfo.InvariantCulture);
            };
            var cancel = CloseChoiceForm.MakeActionButton(UiLanguage.T("取消", "Cancel"), 176, footer, 84, 32, false);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; };
            var save = CloseChoiceForm.MakeActionButton(UiLanguage.T("保存", "Save"), 268, footer, 84, 32, true);
            save.Click += delegate { SaveLimits(); };
            reset.TabIndex = 2;
            cancel.TabIndex = 3;
            save.TabIndex = 4;
            Controls.AddRange(new Control[] { reset, cancel, save });
            AcceptButton = save;
            CancelButton = cancel;
        }

        private void SaveLimits()
        {
            var updates = new Dictionary<string, string>();
            bool shorten = false;
            for (int i = 0; i < limits.Length; i++)
            {
                int value;
                if (!limits[i].TryParse(inputs[i].Text, out value))
                {
                    UiPrompt.Show(this, inputs[i].AccessibleName + UiLanguage.T(" 请输入整数，范围为 1–", " requires an integer from 1–")
                        + limits[i].Maximum, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    inputs[i].Focus();
                    return;
                }
                if (i == 0) shorten = value < limits[i].Value;
                updates.Add(limits[i].Key, value.ToString(CultureInfo.InvariantCulture));
            }
            if (shorten && UiPrompt.Show(this, UiLanguage.T("保存后将永久删除超出保留范围的旧记录。继续吗？",
                "Older records beyond the new limit will be permanently deleted. Continue?"),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (!LauncherStorage.UpdateValues(LauncherStorage.PrefsWritePath, updates))
            {
                UiPrompt.Show(this, UiLanguage.T("无法保存设置。", "Could not save settings."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            DialogResult = DialogResult.OK;
        }
    }
}
