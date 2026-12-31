using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace BasaltLauncher
{
    internal sealed class ModelDownloadProgress
    {
        internal long Received;
        internal long Total;
        internal double BytesPerSecond;
        internal double RemainingSeconds = -1;
        internal bool Verifying;
        internal bool Slow;
        internal string Source = "";
        internal string SwitchedReason = "";

        internal int Percent
        {
            get
            {
                return (int)Math.Max(0, Math.Min(100, PercentExact));
            }
        }

        internal double PercentExact
        {
            get
            {
                if (Total <= 0) return 0;
                return Math.Max(0, Math.Min(100, Received * 100.0 / Total));
            }
        }
    }

    internal static class ModelDownload
    {
        internal static string Fetch(string folder, CancellationToken cancel,
            IProgress<ModelDownloadProgress> progress)
        {
            return Fetch(ModelCatalog.Find("qwen4-35b-a3b"), folder, cancel, progress, false);
        }

        internal static string Fetch(
            ModelCatalogEntry model, string folder, CancellationToken cancel,
            IProgress<ModelDownloadProgress> progress, bool replaceExisting)
        {
            if (model == null) throw new ArgumentNullException("model");
            cancel.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            string primaryTarget = model.FullPath(folder);
            int fileCount = model.FileCount;
            string[] targets = new string[fileCount];
            long[] lengths = new long[fileCount];
            string[] digests = new string[fileCount];
            for (int i = 0; i < fileCount; i++)
            {
                targets[i] = model.FullPath(folder, model.FileNameAt(i));
                lengths[i] = model.LengthAt(i);
                digests[i] = model.DigestAt(i);
            }

            bool[] targetReady = new bool[fileCount];
            bool anyTargetInvalid = false;
            for (int i = 0; i < fileCount; i++)
            {
                if (!File.Exists(targets[i])) continue;
                targetReady[i] = VerifyExact(targets[i], lengths[i], digests[i]);
                if (!targetReady[i]) anyTargetInvalid = true;
            }
            bool allTargetsExact = true;
            for (int i = 0; i < fileCount; i++)
                if (!targetReady[i]) allTargetsExact = false;
            if (allTargetsExact)
            {
                if (BasaltModelValidator.IsUsable(primaryTarget))
                {
                    model.UpdateAvailable = false;
                    return primaryTarget;
                }
                if (!replaceExisting)
                    throw new IOException("同名文件与目标模型不一致，请先将它移出 models 目录。");
                anyTargetInvalid = true;
            }
            if (anyTargetInvalid && !replaceExisting)
                throw new IOException("同名文件与目标模型不一致，请先把它移出 models 目录。");

            bool[] stagedReady = new bool[fileCount];
            for (int i = 0; i < fileCount; i++)
            {
                if (targetReady[i]) continue;
                string staged = model.DownloadPath(folder, i);
                if (!File.Exists(staged)) continue;
                if (VerifyExact(staged, lengths[i], digests[i]))
                {
                    stagedReady[i] = true;
                }
                else
                {
                    QuarantineFile(staged);
                }
            }

            // Space is estimated from bytes still missing after reused targets
            // and already verified staging files.
            long missingBytes = 0;
            for (int i = 0; i < fileCount; i++)
            {
                if (targetReady[i] || stagedReady[i]) continue;
                string partial = model.DownloadPath(folder, i) + ".part";
                long offset = 0;
                if (File.Exists(partial))
                {
                    offset = FileDownloader.PreparePartial(partial, partial + ".meta",
                        digests[i], lengths[i], false);
                    if (offset < 0 || offset > lengths[i]) offset = 0;
                }
                missingBytes += Math.Max(0, lengths[i] - offset);
            }
            if (missingBytes > 0)
            {
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)));
                    if (drive.AvailableFreeSpace < missingBytes)
                        throw new IOException("目标磁盘空间不足。仍需约 " +
                            ModelCatalog.FormatSize(missingBytes) + "，完整模型共约 " +
                            model.SizeText + "。");
                }
                catch (IOException)
                {
                    throw;
                }
                catch
                {
                }
            }

            var endpoints = DownloadMirrors.Model(model);
            string operationId = DiagnosticsLog.BeginOperation(DiagnosticsArea.Model, "下载模型",
                model.FileName + " · " + DownloadMirrors.Describe(endpoints));
            try
            {
                for (int i = 0; i < fileCount; i++)
                {
                    if (targetReady[i] || stagedReady[i]) continue;
                    cancel.ThrowIfCancellationRequested();
                    long baseOffset = 0;
                    for (int before = 0; before < i; before++) baseOffset += lengths[before];
                    string staged = model.DownloadPath(folder, i);
                    string partial = staged + ".part";
                    long offset = File.Exists(partial)
                        ? FileDownloader.PreparePartial(partial, partial + ".meta",
                            digests[i], lengths[i], false)
                        : 0;
                    if (offset > lengths[i]) offset = 0;
                    if (progress != null) progress.Report(new ModelDownloadProgress
                    {
                        Received = baseOffset + offset,
                        Total = model.Length
                    });

                    var partEndpoints = DownloadMirrors.Model(model, model.FileNameAt(i));
                    var monitor = new DownloadSpeedMonitor();
                    monitor.Reset(baseOffset + offset);
                    string switchedReason = "";
                    Action<DownloadTick> tick = delegate(DownloadTick sample)
                    {
                        long absoluteReceived = baseOffset + sample.Received;
                        monitor.SourceName = sample.SourceName;
                        monitor.Report(absoluteReceived);
                        DownloadSlowState slow = monitor.Evaluate(true, sample.Received >= 0);
                        double speed = monitor.BytesPerSecond;
                        if (progress != null) progress.Report(new ModelDownloadProgress
                        {
                            Received = absoluteReceived,
                            Total = model.Length,
                            BytesPerSecond = speed,
                            RemainingSeconds = speed > 0
                                ? (model.Length - absoluteReceived) / speed
                                : -1,
                            Slow = slow == DownloadSlowState.Slow,
                            Source = sample.SourceName,
                            SwitchedReason = switchedReason
                        });
                    };

                    DownloadOutcome outcome = FileDownloader.Download(partEndpoints, staged,
                        digests[i], lengths[i], cancel, tick);
                    switchedReason = string.Equals(outcome.SourceName, partEndpoints[0].Name,
                        StringComparison.Ordinal) ? "" : (outcome.SwitchedReason ?? "");
                    if (switchedReason.Length > 0 && progress != null)
                    {
                        progress.Report(new ModelDownloadProgress
                        {
                            Received = baseOffset + lengths[i],
                            Total = model.Length,
                            Source = outcome.SourceName,
                            SwitchedReason = switchedReason
                        });
                    }
                    if (!VerifyExact(outcome.Path, lengths[i], digests[i]))
                        throw new InvalidDataException("分片校验失败：" + model.FileNameAt(i));
                    stagedReady[i] = true;
                }

                cancel.ThrowIfCancellationRequested();
                if (progress != null) progress.Report(new ModelDownloadProgress
                {
                    Received = model.Length,
                    Total = model.Length,
                    Verifying = true
                });

                if (fileCount == 1 && !targetReady[0])
                {
                    string staged = model.DownloadPath(folder, 0);
                    if (!BasaltModelInspector.InspectFresh(staged).Valid)
                    {
                        try { File.Delete(staged); } catch (IOException) { }
                        throw new InvalidDataException("下载文件未通过 Basalt 模型结构检查，未替换原文件。");
                    }
                }

                cancel.ThrowIfCancellationRequested();
                var moved = new List<string>();
                var backups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    for (int i = 0; i < fileCount; i++)
                    {
                        if (targetReady[i]) continue;
                        string staged = model.DownloadPath(folder, i);
                        string target = targets[i];
                        if (File.Exists(target))
                        {
                            if (!replaceExisting) throw new IOException("目标模型已存在。");
                            string backup = target + ".previous-" + Guid.NewGuid().ToString("N");
                            File.Replace(staged, target, backup);
                            backups[target] = backup;
                        }
                        else
                        {
                            File.Move(staged, target);
                            moved.Add(target);
                        }
                    }
                    BasaltModelInfo installed = BasaltModelInspector.InspectFresh(primaryTarget);
                    if (!installed.Valid || installed.PartCount != fileCount)
                        throw new InvalidDataException("下载文件未通过 Basalt 模型结构检查，未替换原文件。");
                }
                catch
                {
                    // Roll back only files this operation created or replaced.
                    for (int i = moved.Count - 1; i >= 0; i--)
                    {
                        try { if (File.Exists(moved[i])) File.Delete(moved[i]); }
                        catch { }
                    }
                    foreach (var pair in backups)
                    {
                        try
                        {
                            if (File.Exists(pair.Value))
                            {
                                if (File.Exists(pair.Key)) File.Delete(pair.Key);
                                File.Move(pair.Value, pair.Key);
                            }
                        }
                        catch { }
                    }
                    throw;
                }

                for (int i = 0; i < fileCount; i++)
                {
                    try { File.Delete(model.DownloadPath(folder, i) + ".part.meta"); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                model.UpdateAvailable = false;
                DiagnosticsLog.EndOperation(operationId, true,
                    "模型下载完成：" + model.FileName);
                return primaryTarget;
            }
            catch (OperationCanceledException)
            {
                DiagnosticsLog.EndOperation(operationId, false, "模型下载已取消：" + model.FileName);
                throw;
            }
            catch (Exception ex)
            {
                var failed = ex as DownloadFailedException;
                DiagnosticsLog.Error(DiagnosticsArea.Model, "下载模型", model.FileName,
                    ex.Message, ex,
                    failed != null ? failed.Domain : "",
                    failed != null ? failed.HttpStatus.ToString() : "",
                    failed != null ? string.Join(Environment.NewLine, failed.Attempts.ToArray()) : "",
                    operationId);
                DiagnosticsLog.EndOperation(operationId, false, "模型下载失败：" + model.FileName);
                throw;
            }
        }

        private static bool VerifyExact(string path, long length, string digest)
        {
            try
            {
                if (!File.Exists(path)) return false;
                if (new FileInfo(path).Length != length) return false;
                return string.Equals(RuntimeEnvironment.Hash(path), digest,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static void QuarantineFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                string rejected = path + ".rejected-" + Guid.NewGuid().ToString("N");
                File.Move(path, rejected);
            }
            catch
            {
                try { File.Delete(path); } catch { }
            }
        }

        internal static bool LooksLikeNetworkFailure(Exception error)
        {
            for (Exception current = error; current != null; current = current.InnerException)
            {
                var web = current as WebException;
                if (web != null)
                {
                    if (web.Status == WebExceptionStatus.ProtocolError)
                    {
                        var response = web.Response as HttpWebResponse;
                        if (response != null && (int)response.StatusCode < 500)
                        {
                            return false;
                        }
                    }
                    return true;
                }
                if (current is SocketException ||
                    current is EndOfStreamException ||
                    current is TimeoutException ||
                    current is OperationCanceledException)
                {
                    return true;
                }
            }
            return false;
        }

        internal static bool DiscardPartial(ModelCatalogEntry model, string folder)
        {
            if (model == null || string.IsNullOrWhiteSpace(folder)) return false;
            try
            {
                for (int i = 0; i < model.FileCount; i++)
                {
                    string path = model.DownloadPath(folder, i);
                    foreach (string suffix in new[] { ".part", ".part.meta", "" })
                        File.Delete(path + suffix);
                    string directory = Path.GetDirectoryName(path);
                    string pattern = Path.GetFileName(path) + ".part.rejected-*";
                    if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                    {
                        foreach (string rejected in Directory.GetFiles(directory, pattern))
                            File.Delete(rejected);
                    }
                }
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        internal static List<ModelBackupRecord> FindVerifiedBackups(ModelCatalogEntry model, string folder)
        {
            var found = new List<ModelBackupRecord>();
            if (model == null || string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return found;
            try
            {
                string prefix = model.FileName + ".previous-";
                string[] primaryCandidates = Directory.GetFiles(folder, prefix + "*");
                foreach (string primaryBackup in primaryCandidates)
                {
                    string name = Path.GetFileName(primaryBackup);
                    if (string.IsNullOrEmpty(name) || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string suffix = name.Substring(prefix.Length);
                    if (suffix.Length == 0) continue;

                    var partPaths = new string[model.FileCount];
                    long totalBytes = 0;
                    bool allPresent = true;
                    for (int i = 0; i < model.FileCount; i++)
                    {
                        string candidate = Path.Combine(folder, model.FileNameAt(i) + ".previous-" + suffix);
                        if (!File.Exists(candidate))
                        {
                            allPresent = false;
                            break;
                        }
                        partPaths[i] = candidate;
                        totalBytes += new FileInfo(candidate).Length;
                    }
                    if (!allPresent) continue;

                    // Validate container header/sections before ever offering rollback.
                    // For split packs, temporarily verify primary header + matching file sizes.
                    BasaltModelInfo inspected = model.FileCount == 1
                        ? BasaltModelInspector.InspectFile(primaryBackup, false)
                        : InspectBackupPrimaryHeader(primaryBackup, model.FileCount);
                    if (inspected == null || !inspected.Valid || inspected.PartCount != model.FileCount)
                        continue;

                    found.Add(new ModelBackupRecord
                    {
                        Suffix = suffix,
                        CreatedUtc = File.GetLastWriteTimeUtc(primaryBackup),
                        TotalBytes = totalBytes,
                        PartPaths = partPaths,
                        InspectInfo = inspected
                    });
                }
                found.Sort(delegate(ModelBackupRecord a, ModelBackupRecord b)
                {
                    return b.CreatedUtc.CompareTo(a.CreatedUtc);
                });
            }
            catch
            {
            }
            return found;
        }

        private static BasaltModelInfo InspectBackupPrimaryHeader(string path, int expectedParts)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (fs.Length < 64) return null;
                    byte[] hdr = new byte[64];
                    if (fs.Read(hdr, 0, 64) < 64) return null;
                    if (System.Text.Encoding.ASCII.GetString(hdr, 0, 8) != "BASALTMF") return null;
                    int ver = BitConverter.ToInt32(hdr, 8);
                    if (ver != 3) return null;
                    int partNumber = hdr[24];
                    int extraParts = hdr[25];
                    if (partNumber != 0 || extraParts + 1 != expectedParts) return null;
                    return new BasaltModelInfo
                    {
                        Path = path,
                        Valid = true,
                        Version = ver,
                        PartCount = expectedParts,
                        Length = fs.Length
                    };
                }
            }
            catch
            {
                return null;
            }
        }

        internal static bool RestoreBackup(ModelCatalogEntry model, string folder,
            ModelBackupRecord backup, out string error)
        {
            error = "";
            if (model == null || backup == null || string.IsNullOrWhiteSpace(folder))
            {
                error = "回退参数无效。";
                return false;
            }
            if (backup.PartPaths == null || backup.PartPaths.Length != model.FileCount)
            {
                error = "备份分片数量不完整，已拒绝恢复。";
                return false;
            }
            for (int i = 0; i < model.FileCount; i++)
            {
                if (!File.Exists(backup.PartPaths[i]))
                {
                    error = "备份文件已缺失：" + Path.GetFileName(backup.PartPaths[i]);
                    return false;
                }
            }
            if (model.FileCount == 1)
            {
                BasaltModelInfo check = BasaltModelInspector.InspectFile(backup.PartPaths[0], false);
                if (check == null || !check.Valid)
                {
                    error = "备份文件未通过结构校验，已拒绝恢复。";
                    return false;
                }
            }
            else
            {
                BasaltModelInfo check = InspectBackupPrimaryHeader(backup.PartPaths[0], model.FileCount);
                if (check == null || !check.Valid)
                {
                    error = "备份主分片未通过校验，已拒绝恢复。";
                    return false;
                }
            }

            string safetySuffix = Guid.NewGuid().ToString("N");
            var displaced = new List<KeyValuePair<string, string>>();
            var restored = new List<KeyValuePair<string, string>>();
            try
            {
                for (int i = 0; i < model.FileCount; i++)
                {
                    string target = model.FullPath(folder, model.FileNameAt(i));
                    string safetyPath = target + ".previous-before-restore-" + safetySuffix;
                    if (File.Exists(target))
                    {
                        File.Move(target, safetyPath);
                        displaced.Add(new KeyValuePair<string, string>(target, safetyPath));
                    }
                    File.Move(backup.PartPaths[i], target);
                    restored.Add(new KeyValuePair<string, string>(target, backup.PartPaths[i]));
                }

                string primary = model.FullPath(folder);
                BasaltModelInfo verified = BasaltModelInspector.InspectFile(primary, false);
                if (verified == null || !verified.Valid || verified.PartCount != model.FileCount)
                {
                    throw new InvalidDataException("恢复后的模型未通过结构校验。");
                }
                BasaltModelInspector.InvalidateCache(primary);
                return true;
            }
            catch (Exception ex)
            {
                // Roll back cleanly so the currently usable model is never destroyed.
                for (int i = restored.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        if (File.Exists(restored[i].Key))
                            File.Move(restored[i].Key, restored[i].Value);
                    }
                    catch { }
                }
                for (int i = displaced.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        if (File.Exists(displaced[i].Value) && !File.Exists(displaced[i].Key))
                            File.Move(displaced[i].Value, displaced[i].Key);
                    }
                    catch { }
                }
                error = ex.Message;
                return false;
            }
        }
    }

    internal sealed class ModelBackupRecord
    {
        internal string Suffix = "";
        internal DateTime CreatedUtc;
        internal long TotalBytes;
        internal string[] PartPaths = new string[0];
        internal BasaltModelInfo InspectInfo;
    }
}
