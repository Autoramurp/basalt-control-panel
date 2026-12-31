using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace BasaltLauncher
{
    internal static class RunHistoryPalette
    {
        internal static Color WindowBack
        {
            get { return DashboardPalette.WorkspaceBack; }
        }

        internal static Color Card
        {
            get { return DashboardPalette.CardBack; }
        }

        internal static Color CardBorder
        {
            get { return DashboardPalette.Line; }
        }

        internal static Color HeaderBack
        {
            get
            {
                if (UiTheme.IsLight)
                    return DashboardPalette.Mix(DashboardPalette.Track, DashboardPalette.CardBack, 0.48f);
                return DashboardPalette.Mix(DashboardPalette.CardBack,
                    DashboardPalette.WorkspaceBack, 0.58f);
            }
        }

        internal static Color InsetCard
        {
            get
            {
                if (UiTheme.IsLight) return DashboardPalette.ButtonBack;
                return DashboardPalette.Mix(DashboardPalette.ButtonBack, DashboardPalette.CardBack, 0.42f);
            }
        }

        internal static Color InsetBorder
        {
            get
            {
                return DashboardPalette.Mix(DashboardPalette.Line, DashboardPalette.CardBack,
                    UiTheme.IsLight ? 0.82f : 0.72f);
            }
        }

        internal static Color SectionBack
        {
            get { return DashboardPalette.TableHeader; }
        }

        internal static Color RowAlt
        {
            get
            {
                return DashboardPalette.Mix(DashboardPalette.Track, InsetCard, UiTheme.IsLight ? 0.16f : 0.18f);
            }
        }

        internal static Color RowHover
        {
            get { return DashboardPalette.ButtonHoverBack; }
        }

        internal static Color RowSelected
        {
            get { return DashboardPalette.SelectionBack; }
        }

        internal static Color Grid
        {
            get { return DashboardPalette.InnerLine; }
        }

        internal static Color Ink
        {
            get { return DashboardPalette.Ink; }
        }

        internal static Color Muted
        {
            get { return DashboardPalette.Muted; }
        }

        internal static Color Faint
        {
            get { return DashboardPalette.Muted; }
        }

        internal static Color Accent
        {
            get { return DashboardPalette.Accent; }
        }

        internal static Color AccentTint
        {
            get { return DashboardPalette.SelectionBack; }
        }

        // Keyboard-focus and hover edges stay neutral: structure is shown with
        // grey contrast, never an amber outline.
        internal static Color FocusBorder
        {
            get { return DashboardPalette.Mix(CardBorder, Ink, 0.45f); }
        }

        internal static Color HoverBorder
        {
            get { return DashboardPalette.Mix(CardBorder, Ink, 0.25f); }
        }

        internal static Color BlueText
        {
            get { return DashboardPalette.Accent; }
        }

        internal static Color WarningText
        {
            get { return DashboardPalette.Warning; }
        }

        internal static Color WarningTint
        {
            get { return DashboardPalette.WarningTint; }
        }

        internal static Color ScrollTrack
        {
            get { return DashboardPalette.TableHeader; }
        }
    }

    internal static class RunHistoryPaint
    {
        internal static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float r = Math.Max(0f, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2f));
            if (r <= 0.01f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            float d = r * 2f;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static int Scale(Control control, int designPixels)
        {
            float scale = UiScale.For(control);
            if (scale <= 0.01f) scale = 1f;
            return Math.Max(1, (int)Math.Round(designPixels * Math.Max(0.5f, scale)));
        }

        internal const TextFormatFlags CenterSingleFlags =
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        internal const TextFormatFlags LeftSingleFlags =
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        internal const TextFormatFlags RightSingleFlags =
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        internal const TextFormatFlags CenterWrapFlags =
            TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak |
            TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl |
            TextFormatFlags.NoPadding;

        internal const TextFormatFlags LeftWrapFlags =
            TextFormatFlags.Left | TextFormatFlags.WordBreak |
            TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl |
            TextFormatFlags.NoPadding;

        internal static int MeasureCenteredWrappedHeight(string text, Font font, int width)
        {
            return UiText.Measure(text ?? "", font,
                new Size(Math.Max(1, width), int.MaxValue), CenterWrapFlags).Height;
        }

        internal static void DrawCenteredSingle(Graphics g, string text, Font font,
            Rectangle bounds, Color color)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            TextRenderer.DrawText(g, text ?? "", font, bounds, color,
                CenterSingleFlags | TextFormatFlags.PreserveGraphicsClipping);
        }

        internal static void DrawLeftSingle(Graphics g, string text, Font font,
            Rectangle bounds, Color color)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            TextRenderer.DrawText(g, text ?? "", font, bounds, color,
                LeftSingleFlags | TextFormatFlags.PreserveGraphicsClipping);
        }

        internal static void DrawRightSingle(Graphics g, string text, Font font,
            Rectangle bounds, Color color)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            TextRenderer.DrawText(g, text ?? "", font, bounds, color,
                RightSingleFlags | TextFormatFlags.PreserveGraphicsClipping);
        }

        internal static void DrawCenteredWrapped(Graphics g, string text, Font font,
            Rectangle bounds, Color color)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            int textHeight = MeasureCenteredWrappedHeight(text, font, bounds.Width);
            int height = Math.Min(bounds.Height, Math.Max(1, textHeight));
            int y = bounds.Y + Math.Max(0, (bounds.Height - height) / 2);
            var centered = new Rectangle(bounds.X, y, bounds.Width, Math.Max(1, textHeight));
            TextRenderer.DrawText(g, text ?? "", font, centered, color,
                CenterWrapFlags | TextFormatFlags.PreserveGraphicsClipping);
        }

        internal static void DrawLeftWrapped(Graphics g, string text, Font font,
            Rectangle bounds, Color color)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            int textHeight = MeasureCenteredWrappedHeight(text, font, bounds.Width);
            int height = Math.Min(bounds.Height, Math.Max(1, textHeight));
            int y = bounds.Y + Math.Max(0, (bounds.Height - height) / 2);
            var aligned = new Rectangle(bounds.X, y, bounds.Width, Math.Max(1, textHeight));
            TextRenderer.DrawText(g, text ?? "", font, aligned, color,
                LeftWrapFlags | TextFormatFlags.PreserveGraphicsClipping);
        }
    }

    internal sealed class RunHistoryColumn
    {
        internal string Header;
        internal float Weight;
        internal bool RightAlign;
        internal bool Wrap;

        internal RunHistoryColumn(string header, float weight, bool rightAlign, bool wrap)
        {
            Header = header ?? "";
            Weight = weight;
            RightAlign = rightAlign;
            Wrap = wrap;
        }
    }

    internal sealed class RunHistoryRow
    {
        internal string[] Cells;
        internal string[] Labels;
        internal int Tone; // 0 normal, 1 warning
        internal string Tooltip = "";

        internal RunHistoryRow(int tone, params string[] cells)
        {
            Tone = tone;
            Cells = cells ?? new string[0];
        }
    }

    internal sealed class RunHistorySection
    {
        internal string Title = "";
        internal string Subtitle = "";
        internal string Footer = "";
        internal bool HideHeader;
        internal List<RunHistoryColumn> Columns = new List<RunHistoryColumn>();
        internal List<RunHistoryRow> Rows = new List<RunHistoryRow>();
    }

    internal static class RunHistoryContent
    {
        internal static string StatusLabel(string status)
        {
            string s = (status ?? "").ToLowerInvariant();
            if (s == "running") return UiLanguage.T("运行中/未结束", "Running/unfinished");
            if (s == "console_exit") return UiLanguage.T("控制台退出", "Console exited");
            if (s == "manual_stop") return UiLanguage.T("手动停止", "Stopped manually");
            if (s == "external_stop" || s == "runtime_exit") return UiLanguage.T("服务退出", "Service exited");
            if (s == "service_replaced") return UiLanguage.T("服务替换", "Service replaced");
            if (s == "auto_stop") return UiLanguage.T("自动停止", "Auto stop");
            if (s == "model_switch") return UiLanguage.T("切换模型", "Model switch");
            if (s == "rollback") return UiLanguage.T("回滚", "Rollback");
            if (s == "restart") return UiLanguage.T("重启", "Restart");
            return string.IsNullOrEmpty(status) ? "—" : status;
        }

        internal static string ProfileLabel(string profile)
        {
            string s = (profile ?? "").ToLowerInvariant();
            if (s == "quality") return UiLanguage.T("质量", "Quality");
            if (s == "balanced") return UiLanguage.T("平衡", "Balanced");
            if (s == "speed") return UiLanguage.T("速度", "Speed");
            if (s == "custom") return UiLanguage.T("自定义", "Custom");
            return string.IsNullOrEmpty(profile) ? UiLanguage.T("自定义", "Custom") : profile;
        }

        internal static string FormatNumber(double value, string format)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return "N/A";
            return value.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string TrimScaled(double value)
        {
            return value.ToString("F2", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
        }

        internal static string FormatTokenCount(long count)
        {
            if (count < 0) count = 0;
            if (!UiLanguage.English)
            {
                if (count >= 1000000000000L)
                    return TrimScaled(count / 1000000000000.0) + " 万亿 token";
                if (count >= 100000000L)
                    return TrimScaled(count / 100000000.0) + " 亿 token";
                if (count >= 10000L)
                    return TrimScaled(count / 10000.0) + " 万 token";
                return count.ToString(CultureInfo.InvariantCulture) + " token";
            }
            if (count >= 1000000000000L)
                return TrimScaled(count / 1000000000000.0) + "T token";
            if (count >= 1000000000L)
                return TrimScaled(count / 1000000000.0) + "B token";
            if (count >= 1000000L)
                return TrimScaled(count / 1000000.0) + "M token";
            if (count >= 1000L)
                return TrimScaled(count / 1000.0) + "K token";
            return count.ToString(CultureInfo.InvariantCulture) + " token";
        }

        private static string RateCell(int samples, double value, string format)
        {
            if (samples <= 0 || double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return "—";
            return FormatNumber(value, format);
        }

        private static string RangeCell(int samples, double value, string format)
        {
            // A minimum/maximum range needs at least two valid requests or
            // samples; a single value is shown only in the average column.
            if (samples < 2) return "—";
            return RateCell(samples, value, format);
        }

        internal static bool IsLegacyStats(RunRequestSummary q)
        {
            return q == null || q.ScopeVersion < 2;
        }

        internal static string LeftRateText(RunRecord run)
        {
            if (run == null) return "—";
            RunRequestSummary q = run.Requests ?? new RunRequestSummary();
            if (!IsLegacyStats(q))
            {
                if (q.ActualDecodeSamples > 0 && q.ActualDecodeTokS > 0 &&
                    !double.IsNaN(q.ActualDecodeTokS) && !double.IsInfinity(q.ActualDecodeTokS))
                {
                    return FormatNumber(q.ActualDecodeTokS, "F1") + " tok/s";
                }
                return "—";
            }
            if (q.DecodeSamples > 0 && q.DecodeTokS > 0 &&
                !double.IsNaN(q.DecodeTokS) && !double.IsInfinity(q.DecodeTokS))
            {
                return FormatNumber(q.DecodeTokS, "F1") + " tok/s†";
            }
            return "—";
        }

        internal static string LeftRateTooltip(RunRecord run)
        {
            if (run == null) return "";
            RunRequestSummary q = run.Requests ?? new RunRequestSummary();
            if (!IsLegacyStats(q))
            {
                if (q.ActualDecodeSamples > 0 && ValidPositiveRate(q.ActualDecodeTokS))
                {
                    return UiLanguage.T(
                        "实际解码均速 " + FormatNumber(q.ActualDecodeTokS, "F1") + " tok/s（有效输出 ÷ 解码耗时）",
                        "Actual decode mean " + FormatNumber(q.ActualDecodeTokS, "F1") + " tok/s (valid output ÷ decode time)");
                }
                return UiLanguage.T("实际解码均速不可用", "Actual decode mean unavailable");
            }
            if (q.DecodeSamples > 0 && ValidPositiveRate(q.DecodeTokS))
            {
                return UiLanguage.T(
                    "旧记录：仅自然完成(stop)合并均速 " + FormatNumber(q.DecodeTokS, "F1") + " tok/s（无运行采样）",
                    "Legacy record: stop-only merged mean " + FormatNumber(q.DecodeTokS, "F1") + " tok/s (no runtime samples)");
            }
            return UiLanguage.T("旧记录：解码均速不可用", "Legacy record: decode mean unavailable");
        }

        internal static string StatusShortLabel(string status)
        {
            string s = (status ?? "").ToLowerInvariant();
            if (s == "running") return UiLanguage.T("运行中", "Running");
            if (s == "console_exit") return UiLanguage.T("控制台退出", "Console exit");
            if (s == "manual_stop") return UiLanguage.T("手动停止", "Manual stop");
            if (s == "external_stop" || s == "runtime_exit") return UiLanguage.T("服务退出", "Exited");
            if (s == "service_replaced") return UiLanguage.T("服务替换", "Replaced");
            if (s == "auto_stop") return UiLanguage.T("自动停止", "Auto stop");
            if (s == "model_switch") return UiLanguage.T("切换模型", "Model switch");
            if (s == "rollback") return UiLanguage.T("回滚", "Rollback");
            if (s == "restart") return UiLanguage.T("重启", "Restart");
            return string.IsNullOrEmpty(status) ? "—" : status;
        }

        // Short status tokens for the narrow 1:3 list column; the full label
        // stays available in the hover tooltip and on the right details pane.
        internal static string StatusCompactLabel(string status)
        {
            string s = (status ?? "").ToLowerInvariant();
            if (s == "running") return UiLanguage.T("运行", "Run");
            if (s == "console_exit") return UiLanguage.T("退出", "Exit");
            if (s == "manual_stop") return UiLanguage.T("手动停", "Stop");
            if (s == "external_stop" || s == "runtime_exit") return UiLanguage.T("已停止", "Exited");
            if (s == "service_replaced") return UiLanguage.T("替换", "Replaced");
            if (s == "auto_stop") return UiLanguage.T("自动停", "Auto");
            if (s == "model_switch") return UiLanguage.T("切换", "Switch");
            if (s == "rollback") return UiLanguage.T("回滚", "Rollback");
            if (s == "restart") return UiLanguage.T("重启", "Restart");
            return StatusShortLabel(status);
        }

        internal static string FormatListTimestamp(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "—";
            DateTime parsed;
            if (DateTime.TryParseExact(raw, new[] { "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm:ss" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
            {
                if (parsed.Year == DateTime.Now.Year)
                    return parsed.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
                return parsed.ToString("yy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
            return raw.Replace('T', ' ');
        }

        internal static string FormatTimestamp(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "—";
            return raw.Replace('T', ' ');
        }

        internal static string MissingTimingText(int missing)
        {
            if (missing <= 0) return "";
            return UiLanguage.T("另有 " + missing.ToString(CultureInfo.InvariantCulture) +
                " 条缺少有效耗时，未计入速率",
                " +" + missing.ToString(CultureInfo.InvariantCulture) +
                " without valid timing, excluded from rate");
        }

        private static string AppendNote(string note, int missing)
        {
            string extra = MissingTimingText(missing);
            if (string.IsNullOrEmpty(extra)) return note ?? "";
            if (string.IsNullOrEmpty(note)) return extra;
            return note + " · " + extra;
        }

        private static RunHistorySection TwoColumn(string title, string subtitle,
            params RunHistoryColumn[] columns)
        {
            var section = new RunHistorySection();
            section.Title = title ?? "";
            section.Subtitle = subtitle ?? "";
            if (columns != null) section.Columns.AddRange(columns);
            return section;
        }

        private static RunHistorySection TwoColumnSection(string title)
        {
            return TwoColumn(title, "",
                new RunHistoryColumn(UiLanguage.T("项目", "Item"), 0.50f, false, false),
                new RunHistoryColumn(UiLanguage.T("内容", "Value"), 0.50f, false, true));
        }

        private static void AddKeyValue(RunHistorySection section, string key, string value, int tone)
        {
            section.Rows.Add(new RunHistoryRow(tone, key ?? "—", value ?? "—"));
        }

        private static string PhaseTitle(string phase)
        {
            if (phase == "load") return UiLanguage.T("加载", "load");
            if (phase == "prefill") return UiLanguage.T("预填充", "prefill");
            if (phase == "decode") return UiLanguage.T("解码", "decode");
            if (phase == "idle") return UiLanguage.T("空闲", "idle");
            return phase ?? "";
        }

        internal static string MetricLabel(string key)
        {
            switch (key)
            {
                case "cpuPct": return UiLanguage.T("系统 CPU (%)", "System CPU (%)");
                case "gpuPct": return "GPU " + UiLanguage.T("使用率 (%)", "util (%)");
                case "gpuTempC": return "GPU " + UiLanguage.T("温度 (°C)", "temp (°C)");
                case "gpuPowerW": return "GPU " + UiLanguage.T("功耗 (W)", "power (W)");
                case "systemRamUsedMiB": return UiLanguage.T("整机内存已用 (MiB)", "System RAM used (MiB)");
                case "processTreeRssMiB": return UiLanguage.T("进程树工作集 (MiB)", "Process-tree RSS (MiB)");
                case "vramUsedMiB": return UiLanguage.T("总显存已用 (MiB)", "Total VRAM used (MiB)");
                case "diskReadKiBps": return UiLanguage.T("系统磁盘读 (KiB/s)", "System disk read (KiB/s)");
                case "diskWriteKiBps": return UiLanguage.T("系统磁盘写 (KiB/s)", "System disk write (KiB/s)");
                case "procReadKiBps": return UiLanguage.T("进程树读 (KiB/s)", "Process read (KiB/s)");
                case "procWriteKiBps": return UiLanguage.T("进程树写 (KiB/s)", "Process write (KiB/s)");
            }
            if (key != null && key.StartsWith("vramGpu", StringComparison.Ordinal) &&
                key.EndsWith("MiB", StringComparison.Ordinal))
            {
                string index = key.Substring(7, key.Length - 10);
                return "GPU " + index + UiLanguage.T(" 显存 (MiB)", " VRAM (MiB)");
            }
            return key ?? "—";
        }

        internal static string HardwareLabel(string key)
        {
            switch (key)
            {
                case "cpu": return "CPU";
                case "gpus": return UiLanguage.T("显卡", "GPUs");
                case "os": return UiLanguage.T("操作系统", "OS");
                case "ram_available_gib": return UiLanguage.T("可用内存 (GiB)", "Available RAM (GiB)");
                case "ram_total_gib": return UiLanguage.T("物理内存 (GiB)", "Total RAM (GiB)");
                case "vram_total_gib": return UiLanguage.T("显存总量 (GiB)", "Total VRAM (GiB)");
            }
            return key ?? "—";
        }

        private static readonly string[] PhaseMetricOrder =
        {
            "cpuPct", "gpuPct", "gpuTempC", "gpuPowerW",
            "systemRamUsedMiB", "processTreeRssMiB", "vramUsedMiB",
            "diskReadKiBps", "diskWriteKiBps", "procReadKiBps", "procWriteKiBps"
        };

internal static string RunTitle(RunRecord run)
        {
            if (run == null) return "—";
            string time = FormatTitleTime(run.StartedAt);
            string model = string.IsNullOrEmpty(run.ModelAlias) ? "—" : run.ModelAlias;
            return time + " · " + model;
        }

        internal static string RunSubtitle(RunRecord run)
        {
            if (run == null) return "";
            var parts = new List<string>();
            parts.Add(ProfileLabel(run.Profile));
            string context = run.ContextLabel;
            if (string.IsNullOrEmpty(context) && run.ContextTokens > 0)
                context = FormatUsageToken(run.ContextTokens);
            if (!string.IsNullOrEmpty(context)) parts.Add(context);
            parts.Add(UiLanguage.T("时长 ", "Duration ") + RunDurationText(run));
            string status = StatusShortLabel(run.Status);
            if (run.Partial) status += UiLanguage.T("（部分）", " (partial)");
            if (!string.IsNullOrEmpty(status)) parts.Add(status);
            return string.Join(" · ", parts.ToArray());
        }

        private static bool TryParseRunTime(string raw, out DateTime parsed)
        {
            parsed = default(DateTime);
            if (string.IsNullOrEmpty(raw)) return false;
            if (DateTime.TryParseExact(raw,
                new[] { "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.fff" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return true;
            return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);
        }

        private static string FormatTitleTime(string raw)
        {
            DateTime parsed;
            if (TryParseRunTime(raw, out parsed))
                return parsed.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            return string.IsNullOrEmpty(raw) ? "—" : raw.Replace('T', ' ');
        }

        internal static string RunDurationText(RunRecord run)
        {
            if (run == null) return "—";
            DateTime start;
            DateTime end;
            if (!TryParseRunTime(run.StartedAt, out start) || !TryParseRunTime(run.EndedAt, out end))
                return "—";
            double seconds = (end - start).TotalSeconds;
            if (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return "—";
            int total = (int)Math.Round(seconds);
            if (total < 60)
                return UiLanguage.T(total + " 秒", total + "s");
            int minutes = total / 60;
            int rest = total % 60;
            if (minutes < 60)
                return UiLanguage.T(minutes + " 分 " + rest + " 秒", minutes + "m " + rest + "s");
            int hours = minutes / 60;
            minutes %= 60;
            return UiLanguage.T(hours + " 小时 " + minutes + " 分", hours + "h " + minutes + "m");
        }

        internal static List<RunHistorySection> Build(RunRecord run)
        {
            return Build(run, false);
        }

        internal static List<RunHistorySection> Build(RunRecord run, bool expanded)
        {
            var sections = new List<RunHistorySection>();
            if (run == null) return sections;
            sections.AddRange(BuildCompactSections(run));
            if (expanded) sections.AddRange(BuildExpandedSections(run));
            return sections;
        }

        internal static List<RunHistorySection> BuildCompactSections(RunRecord run)
        {
            var sections = new List<RunHistorySection>();
            if (run == null) return sections;
            RunRequestSummary q = run.Requests ?? new RunRequestSummary();

            // Speed: always show overall average / best / peak table.
            RunBenchSummary bench = RunHistoryStore.TryExtractBenchSummary(q);
            string speedSubtitle = "";
            if (IsLegacyStats(q))
            {
                speedSubtitle = q.RuntimeRates == null
                    ? UiLanguage.T("旧记录：均值仅自然完成(stop)，运行采样未采集",
                        "Old record: averages stop-only; runtime sampling not collected")
                    : UiLanguage.T("旧记录：均值仅自然完成(stop)，最高取运行采样",
                        "Old record: averages stop-only; peak from runtime samples");
            }
            RunHistorySection speed = TwoColumn(UiLanguage.T("速度", "Speed"), speedSubtitle,
                new RunHistoryColumn(UiLanguage.T("指标", "Metric"), 0.28f, false, false),
                new RunHistoryColumn(UiLanguage.T("全程平均", "Average"), 0.24f, true, false),
                new RunHistoryColumn(UiLanguage.T("单请求最佳", "Best req"), 0.24f, true, false),
                new RunHistoryColumn(UiLanguage.T("采样最高", "Peak sample"), 0.24f, true, false));
            var decodeRow = new RunHistoryRow(0,
                UiLanguage.T("解码 tok/s", "Decode tok/s"),
                SpeedAverage(q, true),
                SpeedBestRequest(q, true),
                SpeedSampleMax(q, true));
            decodeRow.Tooltip = SpeedTooltip(q, true);
            speed.Rows.Add(decodeRow);
            var prefillRow = new RunHistoryRow(0,
                UiLanguage.T("预填充 tok/s", "Prefill tok/s"),
                SpeedAverage(q, false),
                SpeedBestRequest(q, false),
                SpeedSampleMax(q, false));
            prefillRow.Tooltip = SpeedTooltip(q, false);
            speed.Rows.Add(prefillRow);
            sections.Add(speed);

            // 4-item Bench breakdown: always visible (shows "—" when Bench was not run in this session).
            string convLabel = UiLanguage.T("日常对话", "Conversation");
            string structLabel = UiLanguage.T("结构化 JSON", "Structured JSON");
            string proseLabel = UiLanguage.T("长文写作", "Prose");
            string prefillLabel = FormatBenchPrefillLabel(bench != null ? bench.PrefillLabel : "Prefill (16K)");
            RunHistorySection benchSection = TwoColumn(
                "Bench (tok/s)", "",
                new RunHistoryColumn("", 0.31f, false, false),
                new RunHistoryColumn("", 0.19f, true, false),
                new RunHistoryColumn("", 0.31f, false, false),
                new RunHistoryColumn("", 0.19f, true, false));
            benchSection.HideHeader = true;
            if (bench != null)
            {
                var row1 = new RunHistoryRow(0,
                    convLabel,
                    FormatNumber(bench.ConversationTokS, "F1"),
                    structLabel,
                    FormatNumber(bench.StructuredJsonTokS, "F1"));
                row1.Tooltip = UiLanguage.T(
                    "日常对话（Conversation 解码）: ",
                    "Conversation (Q&A decode): ") + FormatNumber(bench.ConversationTokS, "F1") + " tok/s · " +
                    UiLanguage.T(
                        "结构化 JSON（Structured JSON 解码）: ",
                        "Structured JSON (structured output decode): ") + FormatNumber(bench.StructuredJsonTokS, "F1") + " tok/s";
                benchSection.Rows.Add(row1);
                var row2 = new RunHistoryRow(0,
                    proseLabel,
                    FormatNumber(bench.ProseTokS, "F1"),
                    prefillLabel,
                    Math.Round(bench.Prefill16kTokS).ToString("N0", CultureInfo.InvariantCulture));
                row2.Tooltip = UiLanguage.T(
                    "长文写作（Prose 解码）: ",
                    "Prose (essay decode): ") + FormatNumber(bench.ProseTokS, "F1") + " tok/s · " +
                    prefillLabel + ": " + FormatNumber(bench.Prefill16kTokS, "F1") + " tok/s (" +
                    bench.PrefillPromptTokens.ToString("N0", CultureInfo.InvariantCulture) + " token / " +
                    FormatNumber(bench.PrefillPromptMs / 1000.0, "F2") + " s)";
                benchSection.Rows.Add(row2);
            }
            else
            {
                string emptyTip = UiLanguage.T(
                    "本次运行未执行 4 项 Bench 测试，无单项数据；运行后会自动识别并填入",
                    "4-item Bench was not run in this session; values populate automatically after running Bench");
                var row1 = new RunHistoryRow(0, convLabel, "—", structLabel, "—");
                row1.Tooltip = emptyTip;
                var row2 = new RunHistoryRow(0, proseLabel, "—", prefillLabel, "—");
                row2.Tooltip = emptyTip;
                benchSection.Rows.Add(row1);
                benchSection.Rows.Add(row2);
            }
            sections.Add(benchSection);

            // Usage: 3-column x 2-row centered token grid plus one compact status line.
            RunHistorySection usage = TwoColumn(UiLanguage.T("用量（Token）", "Usage (Token)"), "",
                new RunHistoryColumn("", 1f, false, true),
                new RunHistoryColumn("", 1f, false, true),
                new RunHistoryColumn("", 1f, false, true));
            usage.HideHeader = true;
            string inputText, outputText, totalText, cachedText, newReadText, hitText;
            UsageTokenValues(q, out inputText, out outputText, out totalText,
                out cachedText, out newReadText, out hitText);
            string usageTip = UiLanguage.T(
                "按所有请求累计，输入包含缓存复用，多轮上下文可能重复计入；总量不代表单次上下文占用",
                "Cumulative across all requests; input includes cache reuse and multi-turn context may be counted repeatedly; total is not single-context occupancy");
            var usageRow1 = new RunHistoryRow(0, inputText, outputText, totalText);
            usageRow1.Labels = new[]
            {
                UiLanguage.T("输入", "Input"),
                UiLanguage.T("输出", "Output"),
                UiLanguage.T("总量", "Total")
            };
            usageRow1.Tooltip = usageTip;
            var usageRow2 = new RunHistoryRow(0, cachedText, newReadText, hitText);
            usageRow2.Labels = new[]
            {
                UiLanguage.T("缓存命中", "Cache hit"),
                UiLanguage.T("新读", "New read"),
                UiLanguage.T("缓存命中率", "Cache hit rate")
            };
            usageRow2.Tooltip = usageTip;
            usage.Rows.Add(usageRow1);
            usage.Rows.Add(usageRow2);
            usage.Footer = UsageStatusText(q);
            sections.Add(usage);

            // Hardware: unified 2-row compact block (power/temp & draft/expert live in More details).
            RunHistorySection hardware = TwoColumnSection(UiLanguage.T("硬件", "Hardware"));
            hardware.HideHeader = true;
            AddCompactBenchHardwareRows(hardware, run);
            sections.Add(hardware);
            return sections;
        }

        private static string FormatBenchPrefillLabel(string raw)
        {
            string text = string.IsNullOrEmpty(raw) ? "Prefill (16K)" : raw;
            if (UiLanguage.English) return text;
            if (text.StartsWith("Prefill", StringComparison.OrdinalIgnoreCase))
                return "预填充" + text.Substring("Prefill".Length);
            return text;
        }

        private static bool ValidPositiveRate(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
        }

        private static RunRuntimeRateStats RuntimeStats(RunRequestSummary q, bool decode)
        {
            if (q == null || q.RuntimeRates == null) return null;
            return decode ? q.RuntimeRates.Decode : q.RuntimeRates.Prefill;
        }

        internal static string SpeedAverage(RunRequestSummary q, bool decode)
        {
            if (q == null) return "—";
            if (IsLegacyStats(q))
            {
                int samples = decode ? q.DecodeSamples : q.PrefillSamples;
                double value = decode ? q.DecodeTokS : q.PrefillTokS;
                return samples > 0 && ValidPositiveRate(value) ? FormatNumber(value, "F1") : "—";
            }
            int actualSamples = decode ? q.ActualDecodeSamples : q.ActualPrefillSamples;
            double actualValue = decode ? q.ActualDecodeTokS : q.ActualPrefillTokS;
            return actualSamples > 0 && ValidPositiveRate(actualValue) ? FormatNumber(actualValue, "F1") : "—";
        }

        internal static string SpeedBestRequest(RunRequestSummary q, bool decode)
        {
            if (q == null) return "—";
            double value;
            if (IsLegacyStats(q))
            {
                int samples = decode ? q.DecodeSamples : q.PrefillSamples;
                value = decode ? q.DecodeMaxTokS : q.PrefillMaxTokS;
                return samples > 0 && ValidPositiveRate(value) ? FormatNumber(value, "F1") : "—";
            }
            value = decode ? q.BestDecodeTokS : q.BestPrefillTokS;
            if (!ValidPositiveRate(value))
                value = decode ? q.ActualDecodeMaxTokS : q.ActualPrefillMaxTokS;
            if (!ValidPositiveRate(value))
                value = decode ? q.DecodeMaxTokS : q.PrefillMaxTokS;
            return ValidPositiveRate(value) ? FormatNumber(value, "F1") : "—";
        }

        internal static string SpeedSampleMax(RunRequestSummary q, bool decode)
        {
            if (q == null) return UiLanguage.T("未采到", "Not sampled");
            if (IsLegacyStats(q))
            {
                RunRuntimeRateStats stats = RuntimeStats(q, decode);
                if (stats == null || stats.Samples <= 0 || !ValidPositiveRate(stats.MaxTokS))
                    return UiLanguage.T("未采到", "Not sampled");
                return FormatNumber(stats.MaxTokS, "F1");
            }
            double peak = RunHistoryStore.EffectivePeakRate(q, decode);
            if (!ValidPositiveRate(peak))
                return UiLanguage.T("未采到", "Not sampled");
            return FormatNumber(peak, "F1");
        }

        private static string SpeedTooltip(RunRequestSummary q, bool decode)
        {
            string phase = decode ? UiLanguage.T("解码", "Decode") : UiLanguage.T("预填充", "Prefill");
            RunRuntimeRateStats stats = RuntimeStats(q, decode);
            string prefillNote = !decode && q != null && q.ActualPrefillShortSkippedCount > 0
                ? UiLanguage.T("；已跳过短提示 " + q.ActualPrefillShortSkippedCount + " 条（<512 新读）",
                    "; skipped " + q.ActualPrefillShortSkippedCount + " short prompts (<512 new)")
                : "";
            if (stats == null)
            {
                return (IsLegacyStats(q)
                    ? UiLanguage.T("旧记录未采集运行采样；均值为自然完成(stop)请求合并值",
                        "Old record has no runtime samples; average is the stop-only merged value")
                    : UiLanguage.T("未采集运行采样；平均按有效 token 和耗时计算",
                        "Runtime sampling not collected; average uses valid tokens ÷ time")) + prefillNote;
            }
            if (stats.Samples <= 0)
            {
                string empty = UiLanguage.T(phase + "：未采到有效运行采样点；最高融合单请求与 /metrics.best",
                    phase + ": no valid runtime sample points; peak fuses single-request and /metrics.best") + prefillNote;
                if (stats.MixedConcurrencySkipped > 0)
                    empty += UiLanguage.T("；混合并发漏采 " + stats.MixedConcurrencySkipped + " 次",
                        "; mixed concurrency skipped " + stats.MixedConcurrencySkipped + " polls");
                return empty;
            }
            string method;
            if (stats.Samples == 1)
                method = UiLanguage.T("仅采到 1 点", "only 1 point sampled");
            else if (stats.MeanTimeWeighted)
                method = UiLanguage.T("时间加权", "time-weighted");
            else
                method = UiLanguage.T("样本算术平均", "arithmetic mean of samples");
            string text = UiLanguage.T(
                phase + "：采样点数 " + stats.Samples + " · 覆盖 " +
                FormatNumber(stats.CoveredSeconds, "F2") + " s · " + method +
                "；单请求最佳取引擎 best 与有效请求最大值，采样最高融合运行峰值",
                phase + ": " + stats.Samples + " sample points · covered " +
                FormatNumber(stats.CoveredSeconds, "F2") + " s · " + method +
                "; best req uses engine best and valid requests, peak sample fuses runtime maximum") + prefillNote;
            if (stats.MixedConcurrencySkipped > 0)
                text += UiLanguage.T("；混合并发漏采 " + stats.MixedConcurrencySkipped + " 次",
                    "; mixed concurrency skipped " + stats.MixedConcurrencySkipped + " polls");
            return text;
        }

        internal static string FormatUsageToken(long count)
        {
            if (count < 0) count = 0;
            if (count >= 10000000L) return FormatTokenCount(count);
            return count.ToString(CultureInfo.InvariantCulture) + " token";
        }

        internal static string UsageRequestsText(RunRequestSummary q)
        {
            if (q == null) return UiLanguage.T("请求 0", "Requests 0");
            string text = UiLanguage.T("请求 ", "Requests ") + q.TotalRequests.ToString(CultureInfo.InvariantCulture) +
                UiLanguage.T(" · 完成 ", " · stop ") + q.CompletedCount +
                UiLanguage.T(" · 取消 ", " · cancelled ") + q.CancelledCount;
            if (q.LengthCount > 0)
                text += UiLanguage.T(" · 截断 ", " · truncated ") + q.LengthCount;
            if (q.ErrorCount > 0)
                text += UiLanguage.T(" · 错误 ", " · error ") + q.ErrorCount;
            if (q.OtherCount > 0)
                text += UiLanguage.T(" · 未知 ", " · unknown ") + q.OtherCount;
            int missing = IsLegacyStats(q)
                ? q.DecodeMissingCount + q.PrefillMissingCount + q.WallTimingMissingCount
                : q.ActualDecodeMissingCount + q.ActualPrefillMissingCount + q.ActualWallTimingMissingCount;
            if (missing > 0)
                text += UiLanguage.T(" · 缺失 ", " · missing timing ") + missing;
            int skipped = 0;
            if (q.RuntimeRates != null)
            {
                if (q.RuntimeRates.Decode != null) skipped += q.RuntimeRates.Decode.MixedConcurrencySkipped;
                if (q.RuntimeRates.Prefill != null) skipped += q.RuntimeRates.Prefill.MixedConcurrencySkipped;
            }
            if (skipped > 0)
                text += UiLanguage.T(" · 漏采 ", " · missed samples ") + skipped;
            return text;
        }

        internal static string FirstTokenAverageText(RunRequestSummary q)
        {
            if (q == null) return "—";
            if (IsLegacyStats(q))
            {
                return q.FirstTokenSamples > 0 && q.FirstTokenMeanS >= 0
                    ? FormatNumber(q.FirstTokenMeanS, "F3") + " s" : "—";
            }
            return q.ActualFirstTokenSamples > 0 && q.ActualFirstTokenMeanS >= 0
                ? FormatNumber(q.ActualFirstTokenMeanS, "F3") + " s" : "—";
        }

        internal static string UsageStatusText(RunRequestSummary q)
        {
            return UsageRequestsText(q) + UiLanguage.T("　　", "  ") +
                UiLanguage.T("平均首 token ", "Avg first token ") + FirstTokenAverageText(q);
        }

        internal static string FormatUsageInteger(long count)
        {
            return Math.Max(0L, count).ToString("N0", CultureInfo.InvariantCulture);
        }

        internal static void UsageTokenValues(RunRequestSummary q,
            out string inputText, out string outputText, out string totalText,
            out string cachedText, out string newReadText, out string hitRateText)
        {
            const string dash = "—";
            inputText = outputText = totalText = cachedText = newReadText = hitRateText = dash;
            if (q == null) return;
            long input = q.PromptTokens;
            long cached = q.ReusedTokens;
            long output = q.OutputTokens;
            if (input < 0 || cached < 0 || output < 0) return;
            // Legacy records with all cumulative token fields at zero have no
            // trustworthy usage payload; do not fabricate zeros for them.
            if (IsLegacyStats(q) && input == 0 && cached == 0 && output == 0) return;
            inputText = FormatUsageInteger(input);
            outputText = FormatUsageInteger(output);
            decimal total = (decimal)input + (decimal)output;
            totalText = total.ToString("N0", CultureInfo.InvariantCulture);
            if (cached > input)
            {
                // Inconsistent cumulative values: never show a negative new-read
                // count or a hit rate above 100%.
                cachedText = dash;
                newReadText = dash;
                hitRateText = dash;
                return;
            }
            cachedText = FormatUsageInteger(cached);
            newReadText = FormatUsageInteger(input - cached);
            if (input <= 0)
            {
                hitRateText = dash;
                return;
            }
            double rate = (double)cached / (double)input * 100.0;
            if (double.IsNaN(rate) || double.IsInfinity(rate) || rate < 0) rate = 0;
            if (rate > 100) rate = 100;
            hitRateText = rate.ToString("F1", CultureInfo.InvariantCulture) + "%";
        }

        private static bool TryPhasePeak(RunRecord run, string key, out double peak)
        {
            peak = 0;
            bool found = false;
            if (run == null || run.Phases == null || string.IsNullOrEmpty(key)) return false;
            foreach (var pair in run.Phases)
            {
                RunPhaseStats phase = pair.Value;
                if (phase == null || phase.Values == null) continue;
                MetricStats stats;
                if (!phase.Values.TryGetValue(key, out stats) || stats == null || stats.Count <= 0) continue;
                double value = stats.Max;
                if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) continue;
                if (!found || value > peak) peak = value;
                found = true;
            }
            return found;
        }

        private static bool TryPhaseMean(RunRecord run, string phaseName, string key, out double mean)
        {
            mean = 0;
            if (run == null || run.Phases == null) return false;
            RunPhaseStats phase;
            if (!run.Phases.TryGetValue(phaseName, out phase) || phase == null || phase.Values == null)
                return false;
            MetricStats stats;
            if (!phase.Values.TryGetValue(key, out stats) || stats == null || stats.Count <= 0)
                return false;
            double value = stats.Mean;
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) return false;
            mean = value;
            return true;
        }

        private static string PeakGiBText(double mib)
        {
            if (double.IsNaN(mib) || double.IsInfinity(mib) || mib <= 0) return "—";
            return FormatNumber(mib / 1024.0, "F1") + " GiB";
        }

        private static SortedDictionary<int, double> CollectGpuVramPeaks(RunRecord run)
        {
            var gpuPeaks = new SortedDictionary<int, double>();
            if (run != null && run.Phases != null)
            {
                foreach (var pair in run.Phases)
                {
                    RunPhaseStats phase = pair.Value;
                    if (phase == null || phase.Values == null) continue;
                    foreach (var val in phase.Values)
                    {
                        string key = val.Key ?? "";
                        if (!key.StartsWith("vramGpu", StringComparison.Ordinal) ||
                            !key.EndsWith("MiB", StringComparison.Ordinal)) continue;
                        string digits = key.Substring(7, key.Length - 10);
                        int index;
                        if (!int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
                            continue;
                        MetricStats stats = val.Value;
                        if (stats == null || stats.Count <= 0) continue;
                        double value = stats.Max;
                        if (double.IsNaN(value) || double.IsInfinity(value) || value < 0) continue;
                        double previous;
                        if (!gpuPeaks.TryGetValue(index, out previous) || value > previous)
                            gpuPeaks[index] = value;
                    }
                }
            }
            return gpuPeaks;
        }

        private static void AddCompactBenchHardwareRows(RunHistorySection hardware, RunRecord run)
        {
            double ram;
            bool hasRam = TryPhasePeak(run, "systemRamUsedMiB", out ram);
            string ramText = hasRam ? PeakGiBText(ram) : "—";
            SortedDictionary<int, double> gpuPeaks = CollectGpuVramPeaks(run);
            if (gpuPeaks.Count == 1)
            {
                foreach (var gpu in gpuPeaks)
                {
                    AddKeyValue(hardware,
                        UiLanguage.T("内存 / GPU " + (gpu.Key + 1) + " 显存峰值",
                            "RAM / GPU " + (gpu.Key + 1) + " VRAM peak"),
                        ramText + " / " + PeakGiBText(gpu.Value), 0);
                }
            }
            else if (gpuPeaks.Count > 1)
            {
                var vParts = new List<string>();
                foreach (var gpu in gpuPeaks) vParts.Add(PeakGiBText(gpu.Value));
                AddKeyValue(hardware,
                    UiLanguage.T("内存 / GPU 显存峰值", "RAM / GPU VRAM peak"),
                    ramText + " / " + string.Join(" + ", vParts.ToArray()), 0);
            }
            else
            {
                double totalVram;
                bool hasVram = TryPhasePeak(run, "vramUsedMiB", out totalVram);
                AddKeyValue(hardware,
                    UiLanguage.T("内存 / GPU 显存峰值", "RAM / GPU VRAM peak"),
                    ramText + " / " + (hasVram ? PeakGiBText(totalVram) : "—"), 0);
            }

            double cpuMean, gpuMean;
            bool hasCpu = TryPhaseMean(run, "decode", "cpuPct", out cpuMean);
            bool hasGpu = TryPhaseMean(run, "decode", "gpuPct", out gpuMean);
            string cpuText = hasCpu ? FormatNumber(cpuMean, "F1") + "%" : "—";
            string gpuText = hasGpu ? FormatNumber(gpuMean, "F1") + "%" : "—";
            AddKeyValue(hardware, UiLanguage.T("解码 CPU / GPU 均值", "Decode CPU / GPU mean"),
                cpuText + " / " + gpuText, 0);
        }

        internal static bool NaturalMatchesActual(RunRequestSummary q)
        {
            if (q == null || IsLegacyStats(q)) return false;
            if (q.LengthCount > 0 || q.CancelledCount > 0 || q.ErrorCount > 0 || q.OtherCount > 0)
                return false;
            if (q.CompletedCount == 0) return q.TotalRequests == 0;
            if (q.CompletedCount != q.ActualDecodeSamples || q.CompletedCount != q.ActualPrefillSamples)
                return false;
            if (q.DecodeSamples != q.ActualDecodeSamples || q.PrefillSamples != q.ActualPrefillSamples)
                return false;
            if (Math.Abs(q.DecodeTokS - q.ActualDecodeTokS) > 0.05) return false;
            if (Math.Abs(q.PrefillTokS - q.ActualPrefillTokS) > 0.05) return false;
            if (q.FirstTokenSamples != q.ActualFirstTokenSamples) return false;
            if (q.FirstTokenSamples > 0 &&
                Math.Abs(q.FirstTokenMeanS - q.ActualFirstTokenMeanS) > 0.001) return false;
            return true;
        }

        private static RunHistorySection NaturalCompareSection(RunRequestSummary q)
        {
            RunHistorySection natural = TwoColumn(
                UiLanguage.T("自然完成对照（仅 stop）", "Natural-complete comparison (stop only)"),
                UiLanguage.T("仅 stop；最高为单请求均速，不是全程采样峰值",
                    "Stop only; max is per-request average, not runtime peak"),
                new RunHistoryColumn(UiLanguage.T("指标", "Metric"), 0.40f, false, false),
                new RunHistoryColumn(UiLanguage.T("平均", "Avg"), 0.22f, true, false),
                new RunHistoryColumn(UiLanguage.T("最高", "Max"), 0.22f, true, false),
                new RunHistoryColumn(UiLanguage.T("样本", "N"), 0.16f, true, false));
            natural.Rows.Add(new RunHistoryRow(0,
                UiLanguage.T("解码请求均速 (tok/s)", "Decode request rate (tok/s)"),
                RateCell(q.DecodeSamples, q.DecodeTokS, "F2"),
                RangeCell(q.DecodeSamples, q.DecodeMaxTokS, "F2"),
                q.DecodeSamples.ToString(CultureInfo.InvariantCulture)));
            natural.Rows.Add(new RunHistoryRow(0,
                UiLanguage.T("预填充请求均速 (tok/s)", "Prefill request rate (tok/s)"),
                RateCell(q.PrefillSamples, q.PrefillTokS, "F2"),
                RangeCell(q.PrefillSamples, q.PrefillMaxTokS, "F2"),
                q.PrefillSamples.ToString(CultureInfo.InvariantCulture)));
            natural.Rows.Add(new RunHistoryRow(0,
                UiLanguage.T("首 token (s)", "First token (s)"),
                RateCell(q.FirstTokenSamples, q.FirstTokenMeanS, "F3"),
                RangeCell(q.FirstTokenSamples, q.FirstTokenMaxS, "F3"),
                q.FirstTokenSamples.ToString(CultureInfo.InvariantCulture)));
            return natural;
        }

        private static string CompactTokenShort(long tokens)
        {
            if (tokens >= 1000000L) return (tokens / 1000000.0).ToString("F1", CultureInfo.InvariantCulture) + "M";
            if (tokens >= 100000L) return Math.Round(tokens / 1000.0).ToString("F0", CultureInfo.InvariantCulture) + "k";
            if (tokens >= 1000L) return (tokens / 1000.0).ToString("F1", CultureInfo.InvariantCulture) + "k";
            return tokens.ToString(CultureInfo.InvariantCulture);
        }

        private static RunHistorySection RequestDetailsSection(List<RunRequestEntry> entries, RunBenchSummary bench)
        {
            bool anyDraft = false;
            bool anyExpert = false;
            foreach (RunRequestEntry e in entries)
            {
                if (e == null) continue;
                if (e.DraftsOffered > 0) anyDraft = true;
                if (e.HasHitRate) anyExpert = true;
            }
            bool hasExtra = anyDraft || anyExpert;
            var cols = new List<RunHistoryColumn>
            {
                new RunHistoryColumn(UiLanguage.T("请求", "Req"), hasExtra ? 0.21f : 0.24f, false, true),
                new RunHistoryColumn(UiLanguage.T("提示词", "Prompt"), hasExtra ? 0.14f : 0.17f, true, true),
                new RunHistoryColumn(UiLanguage.T("预填充", "Prefill"), hasExtra ? 0.13f : 0.16f, true, false),
                new RunHistoryColumn(UiLanguage.T("输出", "Output"), hasExtra ? 0.13f : 0.15f, true, false),
                new RunHistoryColumn(UiLanguage.T("解码", "Decode"), hasExtra ? 0.13f : 0.15f, true, false),
                new RunHistoryColumn("TTFT", hasExtra ? 0.11f : 0.13f, true, false)
            };
            if (hasExtra)
            {
                string colName = (anyDraft && anyExpert)
                    ? UiLanguage.T("草稿/专家", "Draft/Exp")
                    : (anyDraft ? UiLanguage.T("草稿", "Draft") : UiLanguage.T("专家", "Expert"));
                cols.Add(new RunHistoryColumn(colName, 0.15f, true, true));
            }
            RunHistorySection sec = TwoColumn(
                UiLanguage.T("请求明细", "Request details"),
                UiLanguage.T("最近 " + entries.Count + " 条（预填充仅显示新读 ≥512 token）",
                    "Last " + entries.Count + " requests (prefill shown for ≥512 new)"),
                cols.ToArray());
            for (int i = 0; i < entries.Count; i++)
            {
                RunRequestEntry e = entries[i];
                if (e == null) continue;
                string finish = (e.Finish ?? "").Trim().ToLowerInvariant();
                string reqLabel;
                if (bench != null && i == bench.ConvIndex) reqLabel = UiLanguage.T("日常对话", "Conversation");
                else if (bench != null && i == bench.StructIndex) reqLabel = UiLanguage.T("结构化 JSON", "Structured JSON");
                else if (bench != null && i == bench.ProseIndex) reqLabel = UiLanguage.T("长文写作", "Prose");
                else if (bench != null && i == bench.PrefillIndex) reqLabel = FormatBenchPrefillLabel(bench.PrefillLabel);
                else
                {
                    reqLabel = e.Id ?? "—";
                    if (finish == "length") reqLabel += UiLanguage.T("·截断", "·len");
                    else if (finish.IndexOf("cancel", StringComparison.Ordinal) >= 0) reqLabel += UiLanguage.T("·取消", "·cnl");
                    else if (finish.IndexOf("error", StringComparison.Ordinal) >= 0) reqLabel += UiLanguage.T("·错", "·err");
                }
                string promptText = e.PromptTokens > 0 ? CompactTokenShort(e.PromptTokens) : "—";
                if (e.PromptTokens > 0 && e.ReusedTokens > 0)
                {
                    int pct = (int)Math.Round(100.0 * Math.Min(e.PromptTokens, e.ReusedTokens) / e.PromptTokens);
                    promptText += " (" + pct + "%)";
                }
                long newRead = Math.Max(0, e.PromptTokens - Math.Min(e.PromptTokens, e.ReusedTokens));
                double prefillRate = (newRead >= RunAggregator.MinPrefillRateTokens && e.PromptMs > 0)
                    ? newRead / (e.PromptMs / 1000.0) : 0;
                string prefillText = (prefillRate > 0 && prefillRate <= RunAggregator.MaxPlausiblePrefillTokS)
                    ? Math.Round(prefillRate).ToString("N0", CultureInfo.InvariantCulture) : "—";
                string outText = e.OutputTokens > 0 ? e.OutputTokens.ToString("N0", CultureInfo.InvariantCulture) : "0";
                string decText = ValidPositiveRate(e.DecodeTokS) ? FormatNumber(e.DecodeTokS, "F1") : "—";
                string ttftText = e.TtftS > 0 ? FormatNumber(e.TtftS, "F2") + "s" : "—";
                var cells = new List<string> { reqLabel, promptText, prefillText, outText, decText, ttftText };
                if (anyDraft || anyExpert)
                {
                    string dStr = e.DraftsOffered > 0
                        ? Math.Round(100.0 * e.DraftsAccepted / e.DraftsOffered).ToString("F0", CultureInfo.InvariantCulture) + "%"
                        : "—";
                    string hStr = e.HasHitRate
                        ? (100.0 * e.HitRate).ToString("F1", CultureInfo.InvariantCulture) + "%"
                        : "—";
                    if (anyDraft && anyExpert) cells.Add(dStr + " / " + hStr);
                    else if (anyDraft) cells.Add(dStr);
                    else cells.Add(hStr);
                }
                var row = new RunHistoryRow(0, cells.ToArray());
                var tip = new StringBuilder();
                tip.Append(e.Id ?? "—");
                if (!string.IsNullOrEmpty(e.Path)) tip.Append(" · ").Append(e.Path);
                if (!string.IsNullOrEmpty(e.Finish)) tip.Append(" · ").Append(e.Finish);
                if (e.DurationS > 0) tip.Append(" · ").Append(FormatNumber(e.DurationS, "F1")).Append(" s");
                tip.Append("\n").Append(UiLanguage.T("提示词 ", "Prompt "))
                    .Append(e.PromptTokens.ToString("N0", CultureInfo.InvariantCulture));
                if (e.ReusedTokens > 0)
                    tip.Append(UiLanguage.T("（缓存 ", " (cached "))
                        .Append(e.ReusedTokens.ToString("N0", CultureInfo.InvariantCulture))
                        .Append(UiLanguage.T("）", ")"));
                if (e.PromptMs > 0)
                    tip.Append(" · ").Append(FormatNumber(e.PromptMs / 1000.0, "F2")).Append(" s");
                if (prefillRate > 0 && prefillRate <= RunAggregator.MaxPlausiblePrefillTokS)
                    tip.Append(" · ").Append(Math.Round(prefillRate).ToString("N0", CultureInfo.InvariantCulture)).Append(" tok/s");
                tip.Append("\n").Append(UiLanguage.T("输出 ", "Output "))
                    .Append(e.OutputTokens.ToString("N0", CultureInfo.InvariantCulture));
                if (ValidPositiveRate(e.DecodeTokS))
                    tip.Append(" · ").Append(FormatNumber(e.DecodeTokS, "F1")).Append(" tok/s");
                if (e.DraftsOffered > 0)
                    tip.Append(" · ").Append(UiLanguage.T("草稿 ", "draft "))
                        .Append(e.DraftsAccepted.ToString("N0", CultureInfo.InvariantCulture))
                        .Append("/").Append(e.DraftsOffered.ToString("N0", CultureInfo.InvariantCulture));
                if (e.DraftLen > 0)
                    tip.Append(" dl=").Append(FormatNumber(e.DraftLen, "F1"));
                if (e.HasHitRate)
                {
                    tip.Append(" · ").Append(UiLanguage.T("显存命中 ", "VRAM hit "))
                        .Append((100.0 * e.HitRate).ToString("F1", CultureInfo.InvariantCulture)).Append("%");
                    if (e.HasPcieShare && e.PcieShare > 0)
                        tip.Append(" PCIe=").Append((100.0 * e.PcieShare).ToString("F1", CultureInfo.InvariantCulture)).Append("%");
                    if (e.HasSsdShare && e.SsdShare > 0)
                        tip.Append(" SSD=").Append((100.0 * e.SsdShare).ToString("F1", CultureInfo.InvariantCulture)).Append("%");
                }
                row.Tooltip = tip.ToString();
                sec.Rows.Add(row);
            }
            return sec;
        }

        private static string RuntimeSamplingDetail(RunRequestSummary q, bool decode)
        {
            if (q == null || q.RuntimeRates == null)
                return UiLanguage.T("旧记录未采集", "Not collected in legacy record");
            RunRuntimeRateStats stats = RuntimeStats(q, decode);
            if (stats == null || stats.Samples <= 0)
            {
                string none = UiLanguage.T("未采到有效采样点", "No valid sample points");
                if (stats != null && stats.MixedConcurrencySkipped > 0)
                    none += UiLanguage.T(" · 混合并发漏采 " + stats.MixedConcurrencySkipped + " 次",
                        " · mixed concurrency skipped " + stats.MixedConcurrencySkipped + " polls");
                return none;
            }
            string method = stats.Samples == 1
                ? UiLanguage.T("仅采到 1 点", "only 1 point")
                : (stats.MeanTimeWeighted ? UiLanguage.T("时间加权", "time-weighted")
                    : UiLanguage.T("样本算术平均", "arithmetic mean"));
            string text = UiLanguage.T("均值 ", "Mean ") +
                FormatNumber(stats.MeanTokS, "F2") + " tok/s · " +
                UiLanguage.T("点数 ", "points ") + stats.Samples + " · " +
                UiLanguage.T("覆盖 ", "covered ") + FormatNumber(stats.CoveredSeconds, "F2") + " s · " + method;
            if (stats.MixedConcurrencySkipped > 0)
                text += UiLanguage.T(" · 混合并发漏采 " + stats.MixedConcurrencySkipped + " 次",
                    " · mixed concurrency skipped " + stats.MixedConcurrencySkipped + " polls");
            return text;
        }

        private static string ExitCodeText(RunRecord run)
        {
            if (run == null) return "—";
            if (run.ExitCode == -1 || run.ExitCode == int.MinValue) return "—";
            return run.ExitCode.ToString(CultureInfo.InvariantCulture);
        }

        private static List<RunHistorySection> BuildExpandedSections(RunRecord run)
        {
            var sections = new List<RunHistorySection>();
            if (run == null) return sections;
            RunRequestSummary q = run.Requests ?? new RunRequestSummary();

            RunBenchSummary bench = RunHistoryStore.TryExtractBenchSummary(q);
            if (q.RecentRequests != null && q.RecentRequests.Count > 0)
                sections.Add(RequestDetailsSection(q.RecentRequests, bench));

            if (!NaturalMatchesActual(q))
                sections.Add(NaturalCompareSection(q));

            RunHistorySection extra = TwoColumnSection(UiLanguage.T("统计补充", "Additional stats"));
            extra.HideHeader = true;
            double power, temp;
            bool hasPower = TryPhasePeak(run, "gpuPowerW", out power);
            bool hasTemp = TryPhasePeak(run, "gpuTempC", out temp);
            if (hasPower || hasTemp)
            {
                AddKeyValue(extra, UiLanguage.T("GPU 峰值功耗 / 温度", "GPU peak power / temperature"),
                    (hasPower ? FormatNumber(power, "F1") + " W" : "—") + " / " +
                    (hasTemp ? FormatNumber(temp, "F1") + " °C" : "—"), 0);
            }
            if (q.TotalPromptMs > 0 || q.TotalDecodeMs > 0)
            {
                AddKeyValue(extra,
                    UiLanguage.T("读取 / 生成总耗时", "Total read / generate time"),
                    FormatNumber(q.TotalPromptMs / 1000.0, "F2") + " s / " +
                    FormatNumber(q.TotalDecodeMs / 1000.0, "F2") + " s", 0);
            }
            if (q.DraftsOffered > 0 || q.DraftLenMean > 0)
            {
                var dParts = new List<string>();
                if (q.DraftsOffered > 0)
                {
                    dParts.Add((100.0 * q.DraftsAccepted / q.DraftsOffered).ToString("F1", CultureInfo.InvariantCulture) + "%");
                    dParts.Add(UiLanguage.T("已接受 ", "accepted ") +
                        q.DraftsAccepted.ToString("N0", CultureInfo.InvariantCulture) + " / " +
                        q.DraftsOffered.ToString("N0", CultureInfo.InvariantCulture));
                    dParts.Add(UiLanguage.T("拒绝 ", "rejected ") +
                        Math.Max(0, q.DraftsOffered - q.DraftsAccepted).ToString("N0", CultureInfo.InvariantCulture));
                }
                if (q.DraftLenMean > 0)
                    dParts.Add(UiLanguage.T("平均窗口 ", "avg window ") + FormatNumber(q.DraftLenMean, "F1"));
                AddKeyValue(extra, UiLanguage.T("草稿明细", "Drafting details"),
                    string.Join(" · ", dParts.ToArray()), 0);
            }
            if (run.ExpertTotal > 0 || q.ExpertHitSamples > 0 || run.SpillExperts > 0)
            {
                var eParts = new List<string>();
                if (run.ExpertTotal > 0)
                {
                    eParts.Add(UiLanguage.T("显存驻留 ", "VRAM resident ") +
                        Math.Min(run.ExpertSlots, run.ExpertTotal).ToString("N0", CultureInfo.InvariantCulture) + " / " +
                        run.ExpertTotal.ToString("N0", CultureInfo.InvariantCulture));
                }
                if (run.SpillExperts > 0)
                {
                    eParts.Add(UiLanguage.T("SSD 溢出 ", "SSD spill ") +
                        run.SpillExperts.ToString("N0", CultureInfo.InvariantCulture) +
                        (run.SpillBytes > 0 ? " (" + FormatNumber(run.SpillBytes / (1024.0 * 1024.0 * 1024.0), "F1") + " GiB)" : ""));
                }
                if (q.ExpertHitSamples > 0)
                {
                    double cpuShare = Math.Max(0, 1.0 - q.ExpertHitRate - q.ExpertPcieShare - q.ExpertSsdShare);
                    if (cpuShare > 0.0005)
                        eParts.Add(UiLanguage.T("内存 ", "RAM ") + (100.0 * cpuShare).ToString("F1", CultureInfo.InvariantCulture) + "%");
                    if (q.ExpertPcieShare > 0.0005)
                        eParts.Add(UiLanguage.T("对等卡 ", "peer ") + (100.0 * q.ExpertPcieShare).ToString("F1", CultureInfo.InvariantCulture) + "%");
                    if (q.ExpertSsdShare > 0.0005)
                        eParts.Add("SSD " + (100.0 * q.ExpertSsdShare).ToString("F1", CultureInfo.InvariantCulture) + "%");
                }
                if (eParts.Count > 0)
                    AddKeyValue(extra, UiLanguage.T("专家分布与驻留", "Expert placement"),
                        string.Join(" · ", eParts.ToArray()), run.SpillExperts > 0 ? 1 : 0);
            }
            if (run.Conversation != null &&
                (run.Conversation.Parked > 0 || run.Conversation.Bytes > 0 ||
                 run.Conversation.Evictions > 0 || run.Conversation.Refused > 0 ||
                 run.Conversation.Restored > 0))
            {
                var cParts = new List<string>();
                if (run.Conversation.Parked > 0 || run.Conversation.Bytes > 0)
                    cParts.Add(UiLanguage.T("已缓存 ", "cached ") + run.Conversation.Parked +
                        UiLanguage.T(" 条", "") +
                        (run.Conversation.Bytes > 0 ? " (" + FormatNumber(run.Conversation.Bytes / (1024.0 * 1024.0 * 1024.0), "F1") + " GiB)" : ""));
                if (run.Conversation.Evictions > 0)
                    cParts.Add(UiLanguage.T("逐出 ", "evicted ") + run.Conversation.Evictions);
                if (run.Conversation.Refused > 0)
                    cParts.Add(UiLanguage.T("暂存被拒 ", "refused ") + run.Conversation.Refused);
                if (run.Conversation.Restored > 0)
                    cParts.Add(UiLanguage.T("上次恢复 ", "last restore ") +
                        run.Conversation.Restored.ToString("N0", CultureInfo.InvariantCulture) + " tok" +
                        (run.Conversation.RestoredMs > 0 ? " (" + Math.Round(run.Conversation.RestoredMs) + " ms)" : ""));
                AddKeyValue(extra, UiLanguage.T("对话缓存", "Conversation cache"),
                    string.Join(" · ", cParts.ToArray()), 0);
            }
            if (!IsLegacyStats(q))
            {
                string wall;
                if (q.ActualWallThroughputAvailable && ValidPositiveRate(q.ActualWallThroughputTokS))
                {
                    wall = FormatNumber(q.ActualWallThroughputTokS, "F2") + " tok/s" +
                        UiLanguage.T("（含空闲与重叠；", " (includes idle/overlap; ") +
                        FormatUsageToken(q.ActualWallOutputTokens) + " ÷ " +
                        FormatNumber(q.ActualWallSeconds, "F3") + " s）";
                }
                else
                {
                    wall = UiLanguage.T("—（缺少请求有效起止时间）", "— (request start/end timing unavailable)");
                }
                AddKeyValue(extra, UiLanguage.T("实际墙钟吞吐", "Actual wall throughput"), wall, 0);
                if (q.ActualMaxConcurrentAvailable)
                {
                    AddKeyValue(extra, UiLanguage.T("实际最大并发", "Actual max concurrency"),
                        FormatNumber(q.ActualMaxConcurrent, "F1"), 0);
                }
            }
            else if (q.WallThroughputAvailable)
            {
                AddKeyValue(extra, UiLanguage.T("自然完成墙钟吞吐（仅 stop）", "Natural-complete wall throughput (stop only)"),
                    FormatNumber(q.WallThroughputTokS, "F2") + " tok/s" +
                    UiLanguage.T("（含空闲与重叠）", " (includes idle/overlap)"), 0);
            }
            AddKeyValue(extra, UiLanguage.T("解码运行采样", "Decode runtime sampling"),
                RuntimeSamplingDetail(q, true), 0);
            AddKeyValue(extra, UiLanguage.T("预填充运行采样", "Prefill runtime sampling"),
                RuntimeSamplingDetail(q, false), 0);
            if (q.RequestsWindowOverflow)
            {
                AddKeyValue(extra, UiLanguage.T("完整性", "Completeness"),
                    UiLanguage.T("窗口溢出：/metrics 请求窗口曾溢出，可能漏掉部分请求。",
                        "Window overflow: /metrics request window overflowed; some requests may be missing."), 1);
            }
            sections.Add(extra);

            // Phase metrics: one table per phase in expanded details.
            if (run.Phases != null)
            {
                foreach (string phase in new[] { "load", "prefill", "decode", "idle" })
                {
                    RunPhaseStats p;
                    if (!run.Phases.TryGetValue(phase, out p) || p == null) continue;
                    RunHistorySection metrics = TwoColumn(
                        UiLanguage.T("硬件分阶段 · ", "Hardware by phase · ") + PhaseTitle(phase),
                        UiLanguage.T("持续 ", "duration ") + FormatNumber(p.Seconds, "F1") +
                        UiLanguage.T(" 秒 · 样本 ", " s · samples ") + p.Samples,
                        new RunHistoryColumn(UiLanguage.T("指标", "Metric"), 0.34f, false, false),
                        new RunHistoryColumn(UiLanguage.T("均值", "Mean"), 0.17f, true, false),
                        new RunHistoryColumn("P95", 0.17f, true, false),
                        new RunHistoryColumn(UiLanguage.T("峰值", "Peak"), 0.17f, true, false),
                        new RunHistoryColumn(UiLanguage.T("样本", "Samples"), 0.15f, true, false));
                    if (p.Values != null)
                    {
                        var emitted = new HashSet<string>(StringComparer.Ordinal);
                        foreach (string key in PhaseMetricOrder)
                        {
                            AddMetricRow(metrics, p, key);
                            emitted.Add(key);
                        }
                        var extraKeys = new List<string>();
                        foreach (var pair in p.Values)
                        {
                            if (!emitted.Contains(pair.Key) &&
                                pair.Key.StartsWith("vramGpu", StringComparison.Ordinal))
                            {
                                extraKeys.Add(pair.Key);
                            }
                        }
                        extraKeys.Sort(StringComparer.Ordinal);
                        foreach (string key in extraKeys) AddMetricRow(metrics, p, key);
                    }
                    if (metrics.Rows.Count == 0)
                    {
                        metrics.Rows.Add(new RunHistoryRow(0, UiLanguage.T("暂无采样指标", "No samples recorded"),
                            "—", "—", "—", "—"));
                    }
                    sections.Add(metrics);
                }
            }

            RunHistorySection snapshot = TwoColumnSection(UiLanguage.T("硬件与快照", "Hardware snapshot"));
            snapshot.HideHeader = true;
            bool hasGpuRows = false;
            if (run.Gpus != null)
            {
                for (int i = 0; i < run.Gpus.Count; i++)
                {
                    RunGpuSnapshot gpu = run.Gpus[i];
                    if (gpu == null) continue;
                    hasGpuRows = true;
                    string gLabel = (gpu.Name ?? "GPU") + " · " +
                        FormatNumber(gpu.MemoryTotalMiB / 1024.0, "F1") + " GiB";
                    if (!string.IsNullOrEmpty(gpu.PcieLink)) gLabel += " · " + gpu.PcieLink;
                    if (gpu.H2dGbps > 0) gLabel += " · H2D " + FormatNumber(gpu.H2dGbps, "F1") + " GB/s";
                    if (gpu.PowerLimitW > 0) gLabel += " · " + Math.Round(gpu.PowerLimitW) + " W";
                    AddKeyValue(snapshot, "GPU " + (i + 1).ToString(CultureInfo.InvariantCulture), gLabel, 0);
                    if (gpu.VramExpertsMiB > 0 || gpu.VramKvMiB > 0)
                    {
                        var vParts = new List<string>();
                        if (gpu.VramExpertsMiB > 0)
                            vParts.Add(UiLanguage.T("专家 ", "experts ") + FormatNumber(gpu.VramExpertsMiB / 1024.0, "F1") + " GiB");
                        if (gpu.VramKvMiB > 0)
                            vParts.Add("KV " + FormatNumber(gpu.VramKvMiB / 1024.0, "F1") + " GiB");
                        AddKeyValue(snapshot, UiLanguage.T("显存构成", "VRAM breakdown"),
                            string.Join(" · ", vParts.ToArray()), 0);
                    }
                    if (!string.IsNullOrEmpty(gpu.Throttle))
                    {
                        AddKeyValue(snapshot, UiLanguage.T("GPU 降频", "GPU throttling"), gpu.Throttle, 1);
                    }
                }
            }
            if (!string.IsNullOrEmpty(run.DriverVersion) || !string.IsNullOrEmpty(run.CudaVersion))
            {
                string drv = string.IsNullOrEmpty(run.DriverVersion) ? "—" : run.DriverVersion;
                if (!string.IsNullOrEmpty(run.CudaVersion)) drv += " · CUDA " + run.CudaVersion;
                AddKeyValue(snapshot, UiLanguage.T("驱动 / CUDA", "Driver / CUDA"), drv, 0);
            }
            if (!string.IsNullOrEmpty(run.EngineVersion) || !string.IsNullOrEmpty(run.EngineCommit))
            {
                string eng = string.IsNullOrEmpty(run.EngineVersion) ? "" : run.EngineVersion;
                if (!string.IsNullOrEmpty(run.EngineCommit))
                    eng = string.IsNullOrEmpty(eng) ? run.EngineCommit : eng + " · " + run.EngineCommit;
                AddKeyValue(snapshot, UiLanguage.T("Basalt 引擎", "Basalt engine"), eng, 0);
            }
            if (run.Hardware != null)
            {
                var keys = new List<string>(run.Hardware.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string key in keys)
                {
                    if (hasGpuRows && string.Equals(key, "gpus", StringComparison.Ordinal)) continue;
                    AddKeyValue(snapshot, HardwareLabel(key), run.Hardware[key], 0);
                }
            }
            if (snapshot.Rows.Count == 0)
                AddKeyValue(snapshot, UiLanguage.T("快照", "Snapshot"), UiLanguage.T("未记录", "Not recorded"), 0);
            sections.Add(snapshot);

            RunHistorySection effective = TwoColumnSection(UiLanguage.T("生效参数", "Effective tuning"));
            effective.HideHeader = true;
            if (run.Effective != null && run.Effective.Count > 0)
            {
                var keys = new List<string>(run.Effective.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string key in keys)
                    AddKeyValue(effective, key, run.Effective[key], 0);
            }
            else
            {
                AddKeyValue(effective, UiLanguage.T("参数", "Parameters"), UiLanguage.T("未记录", "Not recorded"), 0);
            }
            sections.Add(effective);

            RunHistorySection diagnostics = TwoColumnSection(UiLanguage.T("诊断", "Diagnostics"));
            diagnostics.HideHeader = true;
            string status = StatusShortLabel(run.Status);
            if (run.Partial) status += UiLanguage.T("（部分记录）", " (partial)");
            AddKeyValue(diagnostics, UiLanguage.T("运行状态", "Status"), status, 0);
            AddKeyValue(diagnostics, "PID", run.Pid > 0 ? run.Pid.ToString(CultureInfo.InvariantCulture) : "—", 0);
            AddKeyValue(diagnostics, UiLanguage.T("退出码", "Exit code"), ExitCodeText(run), 0);
            AddKeyValue(diagnostics, UiLanguage.T("记录格式", "Record schema"),
                IsLegacyStats(q)
                    ? UiLanguage.T("旧记录（schema 1）：无实际请求口径与运行采样",
                        "Legacy (schema 1): no actual scope or runtime sampling")
                    : (q.ScopeVersion >= 3
                        ? UiLanguage.T("当前版本（schema 2 · v3 口径）", "Current (schema 2 · v3)")
                        : UiLanguage.T("当前版本（schema 2）", "Current (schema 2)")), 0);
            if (!string.IsNullOrEmpty(run.Note))
                AddKeyValue(diagnostics, UiLanguage.T("备注", "Note"), run.Note, 0);
            sections.Add(diagnostics);
            return sections;
        }

        internal static string FullText(RunRecord run, bool expanded)
        {
            if (run == null) return "";
            string body = PlainText(Build(run, expanded));
            return RunTitle(run) + "\n" + RunSubtitle(run) + "\n\n" + body +
                "\n" + (expanded ? UiLanguage.T("收起详情", "Less details") : UiLanguage.T("更多详情", "More details")) + "\n";
        }

        private static void AddMetricRow(RunHistorySection section, RunPhaseStats phase, string key)
        {
            if (phase == null || phase.Values == null || string.IsNullOrEmpty(key)) return;
            MetricStats stats;
            if (!phase.Values.TryGetValue(key, out stats) || stats == null || stats.Count <= 0) return;
            section.Rows.Add(new RunHistoryRow(0,
                MetricLabel(key),
                FormatNumber(stats.Mean, "F1"),
                FormatNumber(stats.P95, "F1"),
                FormatNumber(stats.Max, "F1"),
                stats.Count.ToString(CultureInfo.InvariantCulture)));
        }

        internal static string PlainText(List<RunHistorySection> sections)
        {
            var sb = new StringBuilder();
            if (sections == null) return "";
            foreach (RunHistorySection section in sections)
            {
                if (section == null) continue;
                if (sb.Length > 0) sb.AppendLine();
                sb.AppendLine(string.IsNullOrEmpty(section.Subtitle)
                    ? section.Title : section.Title + "  " + section.Subtitle);
                if (!section.HideHeader && section.Columns != null && section.Columns.Count > 0)
                {
                    for (int i = 0; i < section.Columns.Count; i++)
                    {
                        if (i > 0) sb.Append('\t');
                        sb.Append(section.Columns[i].Header);
                    }
                    sb.AppendLine();
                }
                if (section.Rows != null)
                {
                    foreach (RunHistoryRow row in section.Rows)
                    {
                        if (row == null) continue;
                        if (row.Labels != null && row.Labels.Length > 0)
                        {
                            for (int i = 0; i < row.Labels.Length; i++)
                            {
                                if (i > 0) sb.Append('\t');
                                sb.Append(row.Labels[i] ?? "");
                            }
                            sb.AppendLine();
                        }
                        for (int i = 0; i < row.Cells.Length; i++)
                        {
                            if (i > 0) sb.Append('\t');
                            sb.Append(row.Cells[i] ?? "");
                        }
                        sb.AppendLine();
                    }
                }
                if (!string.IsNullOrEmpty(section.Footer))
                    sb.AppendLine(section.Footer);
            }
            return sb.ToString();
        }
    }

    internal sealed class RunHistoryListTable : Control
    {
        private readonly DarkScrollBar scrollBar = new DarkScrollBar();
        private readonly ToolTip hoverTip = new ToolTip();
        private readonly System.Windows.Forms.Timer hoverTimer = new System.Windows.Forms.Timer();
        private Point hoverPoint;
        private List<RunRecord> records = new List<RunRecord>();
        private int selectedIndex = -1;
        private int hoverIndex = -1;
        private readonly Dictionary<int, float> hoverAlpha = new Dictionary<int, float>();
        private readonly Dictionary<int, float> selectAlpha = new Dictionary<int, float>();
        private int scrollOffset;
        private string activeTooltip = "";
        private Font boldFont;

        internal event EventHandler SelectedIndexChanged;

        internal RunHistoryListTable()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = RunHistoryPalette.WindowBack;
            AccessibleName = UiLanguage.T("运行记录列表", "Run history list");
            AccessibleRole = AccessibleRole.List;
            scrollBar.ValueChanged += delegate
            {
                int next = scrollBar.Value;
                if (next != scrollOffset)
                {
                    scrollOffset = next;
                    Invalidate();
                }
            };
            Controls.Add(scrollBar);
            RebuildFonts();
            UpdateScrollRange();
            hoverTimer.Interval = B3Visuals.ToolTipInitialDelayMs;
            B3Visuals.ApplyHoverDelay(hoverTip);
            hoverTimer.Tick += delegate
            {
                hoverTimer.Stop();
                if (string.IsNullOrEmpty(activeTooltip) || !Visible || !IsHandleCreated) return;
                try
                {
                    hoverTip.SetToolTip(this, activeTooltip);
                    hoverTip.Show(activeTooltip, this, hoverPoint.X, hoverPoint.Y, 8000);
                }
                catch
                {
                }
            };
        }

        internal int SelectedIndex
        {
            get { return selectedIndex; }
            set { SetSelected(value, false); }
        }

        private void SetSelected(int value, bool animate)
        {
            int next = records.Count == 0 ? -1 : Math.Max(0, Math.Min(records.Count - 1, value));
            if (next == selectedIndex) return;
            int previous = selectedIndex;
            selectedIndex = next;
            if (animate && IsHandleCreated && Visible && UiMotion.Enabled)
            {
                if (previous >= 0)
                {
                    float from = RowAlpha(selectAlpha, previous, 1f);
                    AnimateRowAlpha(selectAlpha, previous, from, 0f, UiMotion.HoverOutMs, "row-select-");
                }
                if (next >= 0)
                {
                    float from = RowAlpha(selectAlpha, next, 0f);
                    AnimateRowAlpha(selectAlpha, next, from, 1f, UiMotion.StateMs, "row-select-");
                }
            }
            else
            {
                StopRowAlphaAnimations(selectAlpha, "row-select-");
                selectAlpha.Clear();
                if (previous >= 0) selectAlpha[previous] = 0f;
                if (next >= 0) selectAlpha[next] = 1f;
            }
            EnsureSelectionVisible();
            Invalidate();
            EventHandler handler = SelectedIndexChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private static float RowAlpha(Dictionary<int, float> map, int index, float fallback)
        {
            float value;
            return map.TryGetValue(index, out value) ? value : fallback;
        }

        private void AnimateRowAlpha(Dictionary<int, float> map, int index, float from,
            float to, int duration, string keyPrefix)
        {
            if (index < 0 || index >= records.Count)
            {
                return;
            }
            map[index] = from;
            UiMotion.Animate(this, keyPrefix + index, from, to, duration,
                delegate(float value)
                {
                    map[index] = value;
                    Invalidate();
                });
        }

        private void StopRowAlphaAnimations(Dictionary<int, float> map, string keyPrefix)
        {
            if (map.Count == 0)
            {
                return;
            }
            var keys = new List<int>(map.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                UiMotion.Stop(this, keyPrefix + keys[i]);
            }
        }

        internal int RecordCount { get { return records.Count; } }

        internal RunRecord SelectedRecord
        {
            get
            {
                if (selectedIndex < 0 || selectedIndex >= records.Count) return null;
                return records[selectedIndex];
            }
        }

        internal void SetRecords(List<RunRecord> data, int select)
        {
            StopRowAlphaAnimations(hoverAlpha, "row-hover-");
            StopRowAlphaAnimations(selectAlpha, "row-select-");
            hoverAlpha.Clear();
            selectAlpha.Clear();
            records = data != null ? data : new List<RunRecord>();
            selectedIndex = records.Count == 0 ? -1 : Math.Max(0, Math.Min(records.Count - 1, select));
            hoverIndex = -1;
            scrollOffset = 0;
            UpdateScrollRange();
            Invalidate();
        }

        internal void SelectFirst()
        {
            if (records.Count > 0 && selectedIndex < 0) SelectedIndex = 0;
        }

        private void RebuildFonts()
        {
            Font next = new Font(Font, FontStyle.Bold);
            Font previous = boldFont;
            boldFont = next;
            if (previous != null) previous.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (boldFont != null)
                {
                    boldFont.Dispose();
                    boldFont = null;
                }
                hoverTimer.Stop();
                hoverTimer.Dispose();
                if (hoverTip != null) hoverTip.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (boldFont != null) RebuildFonts();
            UpdateScrollRange();
            Invalidate();
        }

        private int HeaderHeight
        {
            get
            {
                return Math.Max(RunHistoryPaint.Scale(this, 30), Font.Height + RunHistoryPaint.Scale(this, 12));
            }
        }

        private int Gutter
        {
            get { return RunHistoryPaint.Scale(this, 12); }
        }

        private int PadX
        {
            get { return RunHistoryPaint.Scale(this, 8); }
        }

        private int ViewportHeight
        {
            get { return Math.Max(0, Height - HeaderHeight); }
        }

        private int EffectiveContentWidth
        {
            get
            {
                bool hasScroll = scrollBar != null && scrollBar.Visible;
                int rightMargin = hasScroll ? (PadX + Gutter) : PadX;
                return Math.Max(1, Width - PadX - rightMargin);
            }
        }

        private int RowHeight
        {
            get
            {
                if (IsCompactListContent(EffectiveContentWidth))
                {
                    // Compact left column wraps the timestamp onto two lines
                    // (MM-dd / HH:mm); guarantee generous room for both lines
                    // so the time row is never vertically clipped.
                    return Math.Max(RunHistoryPaint.Scale(this, 42),
                        Font.Height * 2 + RunHistoryPaint.Scale(this, 10));
                }
                return Math.Max(RunHistoryPaint.Scale(this, 31), Font.Height + RunHistoryPaint.Scale(this, 12));
            }
        }

        private int MaxScroll
        {
            get { return Math.Max(0, records.Count * RowHeight - ViewportHeight); }
        }

        private void UpdateScrollRange()
        {
            if (scrollBar == null) return;
            int header = HeaderHeight;
            int viewport = Math.Max(1, Height - header - RunHistoryPaint.Scale(this, 2));
            // Two-pass check because toggling scrollbar visibility changes
            // EffectiveContentWidth, which may flip compact row wrapping.
            int barW = RunHistoryPaint.Scale(this, 10);
            int top = header + RunHistoryPaint.Scale(this, 6);
            scrollBar.SetBounds(Width - barW - RunHistoryPaint.Scale(this, 4), top, barW,
                Math.Max(1, Height - top - RunHistoryPaint.Scale(this, 6)));
            int max = Math.Max(0, records.Count * RowHeight - viewport);
            scrollOffset = Math.Max(0, Math.Min(max, scrollOffset));
            scrollBar.Configure(max, viewport, scrollOffset);
            int recomputedMax = Math.Max(0, records.Count * RowHeight - viewport);
            if (recomputedMax != max)
            {
                scrollOffset = Math.Max(0, Math.Min(recomputedMax, scrollOffset));
                scrollBar.Configure(recomputedMax, viewport, scrollOffset);
            }
            scrollBar.BackColor = RunHistoryPalette.Card;
        }

        private int CellPadX { get { return RunHistoryPaint.Scale(this, 4); } }

        private bool IsCompactListContent(int contentWidth)
        {
            // Keep single-line timestamps whenever all three columns comfortably fit.
            int singleNeed = MeasuredTextWidth("12-31 23:59", Font) +
                MeasuredTextWidth(UiLanguage.T("手动停止", "Manual"), Font) +
                MeasuredTextWidth(UiLanguage.T("平衡", "Bal."), Font) +
                CellPadX * 6 + RunHistoryPaint.Scale(this, 8);
            return contentWidth < Math.Max(RunHistoryPaint.Scale(this, 195), singleNeed);
        }

        private int CellPadForContent(int contentWidth)
        {
            return IsCompactListContent(contentWidth)
                ? RunHistoryPaint.Scale(this, 3) : CellPadX;
        }

        private static string[] LeftHeaders()
        {
            return new[]
            {
                UiLanguage.T("时间", "Time"),
                UiLanguage.T("状态", "Status"),
                UiLanguage.T("档位", "Profile")
            };
        }

        private static string[] LeftCells(RunRecord run, bool compact)
        {
            string timeText = RunHistoryContent.FormatListTimestamp(run == null ? null : run.StartedAt);
            string status = "—";
            if (run != null)
            {
                status = (compact
                    ? RunHistoryContent.StatusCompactLabel(run.Status)
                    : RunHistoryContent.StatusShortLabel(run.Status)) + (run.Partial ? "*" : "");
            }
            string profile = run == null ? "—" : RunHistoryContent.ProfileLabel(run.Profile);
            return new[] { timeText, status, profile };
        }

        private int MeasuredTextWidth(string text, Font font)
        {
            return UiText.Measure(text ?? "", font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
        }

        private int MeasuredTimeWidth(string text, Font font, bool compact)
        {
            if (!compact) return MeasuredTextWidth(text, font);
            string[] parts = (text ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 1) return MeasuredTextWidth(text, font);
            int width = 0;
            for (int i = 0; i < parts.Length; i++)
                width = Math.Max(width, MeasuredTextWidth(parts[i], font));
            return width;
        }

        private int[] ColumnWidths(int contentWidth)
        {
            string[] headers = LeftHeaders();
            bool compact = IsCompactListContent(contentWidth);
            int padEach = CellPadForContent(contentWidth);
            int timeW = MeasuredTextWidth(headers[0], boldFont);
            int statusW = MeasuredTextWidth(headers[1], boldFont);
            int profileW = MeasuredTextWidth(headers[2], boldFont);
            foreach (RunRecord run in records)
            {
                string[] cells = LeftCells(run, compact);
                timeW = Math.Max(timeW, MeasuredTimeWidth(cells[0], Font, compact));
                statusW = Math.Max(statusW, MeasuredTextWidth(cells[1], Font));
                profileW = Math.Max(profileW, MeasuredTextWidth(cells[2], Font));
            }
            int slack = RunHistoryPaint.Scale(this, 2);
            int wTime = timeW + padEach * 2 + slack;
            int wStatus = statusW + padEach * 2 + slack;
            int wProfile = profileW + padEach * 2 + slack;
            int available = Math.Max(1, contentWidth);
            int needTotal = wTime + wStatus + wProfile;
            if (needTotal <= available)
            {
                // Distribute leftover width proportionally across all three
                // columns instead of dumping all slack into the Profile column.
                int extra = available - needTotal;
                int addTime = (int)Math.Round(extra * 0.40);
                int addStatus = (int)Math.Round(extra * 0.34);
                int addProfile = extra - addTime - addStatus;
                return new[] { wTime + addTime, wStatus + addStatus, wProfile + addProfile };
            }

            // Narrow column fallback: trim excess beyond header floors cleanly.
            int minTime = MeasuredTextWidth(headers[0], boldFont) + padEach * 2 + slack;
            int minStatus = MeasuredTextWidth(headers[1], boldFont) + padEach * 2 + slack;
            int minProfile = MeasuredTextWidth(headers[2], boldFont) + padEach * 2 + slack;
            int over = needTotal - available;
            int cutProfile = Math.Min(over, Math.Max(0, wProfile - minProfile));
            wProfile -= cutProfile;
            over -= cutProfile;
            int cutStatus = Math.Min(over, Math.Max(0, wStatus - minStatus));
            wStatus -= cutStatus;
            over -= cutStatus;
            int cutTime = Math.Min(over, Math.Max(0, wTime - minTime));
            wTime -= cutTime;
            if (wTime + wStatus + wProfile > available)
            {
                wTime = Math.Max(1, available * 38 / 100);
                wStatus = Math.Max(1, available * 34 / 100);
                wProfile = Math.Max(1, available - wTime - wStatus);
            }
            else
            {
                wProfile = Math.Max(1, available - wTime - wStatus);
            }
            return new[] { wTime, wStatus, wProfile };
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateScrollRange();
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            int previous = hoverIndex;
            if (previous != -1)
            {
                hoverIndex = -1;
                if (IsHandleCreated && Visible && UiMotion.Enabled)
                {
                    float from = RowAlpha(hoverAlpha, previous, 1f);
                    AnimateRowAlpha(hoverAlpha, previous, from, 0f,
                        UiMotion.HoverOutMs, "row-hover-");
                }
                else
                {
                    hoverAlpha[previous] = 0f;
                }
                Invalidate();
            }
            ClearTooltip();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int next = HitRow(e.Y);
            if (next != hoverIndex)
            {
                int previous = hoverIndex;
                hoverIndex = next;
                bool animate = IsHandleCreated && Visible && UiMotion.Enabled;
                if (previous >= 0)
                {
                    if (animate)
                    {
                        float from = RowAlpha(hoverAlpha, previous, 1f);
                        AnimateRowAlpha(hoverAlpha, previous, from, 0f,
                            UiMotion.HoverOutMs, "row-hover-");
                    }
                    else
                    {
                        hoverAlpha[previous] = 0f;
                    }
                }
                if (next >= 0)
                {
                    if (animate)
                    {
                        float from = RowAlpha(hoverAlpha, next, 0f);
                        AnimateRowAlpha(hoverAlpha, next, from, 1f,
                            UiMotion.HoverInMs, "row-hover-");
                    }
                    else
                    {
                        hoverAlpha[next] = 1f;
                    }
                }
                Invalidate();
            }
            UpdateHoverTooltip(e, next, HitColumn(e.X));
        }

        private int HitColumn(int x)
        {
            int firstLeft = PadX;
            int contentWidth = EffectiveContentWidth;
            int[] widths = ColumnWidths(contentWidth);
            int left = firstLeft;
            for (int i = 0; i < widths.Length; i++)
            {
                if (x >= left && x < left + widths[i]) return i;
                left += widths[i];
            }
            return -1;
        }

        private void UpdateHoverTooltip(MouseEventArgs e, int rowIndex, int columnIndex)
        {
            string tip = "";
            if (rowIndex >= 0 && rowIndex < records.Count)
            {
                RunRecord run = records[rowIndex];
                int contentWidth = EffectiveContentWidth;
                bool compact = IsCompactListContent(contentWidth);
                int[] widths = ColumnWidths(contentWidth);
                int cellPad = CellPadForContent(contentWidth);
                if (columnIndex >= 0 && columnIndex < widths.Length)
                {
                    int available = widths[columnIndex] - cellPad * 2;
                    if (columnIndex == 0)
                    {
                        string full = RunHistoryContent.FormatTimestamp(run.StartedAt);
                        string shown = RunHistoryContent.FormatListTimestamp(run.StartedAt);
                        if (compact || (available > 0 && MeasuredTextWidth(shown, Font) > available))
                            tip = full;
                    }
                    else if (columnIndex == 1)
                    {
                        string full = RunHistoryContent.StatusShortLabel(run.Status) +
                            (run.Partial ? "*" : "");
                        string shown = compact
                            ? RunHistoryContent.StatusCompactLabel(run.Status) + (run.Partial ? "*" : "")
                            : full;
                        if (!string.Equals(full, shown, StringComparison.Ordinal)) tip = full;
                    }
                    else if (columnIndex == 2)
                    {
                        string full = RunHistoryContent.ProfileLabel(run.Profile) + " · " +
                            (string.IsNullOrEmpty(run.ModelAlias) ? "—" : run.ModelAlias);
                        if (available > 0 && MeasuredTextWidth(full, Font) > available)
                            tip = full;
                    }
                }
            }
            Point nextPoint = new Point(e.X + 12, e.Y + 18);
            if (string.Equals(tip, activeTooltip, StringComparison.Ordinal))
            {
                hoverPoint = nextPoint;
                return;
            }
            activeTooltip = tip ?? "";
            hoverTimer.Stop();
            try
            {
                hoverTip.Hide(this);
                hoverTip.SetToolTip(this, "");
            }
            catch
            {
            }
            if (string.IsNullOrEmpty(activeTooltip)) return;
            hoverPoint = nextPoint;
            hoverTimer.Start();
        }

        private void ClearTooltip()
        {
            hoverTimer.Stop();
            if (string.IsNullOrEmpty(activeTooltip)) return;
            activeTooltip = "";
            try
            {
                hoverTip.SetToolTip(this, "");
                hoverTip.Hide(this);
            }
            catch
            {
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            int row = HitRow(e.Y);
            if (row >= 0) SetSelected(row, true);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ClearTooltip();
            ScrollBy(-Math.Sign(e.Delta) * RowHeight * 3);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Up || key == Keys.Down || key == Keys.PageUp ||
                key == Keys.PageDown || key == Keys.Home || key == Keys.End)
            {
                return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (records.Count == 0) return;
            int next = selectedIndex;
            int page = Math.Max(1, ViewportHeight / Math.Max(1, RowHeight));
            if (e.KeyCode == Keys.Down) next++;
            else if (e.KeyCode == Keys.Up) next--;
            else if (e.KeyCode == Keys.PageDown) next += page;
            else if (e.KeyCode == Keys.PageUp) next -= page;
            else if (e.KeyCode == Keys.Home) next = 0;
            else if (e.KeyCode == Keys.End) next = records.Count - 1;
            else return;
            SetSelected(Math.Max(0, Math.Min(records.Count - 1, next)), false);
            e.Handled = true;
        }

        private int HitRow(int y)
        {
            if (y < HeaderHeight || y >= Height) return -1;
            int index = (y - HeaderHeight + scrollOffset) / Math.Max(1, RowHeight);
            if (index < 0 || index >= records.Count) return -1;
            return index;
        }

        private void ScrollBy(int delta)
        {
            int next = Math.Max(0, Math.Min(MaxScroll, scrollOffset + delta));
            scrollOffset = next;
            if (scrollBar.Value != next) scrollBar.Value = next;
            Invalidate();
        }

        private void EnsureSelectionVisible()
        {
            if (selectedIndex < 0) return;
            int top = selectedIndex * RowHeight;
            int bottom = top + RowHeight;
            if (top < scrollOffset) scrollOffset = top;
            else if (bottom > scrollOffset + ViewportHeight) scrollOffset = bottom - ViewportHeight;
            scrollOffset = Math.Max(0, Math.Min(MaxScroll, scrollOffset));
            if (scrollBar.Value != scrollOffset) scrollBar.Value = scrollOffset;
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Color card = RunHistoryPalette.Card;
            if (scrollBar.BackColor != card) scrollBar.BackColor = card;
            float scale = UiScale.For(this);
            // Paint the page backdrop (including the amber glow in dark mode)
            // behind the rounded card instead of clearing with a flat token:
            // an opaque rectangular clear leaves square "ears" outside the
            // rounded corners. The same backdrop shows through the corners.
            PaintBackdrop(g);
            float stroke = Math.Max(1f, scale);
            float inset = stroke * 0.5f;
            using (GraphicsPath outer = RunHistoryPaint.RoundedRect(
                new RectangleF(inset, inset, Math.Max(1f, Width - stroke), Math.Max(1f, Height - stroke)),
                RunHistoryPaint.Scale(this, 6)))
            {
                using (var fill = new SolidBrush(card)) g.FillPath(fill, outer);
                GraphicsState state = g.Save();
                g.SetClip(outer);
                DrawContents(g);
                g.Restore(state);
                using (var border = new Pen(RunHistoryPalette.CardBorder, stroke))
                {
                    g.DrawPath(border, outer);
                }
            }
        }

        private void PaintBackdrop(Graphics g)
        {
            Control parent = Parent;
            if (parent == null)
            {
                using (var back = new SolidBrush(RunHistoryPalette.WindowBack))
                    g.FillRectangle(back, ClientRectangle);
                return;
            }
            GraphicsState state = g.Save();
            try
            {
                g.TranslateTransform(-Left, -Top);
                Rectangle clip = new Rectangle(0, 0, Width, Height);
                clip.Offset(Left, Top);
                using (var pe = new PaintEventArgs(g, clip))
                {
                    InvokePaintBackground(parent, pe);
                    InvokePaint(parent, pe);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void DrawContents(Graphics g)
        {
            int header = HeaderHeight;
            int pad = PadX;
            int firstLeft = pad;
            int contentWidth = EffectiveContentWidth;
            bool compactCells = IsCompactListContent(contentWidth);
            int cellPad = CellPadForContent(contentWidth);
            int[] widths = ColumnWidths(contentWidth);
            string[] headers = LeftHeaders();
            using (var headerBrush = new SolidBrush(RunHistoryPalette.HeaderBack))
                g.FillRectangle(headerBrush, 0, 0, Width, header);
            float hair = Math.Max(1f, RunHistoryPaint.Scale(this, 1));
            using (var grid = new Pen(RunHistoryPalette.Grid, hair))
            {
                int x = firstLeft;
                for (int i = 0; i < widths.Length; i++)
                {
                    var rect = new Rectangle(x, 0, Math.Max(1, widths[i]), header);
                    RunHistoryPaint.DrawCenteredSingle(g, headers[i], boldFont, rect,
                        RunHistoryPalette.Muted);
                    x += widths[i];
                }
                g.DrawLine(grid, 0, header - hair * 0.5f, Width, header - hair * 0.5f);
            }

            Rectangle clip = new Rectangle(0, header, Width, Math.Max(1, Height - header));
            GraphicsState state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            if (records.Count == 0)
            {
                string empty = UiLanguage.T("暂无运行记录", "No runs recorded yet");
                var rect = new Rectangle(pad, header + RunHistoryPaint.Scale(this, 36),
                    Math.Max(1, contentWidth), RunHistoryPaint.Scale(this, 60));
                TextRenderer.DrawText(g, empty, Font, rect, RunHistoryPalette.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top |
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                g.Restore(state);
                return;
            }

            int rowHeight = RowHeight;
            int y = header - scrollOffset;
            float rowHair = Math.Max(1f, RunHistoryPaint.Scale(this, 1));
            int indicatorInset = RunHistoryPaint.Scale(this, 5);
            int indicatorW = RunHistoryPaint.Scale(this, 3);
            bool hasScroll = scrollBar != null && scrollBar.Visible;
            int rowRight = hasScroll
                ? Math.Max(pad + 1, scrollBar.Left - RunHistoryPaint.Scale(this, 2))
                : Width;
            int lineRight = hasScroll ? Math.Max(pad + 1, rowRight - RunHistoryPaint.Scale(this, 4)) : (Width - pad);
            float rowRadius = RunHistoryPaint.Scale(this, 5);
            int rowInsetX = hasScroll ? RunHistoryPaint.Scale(this, 3) : 0;
            int rowInsetY = hasScroll ? RunHistoryPaint.Scale(this, 1) : 0;
            using (var grid = new Pen(RunHistoryPalette.Grid, rowHair))
            {
                for (int i = 0; i < records.Count; i++)
                {
                    int top = y + i * rowHeight;
                    if (top + rowHeight < header || top > Height) continue;
                    RunRecord run = records[i];
                    bool selected = i == selectedIndex;
                    bool hover = i == hoverIndex && !selected;
                    Color baseBg = i % 2 == 1
                        ? DashboardPalette.Mix(DashboardPalette.Track, RunHistoryPalette.Card, UiTheme.IsLight ? 0.16f : 0.14f)
                        : RunHistoryPalette.Card;
                    float hoverAmount = UiMotion.Clamp01(RowAlpha(hoverAlpha, i,
                        hover ? 1f : 0f));
                    float selectAmount = UiMotion.Clamp01(RowAlpha(selectAlpha, i,
                        selected ? 1f : 0f));
                    Color bg = UiMotion.Blend(baseBg, RunHistoryPalette.RowHover, hoverAmount);
                    bg = UiMotion.Blend(bg, RunHistoryPalette.RowSelected, selectAmount);
                    if (hasScroll && (selectAmount > 0.01f || hoverAmount > 0.01f))
                    {
                        RectangleF rf = new RectangleF(rowInsetX, top + rowInsetY,
                            Math.Max(1, rowRight - rowInsetX), Math.Max(1, rowHeight - rowInsetY * 2));
                        using (GraphicsPath rp = RunHistoryPaint.RoundedRect(rf, rowRadius))
                        using (var brush = new SolidBrush(bg))
                            g.FillPath(brush, rp);
                    }
                    else
                    {
                        using (var brush = new SolidBrush(bg))
                            g.FillRectangle(brush, 0, top, rowRight, rowHeight);
                    }
                    if (selected && selectAmount > 0.01f)
                    {
                        int accentAlpha = (int)Math.Round(255 * selectAmount);
                        RectangleF pill = new RectangleF(
                            hasScroll ? rowInsetX + RunHistoryPaint.Scale(this, 2) : RunHistoryPaint.Scale(this, 2),
                            top + indicatorInset, indicatorW,
                            Math.Max(4, rowHeight - indicatorInset * 2));
                        using (GraphicsPath bar = RunHistoryPaint.RoundedRect(pill, indicatorW * 0.5f))
                        using (var accent = new SolidBrush(Color.FromArgb(accentAlpha, RunHistoryPalette.Accent)))
                            g.FillPath(accent, bar);
                    }
                    string[] cells = LeftCells(run, compactCells);
                    int x = firstLeft;
                    for (int c = 0; c < cells.Length; c++)
                    {
                        Color ink = c == 1 ? StatusColor(run.Status, selected)
                            : c == 2 ? (selected ? RunHistoryPalette.Ink : RunHistoryPalette.Muted)
                            : RunHistoryPalette.Ink;
                        var rect = new Rectangle(x + cellPad, top,
                            Math.Max(1, widths[c] - cellPad * 2), rowHeight);
                        string cellText = cells[c] ?? "";
                        if (c == 0 && compactCells && cellText.IndexOf(' ') > 0)
                        {
                            int sp = cellText.IndexOf(' ');
                            string datePart = cellText.Substring(0, sp);
                            string timePart = cellText.Substring(sp + 1).Trim();
                            int lineH = Math.Max(1, Font.Height);
                            int lineGap = RunHistoryPaint.Scale(this, 1);
                            int totalH = lineH * 2 + lineGap;
                            int startY = top + Math.Max(1, (rowHeight - totalH) / 2);
                            RunHistoryPaint.DrawCenteredSingle(g, datePart, Font,
                                new Rectangle(rect.X, startY, rect.Width, lineH),
                                selected ? RunHistoryPalette.Ink : RunHistoryPalette.Muted);
                            RunHistoryPaint.DrawCenteredSingle(g, timePart, selected ? boldFont : Font,
                                new Rectangle(rect.X, startY + lineH + lineGap, rect.Width, lineH),
                                RunHistoryPalette.Ink);
                        }
                        else
                        {
                            RunHistoryPaint.DrawCenteredSingle(g, cellText,
                                (c == 0 && selected) ? boldFont : Font, rect, ink);
                        }
                        x += widths[c];
                    }
                    g.DrawLine(grid, pad, top + rowHeight - rowHair * 0.5f,
                        lineRight, top + rowHeight - rowHair * 0.5f);
                }
            }
            g.Restore(state);
        }

        private static Color StatusColor(string status, bool selected)
        {
            string s = (status ?? "").ToLowerInvariant();
            if (s == "external_stop" || s == "runtime_exit")
                return DashboardPalette.Red;
            if (s == "running")
                return DashboardPalette.Green;
            if (s == "manual_stop" || s == "auto_stop" || s == "console_exit")
                return selected ? RunHistoryPalette.Ink : RunHistoryPalette.WarningText;
            if (s == "service_replaced" || s == "model_switch" || s == "rollback" || s == "restart")
                return RunHistoryPalette.BlueText;
            return RunHistoryPalette.Ink;
        }
    }

    internal sealed class RunDetailsTableView : Control
    {
        private sealed class LayoutColumn
        {
            internal RunHistoryColumn Spec;
            internal int X;
            internal int Width;
        }

        private sealed class LayoutRow
        {
            internal RunHistoryRow Row;
            internal int Y;
            internal int Height;
        }

        private sealed class LayoutSection
        {
            internal RunHistorySection Section;
            internal int Y;
            internal int TitleHeight;
            internal int HeaderHeight;
            internal int FooterHeight;
            internal int Height;
            internal List<LayoutColumn> Columns = new List<LayoutColumn>();
            internal List<LayoutRow> Rows = new List<LayoutRow>();
        }

        private readonly DarkScrollBar scrollBar = new DarkScrollBar();
        private readonly ToolTip hoverTip = new ToolTip();
        private readonly System.Windows.Forms.Timer hoverTimer = new System.Windows.Forms.Timer();
        private Point hoverPoint;
        private List<RunHistorySection> sections = new List<RunHistorySection>();
        private List<LayoutSection> layout = new List<LayoutSection>();
        private RunRecord record;
        private int scrollOffset;
        private int totalHeight;
        private int compactCount;
        private int toggleY;
        private int toggleHeight;
        private bool expanded;
        private bool toggleHover;
        private string activeTooltip = "";
        private Font boldFont;
        private Font titleFont;
        private Font smallFont;
        private Font valueFont;

        internal RunDetailsTableView()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = RunHistoryPalette.WindowBack;
            AccessibleName = UiLanguage.T("运行详情", "Run details");
            AccessibleRole = AccessibleRole.List;
            scrollBar.ValueChanged += delegate
            {
                int next = scrollBar.Value;
                if (next != scrollOffset)
                {
                    scrollOffset = next;
                    Invalidate();
                }
            };
            Controls.Add(scrollBar);
            RebuildFonts();
            UpdateScrollRange();
            hoverTimer.Interval = B3Visuals.ToolTipInitialDelayMs;
            B3Visuals.ApplyHoverDelay(hoverTip);
            hoverTimer.Tick += delegate
            {
                hoverTimer.Stop();
                if (string.IsNullOrEmpty(activeTooltip) || !Visible || !IsHandleCreated) return;
                try
                {
                    hoverTip.SetToolTip(this, activeTooltip);
                    hoverTip.Show(activeTooltip, this, hoverPoint.X, hoverPoint.Y, 8000);
                }
                catch
                {
                }
            };
        }

        internal bool Expanded
        {
            get { return expanded; }
        }

        internal int ScrollOffsetValue
        {
            get { return scrollOffset; }
        }

        internal bool NeedsScroll
        {
            get { return MaxScroll > 0; }
        }

        internal void ScrollForTest(int delta)
        {
            ScrollBy(delta);
        }

        internal string PlainText
        {
            get
            {
                if (record == null) return "";
                string body = RunHistoryContent.PlainText(sections);
                return RunHistoryContent.RunTitle(record) + "\n" + RunHistoryContent.RunSubtitle(record) +
                    "\n\n" + body + "\n" +
                    (expanded ? UiLanguage.T("收起详情", "Less details") : UiLanguage.T("更多详情", "More details")) + "\n";
            }
        }

        internal void SetExpanded(bool value)
        {
            if (expanded == value) return;
            expanded = value;
            if (record != null) sections = RunHistoryContent.Build(record, expanded);
            ClearTooltip();
            RebuildLayout();
            int next = expanded
                ? Math.Max(0, Math.Min(MaxScroll, toggleY))
                : 0;
            scrollOffset = next;
            if (scrollBar.Value != next) scrollBar.Value = next;
            UpdateScrollRange();
            Invalidate();
        }

        internal void ToggleExpanded()
        {
            SetExpanded(!expanded);
        }

        internal void SetRecord(RunRecord run)
        {
            record = run;
            expanded = false;
            scrollOffset = 0;
            ClearTooltip();
            var compact = RunHistoryContent.Build(run, false);
            compactCount = compact.Count;
            sections = RunHistoryContent.Build(run, false);
            RebuildLayout();
            if (scrollBar.Value != 0) scrollBar.Value = 0;
            Invalidate();
        }

        private void RebuildFonts()
        {
            Font nextBold = new Font(Font, FontStyle.Bold);
            Font nextTitle = new Font(Font.FontFamily, Math.Max(9.5f, Font.Size + 1.3f), FontStyle.Bold, Font.Unit);
            Font nextSmall = new Font(Font.FontFamily, Math.Max(7.5f, Font.Size - 0.7f), FontStyle.Regular, Font.Unit);
            Font nextValue = new Font(Font.FontFamily, Math.Max(8.5f, Font.Size + 0.3f), FontStyle.Bold, Font.Unit);
            Font prevBold = boldFont;
            Font prevTitle = titleFont;
            Font prevSmall = smallFont;
            Font prevValue = valueFont;
            boldFont = nextBold;
            titleFont = nextTitle;
            smallFont = nextSmall;
            valueFont = nextValue;
            if (prevBold != null) prevBold.Dispose();
            if (prevTitle != null) prevTitle.Dispose();
            if (prevSmall != null) prevSmall.Dispose();
            if (prevValue != null) prevValue.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ClearTooltip();
                hoverTimer.Stop();
                hoverTimer.Dispose();
                hoverTip.Dispose();
                if (boldFont != null) { boldFont.Dispose(); boldFont = null; }
                if (titleFont != null) { titleFont.Dispose(); titleFont = null; }
                if (smallFont != null) { smallFont.Dispose(); smallFont = null; }
                if (valueFont != null) { valueFont.Dispose(); valueFont = null; }
            }
            base.Dispose(disposing);
        }

        private void ClearTooltip()
        {
            hoverTimer.Stop();
            activeTooltip = "";
            try
            {
                hoverTip.Hide(this);
                hoverTip.SetToolTip(this, "");
            }
            catch { }
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (boldFont != null) RebuildFonts();
            RebuildLayout();
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            RebuildLayout();
            Invalidate();
        }

        private bool IsTightViewport
        {
            get { return Height > 0 && Height < RunHistoryPaint.Scale(this, 535); }
        }

        private int PadLeft { get { return RunHistoryPaint.Scale(this, 14); } }
        private int PadRight
        {
            get
            {
                bool hasScroll = scrollBar != null && scrollBar.Visible;
                return hasScroll ? RunHistoryPaint.Scale(this, 22) : PadLeft;
            }
        }
        private int PadTop { get { return RunHistoryPaint.Scale(this, IsTightViewport ? 5 : 10); } }
        private int PadBottom { get { return RunHistoryPaint.Scale(this, IsTightViewport ? 5 : 10); } }
        private int CellPadX { get { return RunHistoryPaint.Scale(this, 10); } }
        private int CellPadY { get { return RunHistoryPaint.Scale(this, IsTightViewport ? 2 : 4); } }
        private int SectionGap { get { return RunHistoryPaint.Scale(this, IsTightViewport ? 4 : 10); } }
        private int ToggleHeight
        {
            get
            {
                if (toggleHeight > 0) return toggleHeight;
                return Math.Max(RunHistoryPaint.Scale(this, IsTightViewport ? 25 : 30), Font.Height + RunHistoryPaint.Scale(this, IsTightViewport ? 6 : 8));
            }
        }
        private int HeaderHeight
        {
            get
            {
                if (record == null) return 0;
                int titleH = (titleFont ?? boldFont).Height;
                return titleH + Font.Height + RunHistoryPaint.Scale(this, IsTightViewport ? 7 : 14);
            }
        }

        private int TableWidth
        {
            get { return Math.Max(80, Width - PadLeft - PadRight); }
        }

        private int ViewportTop
        {
            get { return PadTop + HeaderHeight; }
        }

        private int ViewportHeight
        {
            get { return Math.Max(1, Height - ViewportTop - PadBottom); }
        }

        private int MaxScroll
        {
            get { return Math.Max(0, totalHeight - ViewportHeight); }
        }

        private static bool IsBenchPairGrid(RunHistorySection section)
        {
            return section != null && section.HideHeader && section.Columns.Count == 4 &&
                !section.Columns[0].RightAlign && section.Columns[1].RightAlign &&
                !section.Columns[2].RightAlign && section.Columns[3].RightAlign;
        }

        private static bool IsKeyValueSection(RunHistorySection section)
        {
            return section != null && section.HideHeader && section.Columns.Count == 2;
        }

        private static bool IsKpiGridSection(RunHistorySection section)
        {
            return section != null && section.Rows != null && section.Rows.Count > 0 &&
                section.Rows[0] != null && section.Rows[0].Labels != null;
        }

        private static bool IsSpeedSummarySection(RunHistorySection section)
        {
            return section != null && !section.HideHeader && section.Columns.Count == 4 &&
                !section.Columns[0].RightAlign && section.Columns[1].RightAlign &&
                section.Columns[2].RightAlign && section.Columns[3].RightAlign;
        }

        private int[] WidthsFor(RunHistorySection section, int totalWidth)
        {
            int count = section.Columns.Count;
            var widths = new int[count];
            if (count == 0) return widths;
            float sum = 0f;
            for (int i = 0; i < count; i++) sum += Math.Max(0.01f, section.Columns[i].Weight);
            int used = 0;
            for (int i = 0; i < count - 1; i++)
            {
                widths[i] = (int)Math.Round(totalWidth * (Math.Max(0.01f, section.Columns[i].Weight) / sum));
                used += widths[i];
            }
            widths[count - 1] = Math.Max(1, totalWidth - used);
            return widths;
        }

        private void RebuildLayout()
        {
            bool prevScrollVisible = scrollBar != null && scrollBar.Visible;
            RebuildLayoutPass();
            bool nextScrollVisible = MaxScroll > 0;
            if (scrollBar != null && nextScrollVisible != prevScrollVisible)
            {
                scrollBar.Visible = nextScrollVisible;
                RebuildLayoutPass();
            }
            UpdateScrollRange();
        }

        private void RebuildLayoutPass()
        {
            var nextLayout = new List<LayoutSection>();
            totalHeight = 0;
            toggleY = 0;
            bool tight = IsTightViewport;
            toggleHeight = Math.Max(RunHistoryPaint.Scale(this, tight ? 25 : 30),
                Font.Height + RunHistoryPaint.Scale(this, tight ? 5 : 10));
            if (record != null && sections.Count > 0 && Width > 40)
            {
                int width = TableWidth;
                int y = RunHistoryPaint.Scale(this, tight ? 2 : 7);
                int index = 0;
                bool togglePlaced = false;
                Font labelFont = smallFont ?? Font;
                Font numFont = valueFont ?? boldFont;
                foreach (RunHistorySection section in sections)
                {
                    if (section == null) { index++; continue; }
                    if (!togglePlaced && index >= compactCount)
                    {
                        toggleY = y;
                        y += toggleHeight + SectionGap;
                        togglePlaced = true;
                    }
                    var ls = new LayoutSection();
                    ls.Section = section;
                    ls.Y = y;
                    bool hasSubtitle = !string.IsNullOrEmpty(section.Subtitle);
                    ls.TitleHeight = Math.Max(RunHistoryPaint.Scale(this, tight ? 17 : 23),
                        boldFont.Height + RunHistoryPaint.Scale(this, tight ? 1 : 5));
                    if (hasSubtitle)
                        ls.TitleHeight = Math.Max(ls.TitleHeight,
                            boldFont.Height + labelFont.Height + RunHistoryPaint.Scale(this, 5));
                    ls.HeaderHeight = (!section.HideHeader && section.Columns.Count > 0)
                        ? Math.Max(RunHistoryPaint.Scale(this, tight ? 20 : 24),
                            labelFont.Height + RunHistoryPaint.Scale(this, tight ? 5 : 8))
                        : 0;
                    int[] widths = WidthsFor(section, width);
                    int x = PadLeft;
                    for (int c = 0; c < section.Columns.Count; c++)
                    {
                        var lc = new LayoutColumn();
                        lc.Spec = section.Columns[c];
                        lc.X = x;
                        lc.Width = widths[c];
                        ls.Columns.Add(lc);
                        x += widths[c];
                    }
                    int rowY = ls.TitleHeight + ls.HeaderHeight;
                    if (section.Rows != null)
                    {
                        int baseRowMin = RunHistoryPaint.Scale(this, tight ? 21 : 26);
                        foreach (RunHistoryRow row in section.Rows)
                        {
                            if (row == null) continue;
                            int rowHeight = Math.Max(baseRowMin, Font.Height + CellPadY * 2);
                            int cellsCount = row.Cells != null ? row.Cells.Length : 0;
                            for (int c = 0; c < cellsCount && c < ls.Columns.Count; c++)
                            {
                                int textWidth = Math.Max(1, ls.Columns[c].Width - CellPadX * 2);
                                if (row.Labels != null && c < row.Labels.Length)
                                {
                                    int labelH = RunHistoryPaint.MeasureCenteredWrappedHeight(
                                        row.Labels[c] ?? "", labelFont, textWidth);
                                    int valueH = RunHistoryPaint.MeasureCenteredWrappedHeight(
                                        row.Cells[c] ?? "", numFont, textWidth);
                                    int kpiPad = RunHistoryPaint.Scale(this, tight ? 2 : 5);
                                    int kpiGap = RunHistoryPaint.Scale(this, tight ? 1 : 2);
                                    rowHeight = Math.Max(rowHeight,
                                        labelH + valueH + kpiGap + kpiPad * 2 + 1);
                                }
                                else if (ls.Columns[c].Spec.Wrap)
                                {
                                    int measured = RunHistoryPaint.MeasureCenteredWrappedHeight(
                                        row.Cells[c] ?? "", Font, textWidth);
                                    rowHeight = Math.Max(rowHeight, measured + CellPadY * 2 + 1);
                                }
                            }
                            var lr = new LayoutRow();
                            lr.Row = row;
                            lr.Y = rowY;
                            lr.Height = rowHeight;
                            ls.Rows.Add(lr);
                            rowY += rowHeight;
                        }
                    }
                    if (!string.IsNullOrEmpty(section.Footer))
                    {
                        int footerWidth = Math.Max(1, width - CellPadX * 2);
                        ls.FooterHeight = Math.Max(RunHistoryPaint.Scale(this, tight ? 21 : 24),
                            RunHistoryPaint.MeasureCenteredWrappedHeight(section.Footer, labelFont, footerWidth) +
                            CellPadY * 2);
                        rowY += ls.FooterHeight;
                    }
                    ls.Height = rowY;
                    nextLayout.Add(ls);
                    y += ls.Height + SectionGap;
                    index++;
                }
                if (!togglePlaced)
                {
                    toggleY = y;
                    y += toggleHeight;
                }
                else
                {
                    y = Math.Max(0, y - SectionGap);
                }
                // Allocate spare height only after measuring wrapped rows. Keep the
                // summary in the same position when extra sections are expanded.
                int count = Math.Min(compactCount, nextLayout.Count);
                int units = count * 2;
                for (int i = 0; i < count; i++) units += nextLayout[i].Rows.Count;
                int spare = ViewportHeight - toggleY - toggleHeight - RunHistoryPaint.Scale(this, 6);
                int extra = Math.Min(RunHistoryPaint.Scale(this, 5), spare / Math.Max(1, units));
                if (tight && extra > 0)
                {
                    int offset = 0;
                    for (int i = 0; i < nextLayout.Count; i++)
                    {
                        LayoutSection item = nextLayout[i];
                        item.Y += offset;
                        if (i >= count) continue;
                        item.TitleHeight += extra;
                        int added = extra;
                        foreach (LayoutRow row in item.Rows)
                        {
                            row.Y += added;
                            row.Height += extra;
                            added += extra;
                        }
                        item.Height += added;
                        offset += added + extra;
                    }
                    toggleY += offset;
                    y += offset;
                }
                totalHeight = Math.Max(0, y);
            }
            layout = nextLayout;
        }

        private Rectangle ToggleScreenRect()
        {
            if (record == null) return Rectangle.Empty;
            int top = ViewportTop + toggleY - scrollOffset;
            return new Rectangle(PadLeft, top, Math.Max(1, TableWidth), toggleHeight);
        }

        private void UpdateScrollRange()
        {
            if (scrollBar == null) return;
            int viewport = ViewportHeight;
            scrollOffset = Math.Max(0, Math.Min(MaxScroll, scrollOffset));
            int barW = RunHistoryPaint.Scale(this, 10);
            int barTop = ViewportTop;
            scrollBar.SetBounds(Width - barW - RunHistoryPaint.Scale(this, 4),
                barTop, barW, Math.Max(1, Height - barTop - PadBottom));
            scrollBar.Configure(MaxScroll, viewport, scrollOffset);
            scrollBar.BackColor = RunHistoryPalette.Card;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            ClearTooltip();
            int step = Math.Max(Font.Height, RunHistoryPaint.Scale(this, 42));
            ScrollBy(-Math.Sign(e.Delta) * step * 2);
        }

        private string TooltipAt(Point point)
        {
            if (record == null) return "";
            if (point.Y < ViewportTop || point.Y > Height - PadBottom) return "";
            if (point.X < PadLeft || point.X > PadLeft + TableWidth) return "";
            int y = point.Y - ViewportTop + scrollOffset;
            foreach (LayoutSection ls in layout)
            {
                if (ls == null) continue;
                if (y < ls.Y || y >= ls.Y + ls.Height) continue;
                foreach (LayoutRow lr in ls.Rows)
                {
                    if (lr == null || lr.Row == null) continue;
                    if (y >= ls.Y + lr.Y && y < ls.Y + lr.Y + lr.Height)
                        return lr.Row.Tooltip ?? "";
                }
                return "";
            }
            return "";
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Rectangle toggle = ToggleScreenRect();
            bool overToggle = !toggle.IsEmpty && toggle.Contains(e.Location) && e.Y >= ViewportTop;
            if (overToggle != toggleHover)
            {
                toggleHover = overToggle;
                Cursor = toggleHover ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            string tip = ToggleScreenRect().Contains(e.Location) ? "" : TooltipAt(e.Location);
            Point nextPoint = new Point(e.X + 12, e.Y + 18);
            if (string.Equals(tip, activeTooltip, StringComparison.Ordinal))
            {
                hoverPoint = nextPoint;
                return;
            }
            activeTooltip = tip ?? "";
            hoverTimer.Stop();
            try
            {
                hoverTip.Hide(this);
                hoverTip.SetToolTip(this, "");
            }
            catch { }
            if (string.IsNullOrEmpty(activeTooltip)) return;
            hoverPoint = nextPoint;
            hoverTimer.Start();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (toggleHover)
            {
                toggleHover = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
            ClearTooltip();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && ToggleScreenRect().Contains(e.Location) &&
                e.Y >= ViewportTop && e.Y <= Height - PadBottom)
            {
                ToggleExpanded();
                return;
            }
            Focus();
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Up || key == Keys.Down || key == Keys.PageUp ||
                key == Keys.PageDown || key == Keys.Home || key == Keys.End ||
                key == Keys.Enter || key == Keys.Space)
            {
                return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Control && e.KeyCode == Keys.C)
            {
                try { Clipboard.SetText(PlainText ?? ""); } catch { }
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                ToggleExpanded();
                e.Handled = true;
                return;
            }
            int page = Math.Max(1, ViewportHeight - RunHistoryPaint.Scale(this, 48));
            if (e.KeyCode == Keys.PageDown) ScrollBy(page);
            else if (e.KeyCode == Keys.PageUp) ScrollBy(-page);
            else if (e.KeyCode == Keys.Home) ScrollBy(-scrollOffset);
            else if (e.KeyCode == Keys.End) ScrollBy(MaxScroll - scrollOffset);
            else if (e.KeyCode == Keys.Down) ScrollBy(RunHistoryPaint.Scale(this, 36));
            else if (e.KeyCode == Keys.Up) ScrollBy(-RunHistoryPaint.Scale(this, 36));
            else return;
            e.Handled = true;
        }

        private void ScrollBy(int delta)
        {
            int next = Math.Max(0, Math.Min(MaxScroll, scrollOffset + delta));
            scrollOffset = next;
            if (scrollBar.Value != next) scrollBar.Value = next;
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            Color card = RunHistoryPalette.Card;
            if (scrollBar.BackColor != card) scrollBar.BackColor = card;
            float scale = UiScale.For(this);
            // See RunHistoryListTable.PaintBackdrop: the corners must show the
            // real page backdrop so the rounded card has no rectangular ears.
            PaintBackdrop(g);
            float stroke = Math.Max(1f, scale);
            float inset = stroke * 0.5f;
            using (GraphicsPath outer = RunHistoryPaint.RoundedRect(
                new RectangleF(inset, inset, Math.Max(1f, Width - stroke), Math.Max(1f, Height - stroke)),
                RunHistoryPaint.Scale(this, 6)))
            {
                using (var fill = new SolidBrush(card)) g.FillPath(fill, outer);
                GraphicsState state = g.Save();
                g.SetClip(outer);
                if (record == null)
                {
                    DrawEmpty(g);
                }
                else
                {
                    DrawTable(g);
                }
                g.Restore(state);
                using (var border = new Pen(RunHistoryPalette.CardBorder, stroke))
                {
                    g.DrawPath(border, outer);
                }
            }
        }

        private void PaintBackdrop(Graphics g)
        {
            Control parent = Parent;
            if (parent == null)
            {
                using (var back = new SolidBrush(RunHistoryPalette.WindowBack))
                    g.FillRectangle(back, ClientRectangle);
                return;
            }
            GraphicsState state = g.Save();
            try
            {
                g.TranslateTransform(-Left, -Top);
                Rectangle clip = new Rectangle(0, 0, Width, Height);
                clip.Offset(Left, Top);
                using (var pe = new PaintEventArgs(g, clip))
                {
                    InvokePaintBackground(parent, pe);
                    InvokePaint(parent, pe);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private void DrawEmpty(Graphics g)
        {
            int iconSize = RunHistoryPaint.Scale(this, 30);
            int gap = RunHistoryPaint.Scale(this, 10);
            int labelH = RunHistoryPaint.Scale(this, 26);
            int totalH = iconSize + gap + labelH;
            int top = Math.Max(iconSize / 2, (Height - totalH) / 2);
            B3Icons.Draw(g, B3Icon.Clock, new RectangleF((Width - iconSize) / 2f,
                top, iconSize, iconSize), DashboardPalette.Accent);
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            using (Font heading = B3Fonts.ScaledTextPx(15f, FontStyle.Bold, UiScale.For(this)))
                TextRenderer.DrawText(g, UiLanguage.T("暂无运行记录", "No runs recorded yet"),
                    heading, new Rectangle(0, top + iconSize + gap, Width, labelH),
                    DashboardPalette.Muted, flags);
        }

        private void DrawFixedHeader(Graphics g)
        {
            if (record == null) return;
            using (var headerBack = new SolidBrush(RunHistoryPalette.Card))
                g.FillRectangle(headerBack, 0, 0, Width, ViewportTop);
            Font headingFont = titleFont ?? boldFont;
            int contentRight = Width - PadLeft;
            var titleRect = new Rectangle(PadLeft, PadTop,
                Math.Max(1, contentRight - PadLeft),
                Math.Max(1, headingFont.Height + RunHistoryPaint.Scale(this, 2)));
            TextRenderer.DrawText(g, RunHistoryContent.RunTitle(record), headingFont, titleRect,
                RunHistoryPalette.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            var subRect = new Rectangle(PadLeft, titleRect.Bottom + RunHistoryPaint.Scale(this, 2),
                Math.Max(1, contentRight - PadLeft), Math.Max(1, Font.Height + 2));
            TextRenderer.DrawText(g, RunHistoryContent.RunSubtitle(record), Font, subRect,
                RunHistoryPalette.Muted,
                TextFormatFlags.Top | TextFormatFlags.Left |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            float headerHair = Math.Max(1f, RunHistoryPaint.Scale(this, 1));
            using (var grid = new Pen(RunHistoryPalette.Grid, headerHair))
                g.DrawLine(grid, PadLeft, ViewportTop - headerHair * 0.5f,
                    contentRight, ViewportTop - headerHair * 0.5f);
        }

        private void DrawToggle(Graphics g, int viewportTop, int viewportBottom)
        {
            Rectangle rect = ToggleScreenRect();
            if (rect.IsEmpty || rect.Bottom < viewportTop || rect.Top > viewportBottom) return;
            float toggleHair = Math.Max(1f, RunHistoryPaint.Scale(this, 1));
            float toggleInset = toggleHair * 0.5f;
            using (GraphicsPath path = RunHistoryPaint.RoundedRect(
                new RectangleF(rect.X + toggleInset, rect.Y + toggleInset, rect.Width - toggleHair, rect.Height - toggleHair),
                RunHistoryPaint.Scale(this, 6)))
            {
                using (var fill = new SolidBrush(toggleHover ? RunHistoryPalette.RowHover : RunHistoryPalette.InsetCard))
                    g.FillPath(fill, path);
                using (var border = new Pen(toggleHover ? RunHistoryPalette.HoverBorder : RunHistoryPalette.InsetBorder, toggleHair))
                    g.DrawPath(border, path);
            }
            string label = expanded ? UiLanguage.T("收起详情 ▾", "Less details ▾")
                : UiLanguage.T("更多详情 ▸", "More details ▸");
            TextRenderer.DrawText(g, label, boldFont, rect,
                toggleHover ? RunHistoryPalette.Accent : RunHistoryPalette.BlueText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                TextFormatFlags.PreserveGraphicsClipping);
        }

        private void DrawTable(Graphics g)
        {
            int viewportTop = ViewportTop;
            int viewportBottom = Height - PadBottom;
            Rectangle clip = new Rectangle(0, viewportTop, Width, Math.Max(1, viewportBottom - viewportTop));
            GraphicsState state = g.Save();
            g.SetClip(clip, CombineMode.Intersect);
            float tableHair = Math.Max(1f, RunHistoryPaint.Scale(this, 1));
            float insetRadius = RunHistoryPaint.Scale(this, 6);
            Font labelFont = smallFont ?? Font;
            Font numFont = valueFont ?? boldFont;
            int tableLeft = PadLeft;
            int tableWidth = TableWidth;
            int pillW = RunHistoryPaint.Scale(this, 3);
            int pillGap = RunHistoryPaint.Scale(this, 6);
            using (var grid = new Pen(RunHistoryPalette.Grid, tableHair))
            using (var boxBorder = new Pen(RunHistoryPalette.InsetBorder, tableHair))
            using (var accent = new SolidBrush(RunHistoryPalette.Accent))
            {
                foreach (LayoutSection ls in layout)
                {
                    int top = viewportTop + ls.Y - scrollOffset;
                    if (top + ls.Height < viewportTop || top > viewportBottom) continue;
                    RunHistorySection section = ls.Section;
                    bool isBenchPairs = IsBenchPairGrid(section);
                    bool isKeyValue = IsKeyValueSection(section);
                    bool isKpiGrid = IsKpiGridSection(section);
                    bool isSpeed = IsSpeedSummarySection(section);

                    // Clean section heading directly on the card surface (no heavy full-bleed bar).
                    bool hasSubtitle = !string.IsNullOrEmpty(section.Subtitle);
                    int headingTextX = tableLeft + pillW + pillGap;
                    int headingTextW = Math.Max(1, tableWidth - pillW - pillGap);
                    if (!hasSubtitle)
                    {
                        int pillH = Math.Max(RunHistoryPaint.Scale(this, 11), boldFont.Height - RunHistoryPaint.Scale(this, 3));
                        int pillY = top + Math.Max(0, (ls.TitleHeight - pillH) / 2);
                        using (GraphicsPath bar = RunHistoryPaint.RoundedRect(
                            new RectangleF(tableLeft, pillY, pillW, pillH), pillW * 0.5f))
                            g.FillPath(accent, bar);
                        var titleRect = new Rectangle(headingTextX, top, headingTextW, ls.TitleHeight);
                        TextRenderer.DrawText(g, section.Title ?? "", boldFont, titleRect,
                            RunHistoryPalette.Ink,
                            TextFormatFlags.VerticalCenter | TextFormatFlags.Left |
                            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                            TextFormatFlags.PreserveGraphicsClipping);
                    }
                    else
                    {
                        int titleH = Math.Max(1, boldFont.Height + 1);
                        int pillH = Math.Max(RunHistoryPaint.Scale(this, 11), boldFont.Height - RunHistoryPaint.Scale(this, 3));
                        using (GraphicsPath bar = RunHistoryPaint.RoundedRect(
                            new RectangleF(tableLeft, top + RunHistoryPaint.Scale(this, 2), pillW, pillH), pillW * 0.5f))
                            g.FillPath(accent, bar);
                        var titleRect = new Rectangle(headingTextX, top, headingTextW, titleH);
                        TextRenderer.DrawText(g, section.Title ?? "", boldFont, titleRect,
                            RunHistoryPalette.Ink,
                            TextFormatFlags.Top | TextFormatFlags.Left |
                            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                            TextFormatFlags.PreserveGraphicsClipping);
                        var subRect = new Rectangle(headingTextX, titleRect.Bottom + RunHistoryPaint.Scale(this, 1),
                            headingTextW, Math.Max(1, labelFont.Height + 2));
                        TextRenderer.DrawText(g, section.Subtitle, labelFont, subRect,
                            RunHistoryPalette.Muted,
                            TextFormatFlags.Top | TextFormatFlags.Left |
                            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                            TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                            TextFormatFlags.PreserveGraphicsClipping);
                    }

                    // Rounded inset sub-card holding the section's table/metrics.
                    int boxTop = top + ls.TitleHeight;
                    int boxHeight = Math.Max(2, ls.Height - ls.TitleHeight);
                    float boxInset = tableHair * 0.5f;
                    RectangleF boxRect = new RectangleF(tableLeft + boxInset, boxTop + boxInset,
                        Math.Max(1f, tableWidth - tableHair), Math.Max(1f, boxHeight - tableHair));
                    using (GraphicsPath boxPath = RunHistoryPaint.RoundedRect(boxRect, insetRadius))
                    {
                        using (var boxFill = new SolidBrush(RunHistoryPalette.InsetCard))
                            g.FillPath(boxFill, boxPath);
                        GraphicsState boxState = g.Save();
                        g.SetClip(boxPath, CombineMode.Intersect);

                        int headerTop = boxTop;
                        if (ls.HeaderHeight > 0)
                        {
                            using (var headerBack = new SolidBrush(RunHistoryPalette.HeaderBack))
                                g.FillRectangle(headerBack, tableLeft, headerTop, tableWidth, ls.HeaderHeight);
                            for (int c = 0; c < ls.Columns.Count; c++)
                            {
                                LayoutColumn col = ls.Columns[c];
                                var rect = new Rectangle(col.X + CellPadX, headerTop,
                                    Math.Max(1, col.Width - CellPadX * 2), ls.HeaderHeight);
                                if (c == 0)
                                    RunHistoryPaint.DrawLeftSingle(g, col.Spec.Header ?? "", labelFont, rect, RunHistoryPalette.Muted);
                                else if (col.Spec.RightAlign && !isSpeed)
                                    RunHistoryPaint.DrawRightSingle(g, col.Spec.Header ?? "", labelFont, rect, RunHistoryPalette.Muted);
                                else
                                    RunHistoryPaint.DrawCenteredSingle(g, col.Spec.Header ?? "", labelFont, rect, RunHistoryPalette.Muted);
                            }
                            g.DrawLine(grid, tableLeft, headerTop + ls.HeaderHeight - tableHair * 0.5f,
                                tableLeft + tableWidth, headerTop + ls.HeaderHeight - tableHair * 0.5f);
                        }

                        int rowIndex = 0;
                        int totalRows = ls.Rows.Count;
                        foreach (LayoutRow lr in ls.Rows)
                        {
                            int rowTop = top + lr.Y;
                            if (rowTop + lr.Height < viewportTop) { rowIndex++; continue; }
                            if (rowTop > viewportBottom) break;
                            bool warning = lr.Row.Tone == 1;
                            if (warning)
                            {
                                using (var brush = new SolidBrush(RunHistoryPalette.WarningTint))
                                    g.FillRectangle(brush, tableLeft, rowTop, tableWidth, lr.Height);
                            }
                            else if (!isKpiGrid && !isBenchPairs && rowIndex % 2 == 1)
                            {
                                using (var brush = new SolidBrush(RunHistoryPalette.RowAlt))
                                    g.FillRectangle(brush, tableLeft, rowTop, tableWidth, lr.Height);
                            }

                            for (int c = 0; c < ls.Columns.Count; c++)
                            {
                                LayoutColumn col = ls.Columns[c];
                                string text = lr.Row.Cells != null && c < lr.Row.Cells.Length
                                    ? (lr.Row.Cells[c] ?? "") : "";
                                Color ink = warning ? RunHistoryPalette.WarningText : RunHistoryPalette.Ink;
                                int cellWidth = Math.Max(1, col.Width - CellPadX * 2);

                                if (lr.Row.Labels != null && c < lr.Row.Labels.Length)
                                {
                                    // KPI metric tile (Token usage grid).
                                    string label = lr.Row.Labels[c] ?? "";
                                    int labelH = RunHistoryPaint.MeasureCenteredWrappedHeight(label, labelFont, cellWidth);
                                    int valueH = RunHistoryPaint.MeasureCenteredWrappedHeight(text, numFont, cellWidth);
                                    int kGap = RunHistoryPaint.Scale(this, IsTightViewport ? 1 : 2);
                                    int totalH = labelH + kGap + valueH;
                                    int startY = rowTop + Math.Max(0, (lr.Height - totalH) / 2);
                                    var labelRect = new Rectangle(col.X + CellPadX, startY, cellWidth, labelH);
                                    var valueRect = new Rectangle(col.X + CellPadX, startY + labelH + kGap,
                                        cellWidth, valueH);
                                    RunHistoryPaint.DrawCenteredWrapped(g, label, labelFont, labelRect,
                                        RunHistoryPalette.Muted);
                                    RunHistoryPaint.DrawCenteredWrapped(g, text, numFont, valueRect,
                                        text == "—" ? RunHistoryPalette.Muted : ink);
                                    if (c < ls.Columns.Count - 1)
                                        g.DrawLine(grid, col.X + col.Width - tableHair * 0.5f, rowTop,
                                            col.X + col.Width - tableHair * 0.5f, rowTop + lr.Height);
                                }
                                else if (isBenchPairs)
                                {
                                    // 2x2 Bench cards: label left-aligned (Muted), value right-aligned (Bold).
                                    var cell = new Rectangle(col.X + CellPadX, rowTop, cellWidth, lr.Height);
                                    if (c % 2 == 0)
                                    {
                                        RunHistoryPaint.DrawLeftSingle(g, text, Font, cell, RunHistoryPalette.Muted);
                                    }
                                    else
                                    {
                                        bool isEmptyVal = text == "—";
                                        RunHistoryPaint.DrawRightSingle(g, text, isEmptyVal ? Font : numFont, cell,
                                            isEmptyVal ? RunHistoryPalette.Muted : ink);
                                        if (c == 1)
                                            g.DrawLine(grid, col.X + col.Width - tableHair * 0.5f, rowTop,
                                                col.X + col.Width - tableHair * 0.5f, rowTop + lr.Height);
                                    }
                                }
                                else if (isKeyValue)
                                {
                                    // 2-column key/value rows: clean left label + right value (or left-wrapped for long values).
                                    if (c == 0)
                                    {
                                        var cell = new Rectangle(col.X + CellPadX, rowTop + CellPadY,
                                            cellWidth, Math.Max(1, lr.Height - CellPadY * 2));
                                        if (col.Spec.Wrap)
                                            RunHistoryPaint.DrawLeftWrapped(g, text, Font, cell,
                                                warning ? RunHistoryPalette.WarningText : RunHistoryPalette.Muted);
                                        else
                                            RunHistoryPaint.DrawLeftSingle(g, text, Font,
                                                new Rectangle(col.X + CellPadX, rowTop, cellWidth, lr.Height),
                                                warning ? RunHistoryPalette.WarningText : RunHistoryPalette.Muted);
                                    }
                                    else
                                    {
                                        bool singleLineFits = UiText.Width(text, Font) <= cellWidth;
                                        bool isEmptyVal = text == "—" || text == "— / —";
                                        Font valFont = (!warning && !isEmptyVal && singleLineFits && indexOfSection(ls) < compactCount)
                                            ? numFont : Font;
                                        if (col.Spec.Wrap && !singleLineFits)
                                        {
                                            var cell = new Rectangle(col.X + CellPadX, rowTop + CellPadY,
                                                cellWidth, Math.Max(1, lr.Height - CellPadY * 2));
                                            RunHistoryPaint.DrawLeftWrapped(g, text, Font, cell, ink);
                                        }
                                        else
                                        {
                                            var cell = new Rectangle(col.X + CellPadX, rowTop, cellWidth, lr.Height);
                                            RunHistoryPaint.DrawRightSingle(g, text, valFont, cell,
                                                isEmptyVal ? RunHistoryPalette.Muted : ink);
                                        }
                                    }
                                }
                                else if (isSpeed)
                                {
                                    // Speed summary table: metric name left-aligned, numbers centered & bold.
                                    var cell = new Rectangle(col.X + CellPadX, rowTop, cellWidth, lr.Height);
                                    if (c == 0)
                                    {
                                        RunHistoryPaint.DrawLeftSingle(g, text, Font, cell, RunHistoryPalette.Muted);
                                    }
                                    else
                                    {
                                        bool isEmptyVal = text == "—" || text == "未采到" || text == "Not sampled";
                                        RunHistoryPaint.DrawCenteredSingle(g, text, isEmptyVal ? Font : numFont, cell,
                                            isEmptyVal ? RunHistoryPalette.Muted : ink);
                                    }
                                }
                                else
                                {
                                    // General multi-column table (Request details, Phase hardware, Natural compare).
                                    if (col.Spec.Wrap)
                                    {
                                        var cell = new Rectangle(col.X + CellPadX, rowTop + CellPadY,
                                            cellWidth, Math.Max(1, lr.Height - CellPadY * 2));
                                        if (c == 0) RunHistoryPaint.DrawLeftWrapped(g, text, Font, cell, ink);
                                        else RunHistoryPaint.DrawCenteredWrapped(g, text, Font, cell, ink);
                                    }
                                    else
                                    {
                                        var cell = new Rectangle(col.X + CellPadX, rowTop, cellWidth, lr.Height);
                                        if (c == 0) RunHistoryPaint.DrawLeftSingle(g, text, Font, cell, ink);
                                        else if (col.Spec.RightAlign) RunHistoryPaint.DrawRightSingle(g, text, Font, cell, ink);
                                        else RunHistoryPaint.DrawCenteredSingle(g, text, Font, cell, ink);
                                    }
                                }
                            }

                            bool hasMoreBelow = rowIndex < totalRows - 1 || ls.FooterHeight > 0;
                            if (hasMoreBelow)
                            {
                                g.DrawLine(grid, tableLeft, rowTop + lr.Height - tableHair * 0.5f,
                                    tableLeft + tableWidth, rowTop + lr.Height - tableHair * 0.5f);
                            }
                            rowIndex++;
                        }

                        if (ls.FooterHeight > 0 && !string.IsNullOrEmpty(section.Footer))
                        {
                            int footerTop = top + ls.Height - ls.FooterHeight;
                            if (footerTop + ls.FooterHeight >= viewportTop && footerTop <= viewportBottom)
                            {
                                using (var footerFill = new SolidBrush(RunHistoryPalette.HeaderBack))
                                    g.FillRectangle(footerFill, tableLeft, footerTop, tableWidth, ls.FooterHeight);
                                var footerRect = new Rectangle(tableLeft + CellPadX, footerTop,
                                    Math.Max(1, tableWidth - CellPadX * 2), ls.FooterHeight);
                                RunHistoryPaint.DrawCenteredWrapped(g, section.Footer, labelFont,
                                    footerRect, RunHistoryPalette.Muted);
                            }
                        }
                        g.Restore(boxState);
                        g.DrawPath(boxBorder, boxPath);
                    }
                }
                DrawToggle(g, viewportTop, viewportBottom);
            }
            g.Restore(state);
            // Paint the fixed header last with an opaque backing so scrolled rows
            // can never show through behind the title/subtitle.
            DrawFixedHeader(g);
        }

        private int indexOfSection(LayoutSection target)
        {
            for (int i = 0; i < layout.Count; i++)
            {
                if (ReferenceEquals(layout[i], target)) return i;
            }
            return -1;
        }
    }

    internal sealed class RunHistoryDialog : B3PageControl, IB3ThemedForm
    {
        private readonly FlatButton limitButton;
        private readonly RunHistoryStore store;
        private readonly Func<string> baseUrlProvider;
        private readonly Func<string> apiKeyProvider;
        private readonly Func<Task> onBenchCompletedAsync;
        private readonly RunHistoryListTable list;
        private readonly RunDetailsTableView details;
        private readonly FlatButton benchButton;
        private readonly FlatButton exportButton;
        private readonly FlatButton deleteButton;
        private readonly FlatButton clearButton;
        private readonly FlatButton closeButton;
        private readonly Label statusLabel;
        private List<RunRecord> records = new List<RunRecord>();
        private string statusText = "";
        private bool statusTextIsInfo;
        private CancellationTokenSource benchCts;
        private System.Windows.Forms.Timer benchTimer;
        private System.Diagnostics.Stopwatch benchWatch;
        private int benchStep;
        private string benchStepLabel = "";

        internal RunHistoryDialog(RunHistoryStore historyStore)
            : this(historyStore, null, null, null)
        {
        }

        internal RunHistoryDialog(
            RunHistoryStore historyStore,
            Func<string> serverBaseUrlProvider,
            Func<string> serverApiKeyProvider,
            Func<Task> onBenchmarkCompletedAsync)
        {
            store = historyStore ?? new RunHistoryStore(LauncherStorage.HistoryPath);
            baseUrlProvider = serverBaseUrlProvider;
            apiKeyProvider = serverApiKeyProvider;
            onBenchCompletedAsync = onBenchmarkCompletedAsync;
            Text = UiLanguage.T("运行记录", "Run history");
            ClientSize = new Size(900, 600);
            MinimumSize = new Size(780, 500);
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            MaximizeBox = false;
            BackColor = RunHistoryPalette.WindowBack;
            ForeColor = RunHistoryPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 8.7F, FontStyle.Regular, GraphicsUnit.Point);
            KeyPreview = true;

            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            limitButton = MakeButton(UiLanguage.T("记录上限", "Run limit"), B3ButtonVariant.Secondary);
            limitButton.Click += delegate {
                using (var dialog = new RecordLimitDialog(true))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                }
                if (!store.ApplyLimit())
                    UiPrompt.Show(this, UiLanguage.T("设置已保存，但未能清理旧记录。", "Limit saved, but older runs could not be removed."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Reload();
            };
            Controls.Add(limitButton);
            list = new RunHistoryListTable();
            list.Location = new Point(12, 12);
            list.Size = new Size(412, 536);
            list.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            list.SelectedIndexChanged += delegate { ShowSelected(); };
            Controls.Add(list);

            details = new RunDetailsTableView();
            details.Location = new Point(434, 12);
            details.Size = new Size(454, 536);
            details.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(details);

            statusLabel = new Label();
            statusLabel.Location = new Point(12, 556);
            statusLabel.Size = new Size(400, 32);
            statusLabel.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            statusLabel.AutoEllipsis = true;
            statusLabel.TextChanged += delegate { LayoutPageForHost(); };
            statusLabel.TextAlign = ContentAlignment.MiddleLeft;
            statusLabel.ForeColor = RunHistoryPalette.Muted;
            statusLabel.BackColor = Color.Transparent;
            Controls.Add(statusLabel);

            closeButton = MakeButton(UiLanguage.T("关闭", "Close"), B3ButtonVariant.Secondary);
            closeButton.Location = new Point(812, 556);
            closeButton.Size = new Size(76, 32);
            closeButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            closeButton.Click += delegate { Close(); };
            Controls.Add(closeButton);

            exportButton = MakeButton(UiLanguage.T("导出 CSV", "Export CSV"), B3ButtonVariant.Secondary);
            exportButton.Location = new Point(714, 556);
            exportButton.Size = new Size(90, 32);
            exportButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            exportButton.Click += delegate { ExportSelected(); };
            Controls.Add(exportButton);

            deleteButton = MakeButton(UiLanguage.T("删除此条", "Delete selected"), B3ButtonVariant.Danger);
            deleteButton.Location = new Point(610, 556);
            deleteButton.Size = new Size(96, 32);
            deleteButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            deleteButton.Click += delegate { DeleteSelected(); };
            Controls.Add(deleteButton);

            clearButton = MakeButton(UiLanguage.T("清空全部", "Clear all"), B3ButtonVariant.Danger);
            clearButton.Location = new Point(518, 556);
            clearButton.Size = new Size(84, 32);
            clearButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            clearButton.Click += delegate { ClearAll(); };
            Controls.Add(clearButton);

            benchButton = MakeButton(UiLanguage.T("基准测试", "Benchmark"), B3ButtonVariant.Primary);
            benchButton.Location = new Point(420, 556);
            benchButton.Size = new Size(90, 32);
            benchButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            benchButton.Click += async delegate { await RunBenchmarkAsync(); };
            Controls.Add(benchButton);

            KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) Close();
                else if (e.KeyCode == Keys.Delete && benchCts == null) DeleteSelected();
            };

            ApplyThemeColors();
            LayoutPageForHost();
            Reload();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutPageForHost();
        }

        private static int HistoryPx(float value, float scale)
        {
            return (int)Math.Round(value * scale);
        }

        private static int MeasureButtonWidth(FlatButton button, int minimum, float scale)
        {
            if (button == null) return minimum;
            int measured = UiText.Measure(button.Text ?? "", button.Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width +
                HistoryPx(22f, scale);
            return Math.Max(minimum, measured);
        }

        private void LayoutPageForHost()
        {
            if (list == null || details == null || statusLabel == null ||
                benchButton == null || clearButton == null || deleteButton == null ||
                exportButton == null || closeButton == null)
            {
                return;
            }
            float s = EffectiveScale;
            if (s <= 0.05f || float.IsNaN(s) || float.IsInfinity(s)) s = 1f;
            int W = ClientSize.Width;
            int H = ClientSize.Height;
            if (W <= 8 || H <= 8) return;
            int pad = HistoryPx(IsHostedInWindow ? 2f : 12f, s);
            int gap = HistoryPx(8f, s);
            int groupGap = HistoryPx(14f, s);
            int btnH = HistoryPx(32f, s);
            int btnY = H - pad - btnH;

            int benchW = MeasureButtonWidth(benchButton, HistoryPx(90f, s), s);
            int clearW = MeasureButtonWidth(clearButton, HistoryPx(82f, s), s);
            int deleteW = MeasureButtonWidth(deleteButton, HistoryPx(86f, s), s);
            int exportW = MeasureButtonWidth(exportButton, HistoryPx(88f, s), s);
            int closeW = MeasureButtonWidth(closeButton, HistoryPx(72f, s), s);
            int totalButtons = clearW + deleteW + exportW + benchW + closeW + gap * 3 + groupGap;
            if (totalButtons + pad * 2 > W)
            {
                // Extremely narrow host: keep all actions on screen by trimming padding.
                gap = Math.Max(2, gap / 2);
                groupGap = gap;
                benchW = Math.Max(HistoryPx(70f, s), benchW - HistoryPx(8f, s));
                clearW = Math.Max(HistoryPx(64f, s), clearW - HistoryPx(8f, s));
                deleteW = Math.Max(HistoryPx(70f, s), deleteW - HistoryPx(10f, s));
                exportW = Math.Max(HistoryPx(68f, s), exportW - HistoryPx(8f, s));
                closeW = Math.Max(HistoryPx(58f, s), closeW - HistoryPx(8f, s));
            }
            // Group destructive actions (Clear / Delete) away from the primary
            // Benchmark action to reduce misclicks and clarify visual hierarchy.
            int closeX = W - pad - closeW;
            int benchX = closeX - gap - benchW;
            int exportX = benchX - gap - exportW;
            int deleteX = exportX - groupGap - deleteW;
            int clearX = deleteX - gap - clearW;
            clearButton.SetBounds(Math.Max(0, clearX), btnY, clearW, btnH);
            deleteButton.SetBounds(Math.Max(0, deleteX), btnY, deleteW, btnH);
            exportButton.SetBounds(Math.Max(0, exportX), btnY, exportW, btnH);
            benchButton.SetBounds(Math.Max(0, benchX), btnY, benchW, btnH);
            closeButton.SetBounds(Math.Max(0, closeX), btnY, closeW, btnH);

            int top = pad;
            int contentBottom;
            int statusWidth = TextRenderer.MeasureText(statusLabel.Text, statusLabel.Font).Width;
            int limitW = MeasureButtonWidth(limitButton, HistoryPx(86f, s), s);
            int statusX = pad + limitW + gap;
            bool wrapLimit = statusX > clearX;
            limitButton.SetBounds(pad, wrapLimit ? btnY - btnH - gap : btnY, limitW, btnH);
            if (wrapLimit || statusWidth > clearX - statusX - gap)
            {
                int statusH = wrapLimit ? btnH : HistoryPx(20f, s);
                int statusY = wrapLimit ? limitButton.Top : btnY - HistoryPx(4f, s) - statusH;
                int x = wrapLimit ? statusX : pad;
                statusLabel.SetBounds(x, statusY, Math.Max(1, W - x - pad), statusH);
                contentBottom = statusY - HistoryPx(6f, s);
            }
            else
            {
                statusLabel.SetBounds(statusX, btnY,
                    Math.Max(1, clearX - statusX - gap), btnH);
                contentBottom = btnY - HistoryPx(10f, s);
            }
            int contentH = Math.Max(HistoryPx(70f, s), contentBottom - top);
            int paneGap = HistoryPx(10f, s);
            // Keep the three list columns readable and cap their share on wide windows.
            int availableW = Math.Max(2, W - pad * 2 - paneGap);
            int listW = (int)Math.Round(availableW * 0.30f);
            int minListW = Math.Min(HistoryPx(190f, s), Math.Max(1, availableW / 3));
            int maxListW = HistoryPx(255f, s);
            listW = Math.Max(minListW, Math.Min(maxListW, listW));
            if (listW >= availableW) listW = Math.Max(1, availableW - 1);
            int detailsW = Math.Max(1, availableW - listW);
            list.Visible = true;
            list.SetBounds(pad, top, listW, contentH);
            details.SetBounds(pad + listW + paneGap, top, detailsW, contentH);
        }

        internal int RecordCount
        {
            get { return records.Count; }
        }

        internal string DetailsText
        {
            get { return details == null ? "" : (details.PlainText ?? ""); }
        }

        internal bool DetailsExpanded
        {
            get { return details != null && details.Expanded; }
        }

        internal int DetailsScrollOffset
        {
            get { return details == null ? 0 : details.ScrollOffsetValue; }
        }

        internal bool DetailsNeedScroll
        {
            get { return details != null && details.NeedsScroll; }
        }

        internal void ScrollDetails(int delta)
        {
            if (details != null) details.ScrollForTest(delta);
        }

        internal void SetDetailsExpanded(bool expanded)
        {
            if (details != null) details.SetExpanded(expanded);
        }

        internal void ToggleDetails()
        {
            if (details != null) details.ToggleExpanded();
        }

        internal void SelectRecordAt(int index)
        {
            if (list == null || index < 0 || index >= records.Count) return;
            list.SelectedIndex = index;
            ShowSelected();
        }

        private FlatButton MakeButton(string text, B3ButtonVariant variant)
        {
            var button = new FlatButton();
            button.B3Variant = variant;
            button.Text = text;
            button.Font = new Font("Microsoft YaHei UI", 8.7F, FontStyle.Regular, GraphicsUnit.Point);
            button.Margin = new Padding(8, 0, 0, 0);
            button.AccessibleRole = AccessibleRole.PushButton;
            return button;
        }

        public void ApplyB3Theme()
        {
            ApplyThemeColors();
            Invalidate(true);
        }

        private void ApplyThemeColors()
        {
            BackColor = RunHistoryPalette.WindowBack;
            ForeColor = RunHistoryPalette.Ink;
            statusLabel.BackColor = Color.Transparent;
            statusLabel.ForeColor = RunHistoryPalette.Muted;
            list.BackColor = RunHistoryPalette.WindowBack;
            details.BackColor = RunHistoryPalette.WindowBack;
            Invalidate(true);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            CancelBenchmark();
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CancelBenchmark();
                if (benchTimer != null)
                {
                    benchTimer.Dispose();
                    benchTimer = null;
                }
            }
            base.Dispose(disposing);
        }

        private void CancelBenchmark()
        {
            if (benchCts != null)
            {
                try { benchCts.Cancel(); } catch { }
            }
            if (benchTimer != null)
            {
                try { benchTimer.Stop(); } catch { }
            }
        }

        private void UpdateBenchStatusText()
        {
            if (benchWatch == null) return;
            string elapsed = benchWatch.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s";
            string text = benchStep > 0
                ? UiLanguage.T(
                    "基准测试 " + benchStep + "/4 · " + benchStepLabel + " (" + elapsed + ")…",
                    "Bench " + benchStep + "/4 · " + benchStepLabel + " (" + elapsed + ")…")
                : UiLanguage.T("正在检查服务状态…", "Checking service…");
            statusText = text;
            statusTextIsInfo = true;
            UpdateStatusLabel();
        }

        private async Task RunBenchmarkAsync()
        {
            if (benchCts != null)
            {
                CancelBenchmark();
                statusText = UiLanguage.T("正在取消基准测试…", "Cancelling benchmark…");
                statusTextIsInfo = true;
                UpdateStatusLabel();
                return;
            }

            string baseUrl = baseUrlProvider != null ? baseUrlProvider() : ServerEndpoint.BaseUrl;
            string apiKey = apiKeyProvider != null ? apiKeyProvider() : null;

            var cts = new CancellationTokenSource();
            benchCts = cts;
            benchStep = 0;
            benchStepLabel = "";
            benchWatch = System.Diagnostics.Stopwatch.StartNew();
            benchButton.Text = UiLanguage.T("取消测试", "Cancel");
            limitButton.Enabled = false;
            clearButton.Enabled = false;
            deleteButton.Enabled = false;
            exportButton.Enabled = false;

            if (benchTimer == null)
            {
                benchTimer = new System.Windows.Forms.Timer();
                benchTimer.Interval = 200;
                benchTimer.Tick += delegate
                {
                    if (!IsDisposed && benchCts != null) UpdateBenchStatusText();
                };
            }
            UpdateBenchStatusText();
            benchTimer.Start();

            BenchRunResult result = null;
            try
            {
                result = await BasaltBenchmarkRunner.RunAsync(baseUrl, apiKey, delegate(BenchProgress progress)
                {
                    if (IsDisposed || Disposing || progress == null) return;
                    try
                    {
                        BeginInvoke(new Action(delegate
                        {
                            if (IsDisposed || benchCts == null) return;
                            benchStep = progress.Step;
                            benchStepLabel = progress.Label;
                            UpdateBenchStatusText();
                        }));
                    }
                    catch { }
                }, cts.Token);
            }
            finally
            {
                if (benchTimer != null) benchTimer.Stop();
                if (benchWatch != null) benchWatch.Stop();
                benchCts = null;
                cts.Dispose();
                if (!IsDisposed)
                {
                    benchButton.Text = UiLanguage.T("基准测试", "Benchmark");
                    limitButton.Enabled = true;
                    clearButton.Enabled = records.Count > 0;
                    deleteButton.Enabled = records.Count > 0;
                    exportButton.Enabled = records.Count > 0;
                }
            }

            if (IsDisposed || Disposing || result == null) return;
            if (result.Cancelled)
            {
                statusText = UiLanguage.T("已取消基准测试", "Benchmark cancelled");
                statusTextIsInfo = true;
                UpdateStatusLabel();
                return;
            }
            if (!result.Success)
            {
                statusText = result.ErrorMessage;
                statusTextIsInfo = false;
                UpdateStatusLabel();
                UiPrompt.Show(this, result.ErrorMessage, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (onBenchCompletedAsync != null)
            {
                try { await onBenchCompletedAsync(); } catch { }
            }
            if (IsDisposed || Disposing) return;

            Reload();
            if (records.Count > 0) SelectRecordAt(0);
            statusText = UiLanguage.T("基准测试完成", "Benchmark complete");
            statusTextIsInfo = true;
            UpdateStatusLabel();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyThemeColors();
            if (list != null) ActiveControl = list;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            list.Focus();
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            ApplyThemeColors();
            LayoutPageForHost();
            if (list != null) list.Invalidate();
            if (details != null) details.Invalidate();
        }

        private void Reload()
        {
            string keepId = null;
            if (list.SelectedIndex >= 0 && list.SelectedIndex < records.Count)
                keepId = records[list.SelectedIndex].Id;
            RunHistoryFile file = store.Load();
            records = new List<RunRecord>(file.Runs);
            int select = records.Count > 0 ? 0 : -1;
            if (keepId != null)
            {
                for (int i = 0; i < records.Count; i++)
                {
                    if (string.Equals(records[i].Id, keepId, StringComparison.Ordinal))
                    {
                        select = i;
                        break;
                    }
                }
            }
            list.SetRecords(records, select);
            LayoutPageForHost();
            if (select >= 0)
            {
                ShowSelected();
                list.SelectFirst();
            }
            else
            {
                details.SetRecord(null);
            }
            statusText = "";
            statusTextIsInfo = false;
            string error = store.LastError;
            if (!string.IsNullOrEmpty(error))
            {
                statusText = UiLanguage.T("历史文件损坏，已隔离并重建：", "History file was corrupt; quarantined: ") + error;
            }
            deleteButton.Enabled = records.Count > 0;
            clearButton.Enabled = records.Count > 0;
            exportButton.Enabled = records.Count > 0;
            UpdateStatusLabel();
        }

        private void UpdateStatusLabel()
        {
            if (!string.IsNullOrEmpty(statusText))
            {
                statusLabel.Text = statusText;
                statusLabel.ForeColor = statusTextIsInfo ? RunHistoryPalette.BlueText : RunHistoryPalette.WarningText;
                return;
            }
            statusLabel.ForeColor = RunHistoryPalette.Muted;
            bool anyPartial = false, anyLegacy = false;
            for (int i = 0; i < records.Count; i++)
            {
                if (records[i] == null) continue;
                if (records[i].Partial) anyPartial = true;
                if (RunHistoryContent.IsLegacyStats(records[i].Requests)) anyLegacy = true;
            }
            string legend = "";
            if (anyPartial) legend += UiLanguage.T(" · * 部分记录", " · * partial record");
            if (anyLegacy) legend += UiLanguage.T(" · † 旧记录：仅自然完成", " · † legacy: natural-complete only");
            statusLabel.Text = records.Count.ToString(CultureInfo.InvariantCulture) + " / " +
                RecordLimit.Runs.Value.ToString(CultureInfo.InvariantCulture) +
                UiLanguage.T(" 条记录", " runs") + legend;
        }

        private void ShowSelected()
        {
            RunRecord run = list.SelectedRecord;
            details.SetRecord(run);
        }

        private void ExportSelected()
        {
            using (var dialog = new SaveFileDialog())
            {
                dialog.Filter = "CSV (*.csv)|*.csv";
                dialog.FileName = "basalt-run-history-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".csv";
                if (dialog.ShowDialog(UiPrompt.TopOwner(this)) != DialogResult.OK) return;
                if (!RunHistoryStore.ExportCsv(dialog.FileName, records))
                {
                    UiPrompt.Show(this, UiLanguage.T("导出失败，请检查目标目录写入权限。", "Export failed; check write permission."),
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void DeleteSelected()
        {
            int index = list.SelectedIndex;
            if (index < 0 || index >= records.Count) return;
            RunRecord run = records[index];
            if (UiPrompt.Show(this, UiLanguage.T("删除这条运行记录？", "Delete this run record?"),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            if (!store.Delete(run.Id))
            {
                UiPrompt.Show(this, UiLanguage.T("删除失败，请检查历史文件写入权限。", "Delete failed; check write permission."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Reload();
        }

        private void ClearAll()
        {
            if (UiPrompt.Show(this, UiLanguage.T("清空全部运行记录？此操作不可撤销。", "Clear all run history? This cannot be undone."),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            if (!store.Clear())
            {
                UiPrompt.Show(this, UiLanguage.T("清空失败，请检查历史文件写入权限。", "Clear failed; check write permission."),
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Reload();
        }
    }
}
