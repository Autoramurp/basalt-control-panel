using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Text;

namespace BasaltLauncher
{
    // Keep a bounded record per start. Never dump the environment, full config or request bodies.
    internal sealed class ServiceDiagnostics
    {
        internal readonly string Id = "run-" + Guid.NewGuid().ToString("N").Substring(0, 12);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly StringBuilder history = new StringBuilder();
        private string lastState = "";
        private string lastGpu = "";
        private readonly SortedDictionary<int, double> gpuPeaks = new SortedDictionary<int, double>();
        private long minRam = long.MaxValue, minCommit = long.MaxValue;
        private int samples;
        private bool ready;

        internal static string Bounded(string value, int limit)
        {
            string text = DiagnosticsLog.Redact(value ?? "");
            if (text.Length <= limit) return text;
            int head = limit / 3;
            return text.Substring(0, head) + "\n... 已省略 " + (text.Length - limit) +
                " 个字符 ...\n" + text.Substring(text.Length - limit + head);
        }

        // Event 1000 can be the only surviving evidence of a native process crash.
        // Only read named fields from Basalt events. Time proximity is not proof of causation.
        internal static Dictionary<DateTime, string> CrashEvidence(List<DateTime> failures)
        {
            var results = new Dictionary<DateTime, string>();
            if (failures.Count == 0) return results;
            try
            {
                const string query = "*[System[Provider[@Name='Application Error'] and EventID=1000] and " +
                    "EventData[Data[@Name='AppName']='basalt.exe' or Data[@Name='AppName']='Basalt控制台.exe']]";
                var filter = new EventLogQuery("Application", PathType.LogName, query) { ReverseDirection = true };
                using (var fields = new EventLogPropertySelector(new[] {
                    "Event/EventData/Data[@Name='AppName']", "Event/EventData/Data[@Name='AppVersion']",
                    "Event/EventData/Data[@Name='ModuleName']", "Event/EventData/Data[@Name='ExceptionCode']",
                    "Event/EventData/Data[@Name='FaultingOffset']" }))
                using (var reader = new EventLogReader(filter))
                {
                    for (int i = 0; i < 128; i++)
                    {
                        using (var record = reader.ReadEvent(TimeSpan.FromMilliseconds(300)) as EventLogRecord)
                        {
                            if (record == null) break;
                            if (!record.TimeCreated.HasValue) continue;
                            DateTime when = record.TimeCreated.Value.ToLocalTime();
                            DateTime nearest = DateTime.MinValue;
                            double distance = 61;
                            foreach (DateTime failure in failures)
                            {
                                double delta = Math.Abs((failure - when).TotalSeconds);
                                if (delta <= 60 && delta < distance) { nearest = failure; distance = delta; }
                            }
                            if (nearest == DateTime.MinValue || results.ContainsKey(nearest)) continue;
                            var v = record.GetPropertyValues(fields);
                            results[nearest] = "附近的 Windows Application Error 1000（仅按时间关联） " +
                                when.ToString("yyyy-MM-dd HH:mm:ss") + " app=" + v[0] + " version=" + v[1] +
                                " module=" + Path.GetFileName(Convert.ToString(v[2])) + " exception=" + v[3] +
                                " offset=" + v[4];
                        }
                    }
                }
                foreach (var time in failures)
                    if (!results.ContainsKey(time)) results[time] = "未匹配到附近的 Basalt 应用程序崩溃事件（±60 秒）";
            }
            catch (Exception ex)
            {
                foreach (var time in failures)
                    if (!results.ContainsKey(time)) results[time] = "Windows 事件查询不可用：" + ex.GetType().Name;
            }
            return results;
        }

