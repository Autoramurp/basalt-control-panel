using System;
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
            string target = model.FullPath(folder);

            // Download the exact snapshot shown to the user, including its digest.
            if (File.Exists(target))
            {
                bool usable = BasaltModelValidator.IsUsable(target);
                if (usable && new FileInfo(target).Length == model.Length &&
                    RuntimeEnvironment.Hash(target) == model.Digest)
                {
                    model.UpdateAvailable = false;
                    return target;
                }
                if (!replaceExisting)
                    throw new IOException("同名文件与目标模型不一致，请先将它移出 models 目录。");
            }

            string downloadBase = model.DownloadPath(folder);
            string partial = downloadBase + ".part";
            long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (offset > 0 && offset < model.Length)
                offset = FileDownloader.PreparePartial(partial, partial + ".meta", model.Digest, model.Length, false);
            bool verifiedDownload = false;
            string completed = File.Exists(downloadBase) ? downloadBase : partial;
            if (File.Exists(completed) && completed == downloadBase) offset = model.Length;
            if (offset > model.Length)
            {
                throw new InvalidDataException("临时下载文件过大，请删除 " + partial);
            }
            progress.Report(new ModelDownloadProgress
            {
                Received = offset,
                Total = model.Length
            });
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)));
                if (drive.AvailableFreeSpace < model.Length - offset)
                    throw new IOException("目标磁盘空间不足。完整模型需要约 " + model.SizeText + "。");
            }
            catch (IOException)
            {
                throw;
            }
            catch
            {
            }

            var endpoints = DownloadMirrors.Model(model);
            string operationId = DiagnosticsLog.BeginOperation(DiagnosticsArea.Model, "下载模型",
                model.FileName + " · " + DownloadMirrors.Describe(endpoints));
            try
            {
                if (offset < model.Length)
                {
                    var monitor = new DownloadSpeedMonitor();
                    monitor.Reset(offset);
                    Action<DownloadTick> tick = delegate(DownloadTick sample)
                    {
                        monitor.SourceName = sample.SourceName;
                        monitor.Report(sample.Received);
                        DownloadSlowState slow = monitor.Evaluate(true, sample.Received >= 0);
                        long total = sample.Total > 0 ? sample.Total : model.Length;
                        double speed = monitor.BytesPerSecond;
                        progress.Report(new ModelDownloadProgress
                        {
                            Received = sample.Received,
                            Total = total,
                            BytesPerSecond = speed,
                            RemainingSeconds = speed > 0
                                ? (total - sample.Received) / speed
                                : -1,
                            Slow = slow == DownloadSlowState.Slow,
                            Source = sample.SourceName
                        });
                    };

                    DownloadOutcome outcome = FileDownloader.Download(endpoints, downloadBase,
                        model.Digest, model.Length, cancel, tick);
                    completed = outcome.Path;
                    verifiedDownload = true;
                    if (!string.Equals(outcome.SourceName, endpoints[0].Name,
                            StringComparison.Ordinal))
                    {
                        progress.Report(new ModelDownloadProgress
                        {
                            Received = model.Length,
                            Total = model.Length,
                            Source = outcome.SourceName,
                            SwitchedReason = outcome.SwitchedReason
                        });
                    }
                }

                cancel.ThrowIfCancellationRequested();
                progress.Report(new ModelDownloadProgress
                {
                    Received = model.Length,
                    Total = model.Length,
                    Verifying = true
                });
                if (!verifiedDownload && (new FileInfo(completed).Length != model.Length ||
                    RuntimeEnvironment.Hash(completed) != model.Digest))
                {
                    try { File.Delete(completed); }
                    catch { }
                    throw new InvalidDataException("模型校验失败，请重新下载。");
                }
                cancel.ThrowIfCancellationRequested();
                if (!BasaltModelInspector.Inspect(completed).Valid)
                {
                    try { File.Delete(completed); } catch (IOException) { }
                    throw new InvalidDataException("下载文件未通过 Basalt 模型结构检查，未替换原文件。");
                }
                cancel.ThrowIfCancellationRequested();
                if (File.Exists(target))
                {
                    if (!replaceExisting) throw new IOException("目标模型已存在。");
                    File.Replace(completed, target, target + ".previous-" + Guid.NewGuid().ToString("N"));
                }
                else File.Move(completed, target);
                try { File.Delete(partial + ".meta"); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                model.UpdateAvailable = false;
                DiagnosticsLog.EndOperation(operationId, true,
                    "模型下载完成：" + model.FileName);
                return target;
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
                string path = model.DownloadPath(folder);
                foreach (string suffix in new[] { ".part", ".part.meta", "" })
                    File.Delete(path + suffix);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
