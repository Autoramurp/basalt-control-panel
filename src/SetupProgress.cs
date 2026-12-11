using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BasaltLauncher
{
    /// <summary>
    /// The eight environment-configuration steps and their share of the
    /// environment progress bar. The overall wizard progress keeps the same
    /// scale when engine download and installation are part of the same run;
    /// the caller passes the fraction already consumed by those steps.
    /// </summary>
    internal static class SetupSteps
    {
        internal const int Count = 8;

        // Step index (1-based) -> [start, end] percent of environment setup.
        private static readonly double[,] Ranges =
        {
            { 0, 5 }, { 5, 10 }, { 10, 15 }, { 15, 30 },
            { 30, 48 }, { 48, 85 }, { 85, 97 }, { 97, 100 }
        };

        internal static double Start(int step)
        {
            return Ranges[Clamp(step) - 1, 0];
        }

        internal static double End(int step)
        {
            return Ranges[Clamp(step) - 1, 1];
        }

        internal static int Clamp(int step)
        {
            if (step < 1) return 1;
            if (step > Count) return Count;
            return step;
        }

        internal static string Action(int step)
        {
            switch (Clamp(step))
            {
                case 1: return "正在检查安装目录和已有 Python、CUDA 环境";
                case 2: return "正在准备 Microsoft VC++ 运行库";
                case 3: return "正在准备环境安装工具（uv）";
                case 4: return "正在准备 Python 3.13";
                case 5: return "正在安装 Python 依赖";
                case 6: return "正在准备 CUDA 运行库和显卡加速组件";
                case 7: return "正在验证 Python 和 CUDA 环境";
                default: return "正在保存环境状态";
            }
        }

        /// <summary>Short noun used when a step fails.</summary>
        internal static string FailedAction(int step)
        {
            switch (Clamp(step))
            {
                case 1: return "检查环境";
                case 2: return "安装 VC++ 运行库";
                case 3: return "下载环境安装工具";
                case 4: return "配置 Python 3.13";
                case 5: return "安装 Python 依赖";
                case 6: return "下载显卡加速组件（cuBLAS）";
                case 7: return "验证环境";
                default: return "保存环境状态";
            }
        }
    }

    internal sealed class SetupProgressUpdate
    {
        internal int Step;
        internal string Action;
        internal string Component;
        internal long Received = -1;
        internal long Total = -1;
        internal double BytesPerSecond = -1;
        internal double? SubProgress;
        internal string Note;
        internal string Source;
        internal string Waiting;
        internal bool Slow;
        internal bool Paused;
        internal bool Failed;
        internal string FailureText;
    }

    internal sealed class SetupProgressSnapshot
    {
        internal int Step;
        internal int StepCount = SetupSteps.Count;
        internal int Percent;
        internal int? BarPercent;
        internal string Header = "";
        internal string Detail = "";
        internal string Hint = "";
        internal string Previous = "";
        internal bool Failed;
        internal bool Completed;

        internal string AccessibleText
        {
            get
            {
                var text = new StringBuilder(Header);
                if (Detail.Length > 0) text.Append(" · ").Append(Detail);
                if (Hint.Length > 0) text.Append(" · ").Append(Hint);
                return text.ToString();
            }
        }
    }

    internal sealed class SetupProgressTracker
    {
        private readonly object gate = new object();
        private readonly List<string> notes = new List<string>();
        private double overall;
        private int step = 1;
        private string action = SetupSteps.Action(1);
        private string component = "";
        private long received = -1;
        private long total = -1;
        private double speed = -1;
        private double? subProgress;
        private string source = "";
        private string waiting = "";
        private bool slow;
        private bool paused;
        private bool completed;
        private bool failed;
        private bool noteForStep;
        private double offset;
        private double span = 100;
        private string failureText = "";

        /// <summary>
        /// Maps the environment steps into a slice of the whole online setup,
        /// so engine download and installation keep one continuous bar before
        /// the eight environment steps start.
        /// </summary>
        internal void SetRange(double offsetPercent, double spanPercent)
        {
            lock (gate)
            {
                offset = Math.Max(0, Math.Min(99, offsetPercent));
                span = Math.Max(1, Math.Min(100 - offset, spanPercent));
                if (overall < offset) overall = offset;
            }
        }

        private double Map(double value)
        {
            return offset + (span * value / 100.0);
        }

        internal double OverallPercent
        {
            get
            {
                lock (gate)
                {
                    return overall;
                }
            }
        }

        internal SetupProgressSnapshot Apply(SetupProgressUpdate update)
        {
            if (update == null) return Snapshot();
            lock (gate)
            {
                int nextStep = SetupSteps.Clamp(update.Step <= 0 ? step : update.Step);
                if (nextStep > step)
                {
                    if (!noteForStep)
                    {
                        AddNoteLocked("第 " + step + " 步已完成");
                    }
                    ResetStepFieldsLocked();
                    noteForStep = false;
                    step = nextStep;
                }
                if (!string.IsNullOrWhiteSpace(update.Action)) action = update.Action;
                else action = SetupSteps.Action(step);
                component = update.Component ?? "";
                if (update.Received >= 0) received = update.Received;
                if (update.Total >= 0) total = update.Total;
                speed = update.BytesPerSecond;
                subProgress = update.SubProgress;
                source = update.Source ?? "";
                waiting = update.Waiting ?? "";
                slow = update.Slow;
                paused = update.Paused;
                failed = update.Failed;
                failureText = update.FailureText ?? "";
                if (!string.IsNullOrWhiteSpace(update.Note))
                {
                    AddNoteLocked(update.Note);
                    noteForStep = true;
                }
                completed = step >= SetupSteps.Count && update.SubProgress.HasValue &&
                    update.SubProgress.Value >= 1;
                RecalculateLocked();
                return SnapshotLocked();
            }
        }

        internal SetupProgressSnapshot Fail(int atStep, string text)
        {
            lock (gate)
            {
                step = SetupSteps.Clamp(atStep);
                action = SetupSteps.FailedAction(step);
                failed = true;
                failureText = text ?? "";
                waiting = "";
                paused = false;
                slow = false;
                return SnapshotLocked();
            }
        }

        internal SetupProgressSnapshot Complete()
        {
            lock (gate)
            {
                step = SetupSteps.Count;
                action = "Python 和 CUDA 环境已就绪";
                received = total = -1;
                speed = -1;
                subProgress = 1;
                waiting = "";
                slow = false;
                paused = false;
                failed = false;
                completed = true;
                overall = 100;
                AddNoteLocked("环境已就绪");
                return SnapshotLocked();
            }
        }

        internal SetupProgressSnapshot Snapshot()
        {
            lock (gate)
            {
                return SnapshotLocked();
            }
        }

        private void ResetStepFieldsLocked()
        {
            received = -1;
            total = -1;
            speed = -1;
            subProgress = null;
            component = "";
            waiting = "";
            slow = false;
            paused = false;
            failureText = "";
        }

        private void AddNoteLocked(string note)
        {
            if (string.IsNullOrWhiteSpace(note)) return;
            string value = note.Trim();
            for (int i = 0; i < notes.Count; i++)
            {
                if (string.Equals(notes[i], value, StringComparison.Ordinal)) return;
            }
            notes.Add(value);
            while (notes.Count > 2) notes.RemoveAt(0);
        }

        private void RecalculateLocked()
        {
            double start = SetupSteps.Start(step);
            double end = SetupSteps.End(step);
            double fraction = 0;
            if (step >= SetupSteps.Count && completed)
            {
                fraction = 1;
            }
            else if (total > 0 && received >= 0)
            {
                fraction = Math.Max(0, Math.Min(1, received / (double)total));
            }
            else if (received >= 0 && total <= 0)
            {
                // Known bytes without a known total may only advance the
                // current step a little; the real event still drives it.
                fraction = 0.45;
            }
            if (subProgress.HasValue)
            {
                fraction = Math.Max(fraction, Math.Max(0, Math.Min(1, subProgress.Value)));
            }
            double value = start + (end - start) * fraction;
            // The bar must never show 100% before the final write succeeded.
            if (!completed) value = Math.Min(value, 99.4);
            if (value > overall) overall = value;
        }

        private SetupProgressSnapshot SnapshotLocked()
        {
            if (!failed) RecalculateLocked();
            int mapped = (int)Math.Round(Map(completed ? 100 : overall),
                MidpointRounding.AwayFromZero);
            var snapshot = new SetupProgressSnapshot
            {
                Step = step,
                Percent = mapped,
                Failed = failed,
                Completed = completed,
                Hint = slow && !failed && !completed
                    ? "当前下载速度较慢。可换个网络，或开启网络加速工具后重试。"
                    : ""
            };
            snapshot.BarPercent = completed ? (int?)100 : (int?)snapshot.Percent;

            string headerAction = failed
                ? action
                : (string.IsNullOrWhiteSpace(action) ? SetupSteps.Action(step) : action);
            snapshot.Header = (failed ? "失败于第 " : "第 ") + step + " / " + SetupSteps.Count +
                " 步　" + headerAction + "　约 " + snapshot.Percent + "%";

            var detail = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(waiting))
            {
                detail.Append(waiting);
            }
            else if (!string.IsNullOrWhiteSpace(component))
            {
                detail.Append(component);
                if (received >= 0 && total > 0)
                {
                    detail.Append(" 已下载 ").Append(SetupFormat.Bytes(received))
                        .Append(" / ").Append(SetupFormat.Bytes(total));
                }
                else if (received >= 0)
                {
                    detail.Append(" 已下载 ").Append(SetupFormat.Bytes(received));
                }
            }
            else if (received >= 0 && total > 0)
            {
                detail.Append("已下载 ").Append(SetupFormat.Bytes(received)).Append(" / ")
                    .Append(SetupFormat.Bytes(total));
            }
            if (paused)
            {
                AppendPart(detail, "已暂停");
            }
            else if (speed > 0 && received >= 0)
            {
                AppendPart(detail, "近期平均 " + SetupFormat.Speed(speed));
            }
            if (!string.IsNullOrWhiteSpace(source))
            {
                AppendPart(detail, "来源 " + source);
            }
            if (failed && !string.IsNullOrWhiteSpace(failureText))
            {
                AppendPart(detail, failureText);
            }
            snapshot.Detail = detail.ToString();

            var previous = new StringBuilder();
            for (int i = 0; i < notes.Count; i++)
            {
                if (previous.Length > 0) previous.Append(" · ");
                previous.Append(notes[i]);
            }
            snapshot.Previous = previous.ToString();

            if (failed)
            {
                // A failed step keeps the percentage reached at that moment.
                snapshot.BarPercent = (int?)snapshot.Percent;
            }
            return snapshot;
        }

        private static void AppendPart(StringBuilder text, string part)
        {
            if (string.IsNullOrWhiteSpace(part)) return;
            if (text.Length > 0) text.Append(" · ");
            text.Append(part);
        }
    }

    internal static class SetupFormat
    {
        internal static string Bytes(long bytes)
        {
            if (bytes < 0) return "?";
            if (bytes < 1024) return bytes + " B";
            double value = bytes / 1024.0;
            if (value < 1024) return value.ToString(value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " KB";
            value /= 1024.0;
            if (value < 1024) return value.ToString(value < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " MB";
            value /= 1024.0;
            return value.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
        }

        internal static string Speed(double bytesPerSecond)
        {
            if (bytesPerSecond <= 0) return "—";
            return Bytes((long)bytesPerSecond) + "/s";
        }
    }
}
