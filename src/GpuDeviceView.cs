using System;
using System.Collections.Generic;
using System.Globalization;

namespace BasaltLauncher
{
    /// <summary>
    /// The cards the engine can see under the current CUDA_VISIBLE_DEVICES,
    /// in the order CUDA exposes them. The console still shows every card
    /// nvidia-smi reports; this view decides which ones the service may use.
    /// </summary>
    internal sealed class GpuDeviceView
    {
        internal readonly string Raw;
        internal bool Restricted;
        internal bool NoDevices;
        internal bool Invalid;
        internal readonly List<GpuReading> Visible = new List<GpuReading>();
        private readonly Dictionary<int, int> ordinals = new Dictionary<int, int>();

        private GpuDeviceView(string raw)
        {
            Raw = raw ?? "";
        }

        internal static GpuDeviceView FromEnvironment(IList<GpuReading> all)
        {
            return Create(all, Environment.GetEnvironmentVariable("CUDA_VISIBLE_DEVICES"));
        }

        internal static GpuDeviceView Create(IList<GpuReading> all, string raw)
        {
            var view = new GpuDeviceView(raw);
            if (all == null || all.Count == 0)
            {
                return view;
            }
            string text = (raw ?? "").Trim();
            if (text.Length == 0)
            {
                foreach (GpuReading gpu in all)
                {
                    view.AddVisible(gpu, gpu.Index);
                }
                return view;
            }
            view.Restricted = true;
            if (text == "-1" || text.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                text.Equals("void", StringComparison.OrdinalIgnoreCase))
            {
                view.NoDevices = true;
                return view;
            }

            foreach (string rawPart in text.Split(','))
            {
                string part = rawPart.Trim();
                if (part.Length == 0)
                {
                    continue;
                }
                GpuReading found = null;
                int number;
                if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out number) && number >= 0)
                {
                    foreach (GpuReading gpu in all)
                    {
                        if (gpu.Index == number)
                        {
                            found = gpu;
                            break;
                        }
                    }
                }
                else
                {
                    foreach (GpuReading gpu in all)
                    {
                        if (!string.IsNullOrWhiteSpace(gpu.Uuid) &&
                            string.Equals(gpu.Uuid, part, StringComparison.OrdinalIgnoreCase))
                        {
                            found = gpu;
                            break;
                        }
                    }
                }
                if (found == null)
                {
                    view.Invalid = true;
                    continue;
                }
                if (!view.ordinals.ContainsKey(found.Index))
                {
                    view.AddVisible(found, view.Visible.Count);
                }
            }
            if (view.Visible.Count == 0)
            {
                view.NoDevices = true;
            }
            return view;
        }

        private void AddVisible(GpuReading gpu, int ordinal)
        {
            Visible.Add(gpu);
            ordinals[gpu.Index] = ordinal;
        }

        internal bool Contains(GpuReading gpu)
        {
            return gpu != null && ordinals.ContainsKey(gpu.Index);
        }

        internal int OrdinalOf(GpuReading gpu)
        {
            if (gpu == null)
            {
                return -1;
            }
            int value;
            return ordinals.TryGetValue(gpu.Index, out value) ? value : -1;
        }

        internal int OrdinalOf(int physicalIndex)
        {
            int value;
            return ordinals.TryGetValue(physicalIndex, out value) ? value : -1;
        }

        internal string Reason(GpuReading gpu)
        {
            if (gpu == null)
            {
                return "";
            }
            if (!Restricted)
            {
                return "";
            }
            if (NoDevices)
            {
                return UiLanguage.T("当前 CUDA 环境不可见", "not visible in this CUDA environment");
            }
            if (!Contains(gpu))
            {
                return UiLanguage.T("当前 CUDA 环境不可见", "not visible in this CUDA environment");
            }
            return "";
        }
    }
}