        internal void Begin(string root, string version, BasaltModelInfo model, string preset,
            List<GpuReading> cards)
        {
            try
            {
                string engine = RuntimeLayout.Engine(root);
                string python = RuntimeEnvironment.Python(root);
                var text = new StringBuilder();
                text.AppendLine("控制台=" + LauncherUpdateChecker.CurrentVersion + " Basalt=" +
                    (string.IsNullOrWhiteSpace(version) ? "未知" : version) + " OS=" + Environment.OSVersion.Version +
                    " 进程=" + IntPtr.Size * 8 + "位 CPU逻辑核=" + Environment.ProcessorCount);
                text.AppendLine("引擎=" + engine + " Python=" + (python ?? "未找到") +
                    " requirements=" + File.Exists(RuntimeEnvironment.RequirementsPath(root)));
                if (model != null)
                    text.AppendLine("模型=" + Path.GetFileName(model.Path) + " bytes=" + model.Length +
                        " arch=" + model.Architecture + " experts=" + model.ExpertFormat +
                        " valid=" + model.Valid + " nativeCtx=" + model.ContextLength +
                        " metadataTruncated=" + model.MetadataTruncated + " drafter=" + model.HasDrafter);
                Sample(cards);
                text.AppendLine(lastGpu);
                Step("启动环境", "档位 " + preset, text.ToString());
            }
            catch (Exception e) { Step("启动环境", "部分信息不可用", e.Message); }
        }

        internal void Sample(List<GpuReading> cards)
        {
            try
            {
                long ram, commit;
                string memory = SystemMemory.Snapshot(out ram, out commit);
                if (ram >= 0)
                {
                    samples++;
                    minRam = Math.Min(minRam, ram);
                    minCommit = Math.Min(minCommit, commit);
                }
                if (cards != null && cards.Count > 0)
                {
                    var text = new StringBuilder("+" + clock.ElapsedMilliseconds + "ms");
                    foreach (var gpu in cards)
                    {
                        double peak;
                        if (gpu.MemoryUsedMib >= 0 && (!gpuPeaks.TryGetValue(gpu.Index, out peak) || gpu.MemoryUsedMib > peak))
                        {
                            gpuPeaks[gpu.Index] = gpu.MemoryUsedMib;
                        }
                        text.AppendFormat(CultureInfo.InvariantCulture,
                            " GPU{0} {1} VRAM={2:F0}/{3:F0} MiB util={4:F0}% temp={5:F0}C",
                            gpu.Index, gpu.Name, gpu.MemoryUsedMib, gpu.MemoryTotalMib, gpu.Utilization, gpu.Temperature);
                    }
                    lastGpu = text.ToString();
                }
                lastMemory = memory;
            }
            catch { }
        }

        private string lastMemory = "";
        internal void State(string status, string live, long context, long used, long queued, long completed,
            List<GpuReading> cards)
        {
            Sample(cards);
            lastState = "+" + clock.ElapsedMilliseconds + "ms status=" + status + " live=" + live +
                " context=" + used + "/" + context + " queued=" + queued + " completed=" + completed;
        }

        internal void Step(string stage, string message, string detail)
        {
            try
            {
                Sample(null);
                if (stage == "服务就绪") ready = true;
                string line = "+" + clock.ElapsedMilliseconds + "ms " + stage + " " + message +
                    "\n" + lastMemory + "\n" + Bounded(detail, 7000);
                if (history.Length < 24000) history.AppendLine(line);
                DiagnosticsLog.Record(new DiagnosticsEntry { Level = "INFO", Area = DiagnosticsArea.Service,
                    Operation = "启动服务", OperationId = Id, Stage = stage, Message = message, Detail = line });
            }
            catch { }
        }

        internal string Snapshot()
        {
            Sample(null);
            var peaks = new StringBuilder();
            foreach (var peak in gpuPeaks)
                peaks.AppendFormat(CultureInfo.InvariantCulture, " GPU{0} 已采样显存峰值={1:F0} MiB", peak.Key, peak.Value);
            return "---- 本次启动与最近状态 ----\n" + history +
                "+" + clock.ElapsedMilliseconds + "ms 已就绪=" + ready + " " + lastMemory +
                (samples == 0 ? "" : "\n采样数=" + samples + " 最低可用物理内存=" + minRam +
                    " MiB 最低提交余量=" + minCommit + " MiB") +
                "\n最近显卡采样 " + lastGpu + peaks + "\n最近服务状态 " + lastState;
        }
    }
}
