using System;
using System.Text.RegularExpressions;

namespace BasaltLauncher
{
    internal enum DriverRequirementStatus
    {
        Supported,
        BelowMinimum,
        Unverified
    }

    internal sealed class DriverRequirementCheck
    {
        internal DriverRequirementStatus Status = DriverRequirementStatus.Unverified;
        internal int RequiredMajor;
        internal string DetectedVersion = "";
        internal string Summary = "";
    }

    /// <summary>
    /// Pure driver-branch requirements verified from upstream
    /// Basalt docs/platforms.md: Windows x64 uses the R580 branch or newer;
    /// Windows 11 Arm64 with RTX Spark / CUDA 13.5 requires R616 or newer.
    /// An unreadable or unrecognized version is explicitly unverified, never
    /// reported as supported. x64 is not raised to the Arm64 threshold.
    /// </summary>
    internal static class WindowsDriverRequirements
    {
        internal const int X64MinimumMajor = 580;
        internal const int Arm64MinimumMajor = 616;

        internal static DriverRequirementCheck Evaluate(
            WindowsArchitectureKind os, string driverVersion)
        {
            var result = new DriverRequirementCheck
            {
                DetectedVersion = (driverVersion ?? "").Trim()
            };
            string basis;
            if (os == WindowsArchitectureKind.Arm64)
            {
                result.RequiredMajor = Arm64MinimumMajor;
                basis = "Windows ARM64 本地推理要求 NVIDIA R616 分支或更新（RTX Spark / CUDA 13.5）";
            }
            else if (os == WindowsArchitectureKind.X64)
            {
                result.RequiredMajor = X64MinimumMajor;
                basis = "Windows x64 本地推理要求 NVIDIA R580 分支或更新（CUDA 13.0.x）";
            }
            else
            {
                basis = "当前系统没有受支持的 NVIDIA 本地推理驱动要求";
                result.Status = DriverRequirementStatus.Unverified;
                result.Summary = basis + "；驱动版本未验证。";
                return result;
            }

            int major;
            if (!TryParseMajor(result.DetectedVersion, out major))
            {
                result.Status = DriverRequirementStatus.Unverified;
                result.Summary = basis +
                    "；驱动版本未验证（无法读取或无法解析当前版本），不视为已满足。";
                return result;
            }
            if (major < result.RequiredMajor)
            {
                result.Status = DriverRequirementStatus.BelowMinimum;
                result.Summary = basis + "；当前检测到 " + result.DetectedVersion +
                    "，低于要求，请更新驱动后再启动本地推理。";
                return result;
            }
            result.Status = DriverRequirementStatus.Supported;
            result.Summary = basis + "；当前检测到 " + result.DetectedVersion + "，满足要求。";
            return result;
        }

        internal static bool TryParseMajor(string driverVersion, out int major)
        {
            major = 0;
            string value = (driverVersion ?? "").Trim();
            if (value.Length == 0)
            {
                return false;
            }
            int lineEnd = value.IndexOfAny(new[] { '\r', '\n' });
            if (lineEnd >= 0)
            {
                value = value.Substring(0, lineEnd).Trim();
            }
            if (value.StartsWith("R", StringComparison.OrdinalIgnoreCase) ||
                value.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            {
                value = value.Substring(1).Trim();
            }
            Match match = Regex.Match(value, @"^(\d{2,4})(?:\.(\d{1,3}))?$");
            if (!match.Success)
            {
                return false;
            }
            int parsed;
            if (!int.TryParse(match.Groups[1].Value, out parsed) ||
                parsed < 300 || parsed > 9999)
            {
                return false;
            }
            major = parsed;
            return true;
        }
    }
}