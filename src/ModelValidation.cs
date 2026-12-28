using System;
using System.Collections.Generic;
using System.IO;

namespace BasaltLauncher
{
    internal sealed class ModelValidationResult
    {
        internal bool Usable;
        internal string Title = "模型不可用";
        internal string Cause = "";
        internal string Detail = "";
        internal readonly List<string> Advice = new List<string>();
    }

    /// <summary>
    /// Turns the structured model inspection result into a concise reason and
    /// actionable advice. Startup, model switching and the setup wizard all use
    /// this instead of translating "IsUsable == false" into a generic error.
    /// </summary>
    internal static class ModelValidation
    {
        internal static ModelValidationResult Describe(BasaltModelInfo info, string root,
            string modelPath, string engineVersion = null, EngineChannelSnapshot channel = null)
        {
            var result = new ModelValidationResult();
            string path = info != null && !string.IsNullOrWhiteSpace(info.Path)
                ? info.Path : (modelPath ?? "");
            string fileName = string.IsNullOrWhiteSpace(path) ? "模型文件" : Path.GetFileName(path);
            if (path.Length > 0 &&
                !string.Equals(Path.GetExtension(path), ".basalt", StringComparison.OrdinalIgnoreCase))
            {
                result.Title = "模型格式不符";
                result.Cause = "所选文件不是 Basalt 模型（需要 .basalt 文件）：" + fileName + "。";
                result.Detail = "模型文件=" + fileName + " 问题=NotBasalt";
                result.Advice.Add("选择由 Basalt 导出的 .basalt 文件，确认文件类型正确，不要仅修改扩展名。");
                return result;
            }
            if (info != null && info.Valid)
            {
                bool supported = channel != null && channel.IsCommunity
                    ? BasaltModelInspector.EngineSupportsPack(engineVersion, info, channel)
                    : engineVersion == null || BasaltModelInspector.EngineSupportsPack(engineVersion, info);
                if (!supported)
                {
                    if (channel != null && channel.IsCommunity)
                    {
                        string reasonZh, reasonEn;
                        channel.SupportsPackVersion(info.Version, out reasonZh, out reasonEn);
                        result.Title = UiLanguage.T("当前引擎尚未确认支持该模型格式",
                            "Engine format support not confirmed");
                        string shown = string.IsNullOrWhiteSpace(channel.DisplayVersion)
                            ? channel.LabelZh : channel.LabelZh + " " + channel.DisplayVersion;
                        result.Cause = UiLanguage.T(
                            (reasonZh.Length > 0 ? reasonZh : "当前构建尚未确认支持该模型格式。") +
                            "（" + shown + "）",
                            (reasonEn.Length > 0 ? reasonEn : "This build is not confirmed to support this model format.") +
                            " (" + channel.LabelEn + (string.IsNullOrWhiteSpace(channel.DisplayVersion) ? "" : " " + channel.DisplayVersion) + ")");
                        result.Advice.Add(UiLanguage.T(
                            "社区版本使用独立版本号，不与官方 0.8.0 门槛直接比较；可改用支持该格式的渠道（官方 Basalt 0.8.0+ 或已确认的 Basalt-Ada / Basalt-Ampere），无需重新下载模型。",
                            "Community builds use their own version scheme and are not compared directly to the 0.8.0 threshold; use a channel that supports this format (official Basalt 0.8.0+ or confirmed Basalt-Ada / Basalt-Ampere) without re-downloading the model."));
                        return result;
                    }
                    if (string.IsNullOrWhiteSpace(engineVersion))
                    {
                        result.Title = "无法确认引擎兼容性";
                        result.Cause = "无法确认当前引擎版本是否支持该模型的 BASALTMF v" + info.Version +
                            " 格式；BASALTMF v" + info.Version + " 需要 Basalt 0.8.0 或更高版本。";
                        result.Advice.Add("先在配置向导或更新入口检查 Basalt 引擎版本；确认版本不低于 0.8.0 后再重试。");
                        result.Advice.Add("若引擎低于 0.8.0，请通过“配置向导 → 在线修复”或更新功能升级；无需重新下载模型。");
                    }
                    else
                    {
                        string current = engineVersion.Trim();
                        result.Title = "引擎版本不支持模型格式";
                        result.Cause = "该模型使用 BASALTMF v" + info.Version + " 格式，当前引擎版本（" +
                            current + "）不支持；需要 Basalt 0.8.0 或更高版本。";
                        result.Advice.Add("先通过“配置向导 → 在线修复”或更新功能升级 Basalt 引擎，再启动该模型。");
                        result.Advice.Add("无需重新下载模型；模型文件本身已通过校验。");
                    }
                    return result;
                }
                result.Usable = true;
                return result;
            }

            if (info == null)
            {
                result.Title = "模型不可用";
                result.Cause = string.IsNullOrWhiteSpace(path)
                    ? "没有选择模型文件。"
                    : "无法读取模型信息：" + fileName + "。";
                result.Advice.Add("重新选择 .basalt 模型文件。");
                return result;
            }

            string problemFile = string.IsNullOrWhiteSpace(info.ProblemFile)
                ? fileName : info.ProblemFile;
            result.Detail = "模型文件=" + fileName + " 问题=" + info.Problem +
                (string.IsNullOrWhiteSpace(info.Error) ? "" : " 详情=" + info.Error);
            switch (info.Problem)
            {
                case BasaltModelProblem.PathInvalid:
                    result.Title = "模型路径无效";
                    result.Cause = "模型路径为空或格式不正确。";
                    result.Advice.Add("重新选择模型目录中的 .basalt 文件。");
                    break;
                case BasaltModelProblem.NotFound:
                    result.Title = "模型文件不存在";
                    result.Cause = "模型文件不存在：" + problemFile +
                        "（可能已移动、改名或所在磁盘未连接）。";
                    result.Advice.Add("在模型库重新选择模型，或把文件放回原路径、连接磁盘后重试。");
                    result.Advice.Add("如果只是移动了文件，直接重新选择新路径即可，无需重新下载。");
                    break;
                case BasaltModelProblem.AccessDenied:
                    result.Title = "模型文件无法读取";
                    result.Cause = "没有读取模型文件的权限，或文件正被其它程序占用：" + problemFile + "。";
                    result.Advice.Add("检查文件权限，关闭占用该文件的程序或暂停安全软件扫描后重试。");
                    result.Advice.Add("不要删除或重新下载模型。");
                    break;
                case BasaltModelProblem.ReadFailed:
                    result.Title = "模型文件读取失败";
                    result.Cause = "读取模型文件失败：" + problemFile +
                        "（可能磁盘错误、路径不可访问或文件被占用）。";
                    result.Advice.Add("检查磁盘连接、路径和占用后重试，并在运行日志中查看系统错误详情。");
                    result.Advice.Add("确认文件可正常读取前，不要删除或重新下载模型。");
                    break;
                case BasaltModelProblem.TooSmall:
                    result.Title = "模型文件不完整";
                    result.Cause = "模型文件过小，不是完整的 BASALTMF 模型：" + problemFile + "。";
                    result.Advice.Add("从原来源取得完整模型文件，确认下载或复制没有中断。");
                    break;
                case BasaltModelProblem.NotBasalt:
                    result.Title = "模型格式不符";
                    result.Cause = "所选文件不是 BASALTMF 模型：" + problemFile + "。";
                    result.Advice.Add("选择由 Basalt 导出的 .basalt 文件，确认文件类型正确，不要仅修改扩展名。");
                    break;
                case BasaltModelProblem.SubsequentPart:
                    result.Title = "模型分片选择错误";
                    string main = string.IsNullOrWhiteSpace(info.ExpectedMainFile)
                        ? "同目录的 -01.basalt 主文件" : info.ExpectedMainFile;
                    result.Cause = "选择的是后续分片：" + problemFile + "，不能作为模型主文件。";
                    result.Advice.Add("请改选主文件：" + main + "。");
                    result.Advice.Add("无需重新下载该模型。");
                    break;
                case BasaltModelProblem.MissingPart:
                    result.Title = "模型分片不完整";
                    result.Cause = "模型分片不完整，缺少分片：" + problemFile + "。";
                    result.Advice.Add("从原来源取得同一版本模型的缺失分片，放到主文件同一目录后，从 -01 主文件启动。");
                    string reuse = CatalogReuseAdvice(root, path);
                    if (reuse.Length > 0) result.Advice.Add(reuse);
                    else result.Advice.Add("先核对现有文件与模型库条目是否一致；模型库外手动导入的模型需从原来源补齐，不要用其它模型或版本的分片。");
                    result.Advice.Add("保留已完整的主文件，无需重新下载整个模型。");
                    break;
                case BasaltModelProblem.TruncatedPart:
                    result.Title = "模型分片不完整";
                    result.Cause = "模型分片被截断或不完整：" + problemFile +
                        "（文件长度小于文件头声明的长度）。";
                    result.Advice.Add("从原来源重新取得该分片，确认下载或复制完整后再启动。");
                    result.Advice.Add("其它已完整分片可以保留；不要用不同版本的分片替代。");
                    break;
                case BasaltModelProblem.PartMismatch:
                    result.Title = "模型分片不匹配";
                    result.Cause = "模型分片与主分片不匹配：" + problemFile +
                        "（文件头、pack_id 或段表不一致）。";
                    result.Advice.Add("确认所有分片来自同一个模型和同一版本，只替换不一致的分片。");
                    result.Advice.Add("不要混用不同版本模型的分片；若从模型库获取，先核对同名文件来源，避免覆盖有效文件。");
                    break;
                case BasaltModelProblem.MissingMeta:
                    result.Title = "模型包不完整";
                    result.Cause = "模型缺少必需的 meta 或 gguf 段：" + problemFile + "。";
                    result.Advice.Add("若已有同一模型的完整备份，优先使用备份；否则从原来源取得完整模型文件，不要拼接其它版本的段。");
                    break;
                case BasaltModelProblem.MissingTokenizer:
                    result.Title = "模型缺少分词器";
                    result.Cause = "模型缺少分词器（tokenizer）数据，无法加载：" + problemFile + "。";
                    result.Advice.Add("从原来源取得包含 tokenizer 段的完整模型包；如果是自行转换或导出的模型，请重新导出并保留 tokenizer 数据。");
                    result.Advice.Add("无需更换显卡或重新下载其它模型。");
                    break;
                case BasaltModelProblem.UnsupportedFormat:
                    if (info.Version > 3)
                    {
                        result.Title = "模型格式不受支持";
                        result.Cause = "模型格式 BASALTMF v" + info.Version +
                            " 不受当前控制台或引擎支持：" + problemFile + "。";
                        result.Advice.Add("更新 Basalt 控制台与引擎到支持该格式的版本，或选择受支持的 v2/v3 模型。");
                        result.Advice.Add("不要反复重新下载同一不兼容格式的模型。");
                    }
                    else
                    {
                        result.Title = "模型格式或文件头异常";
                        result.Cause = "模型文件头损坏或格式不受支持（" + info.Error + "）：" + problemFile + "。";
                        result.Advice.Add("核对模型来源和文件完整性；只有当前文件本身损坏时，才从原来源取得完整的该文件。");
                    }
                    break;
                default:
                    result.Title = "模型结构校验失败";
                    string detail = string.IsNullOrWhiteSpace(info.Error) ? "模型结构无效" : info.Error;
                    result.Cause = "模型结构校验失败（" + detail + "）：" + problemFile + "。";
                    result.Advice.Add("优先使用同版本的完整备份或从原来源取得该模型完整文件。");
                    result.Advice.Add("不要通过更换显卡、调整上下文或更换引擎来绕过文件结构错误。");
                    break;
            }
            return result;
        }

        private static string CatalogReuseAdvice(string root, string modelPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(modelPath)) return "";
                string modelsFolder = SetupWizardForm.FindModelsFolder(root, false);
                if (string.IsNullOrWhiteSpace(modelsFolder)) return "";
                string fullPath = Path.GetFullPath(modelPath);
                string directory = Path.GetDirectoryName(fullPath);
                if (!string.Equals(Path.GetFullPath(modelsFolder), directory,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return "";
                }
                string name = Path.GetFileName(fullPath);
                var info = new FileInfo(fullPath);
                foreach (ModelCatalogEntry entry in ModelCatalog.All)
                {
                    if (entry == null || entry.FileCount <= 1 || entry.ExtraParts == null ||
                        !string.Equals(entry.FileName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (info.Exists && info.Length == entry.LengthAt(0))
                    {
                        return "可打开模型库对该模型执行校验/补齐：下载器会先校验并复用已匹配的完整分片，只补下缺失分片。";
                    }
                    return "现有主文件大小与模型库条目不一致，先核对或移出冲突文件后再从模型库获取，避免覆盖有效文件。";
                }
            }
            catch
            {
            }
            return "";
        }
    }
}