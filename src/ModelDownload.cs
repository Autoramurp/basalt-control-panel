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
            Directory.CreateDirectory(folder);
            string target = model.FullPath(folder);

            try
            {
                ModelCatalog.RefreshLatest(model);
            }
            catch
            {
                // Keep the pinned revision when the hub is unreachable. The
                // download itself will still validate against the pinned digest.
            }

            if (File.Exists(target))
            {
                bool usable = BasaltModelValidator.IsUsable(target);
                bool complete = usable && new FileInfo(target).Length == model.Length;
                if (complete) return target;
                if (!replaceExisting)
                {
                    throw new IOException("同名文件未通过模型检查或大小不完整，请先将它移出 models 目录。");
                }
                // Keep the old snapshot as a backup, but only if the disk can
                // hold the new model at the same time.
                EnsureFreeSpace(folder, model.Length);
                string backup = target + ".previous-" +
                    DateTime.Now.ToString("yyyyMMdd-HHmmss");
                try
                {
                    File.Move(target, backup);
                }
                catch (IOException)
                {
                    throw new IOException("无法备份旧模型，请关闭占用该文件的其他程序后重试。");
                }
            }

            string partial = target + "." + model.Revision + ".part";
            long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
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

            if (offset < model.Length)
            {
                string url = "https://huggingface.co/" + model.Repository +
                    "/resolve/" + model.Revision + "/" + model.FileName;
                var request = (HttpWebRequest)WebRequest.Create(url);
                request.UserAgent = "Basalt-Control-Panel/3.1";
                request.Timeout = 30000;
                request.ReadWriteTimeout = 60000;
                if (offset > 0) request.AddRange(offset);
                using (cancel.Register(request.Abort))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode == HttpStatusCode.PartialContent)
                    {
                        long start, end, total;
                        string range = response.Headers["Content-Range"] ?? "";
                        if (!TryParseContentRange(range, out start, out end, out total) ||
                            start != offset || total != model.Length || end != model.Length - 1)
                            throw new InvalidDataException("模型服务器返回了不一致的续传位置。");
                    }
                    else offset = 0;
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.Read))
                    {
                        var buffer = new byte[1024 * 1024];
                        long received = offset;
                        long speedSampleBytes = offset;
                        long speedSampleMs = 0;
                        double speed = 0;
                        int last = -1, read;
                        var clock = Stopwatch.StartNew();
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            received += read;
                            if (received > model.Length) throw new InvalidDataException("下载长度超过模型清单。");
                            output.Write(buffer, 0, read);

                            long nowMs = clock.ElapsedMilliseconds;
                            int percent = (int)(received * 100 / model.Length);
                            if (percent != last || nowMs - speedSampleMs >= 500)
                            {
                                double seconds = (nowMs - speedSampleMs) / 1000.0;
                                if (seconds > 0.05)
                                {
                                    double sample = (received - speedSampleBytes) / seconds;
                                    speed = speed <= 0 ? sample : speed * 0.7 + sample * 0.3;
                                    speedSampleBytes = received;
                                    speedSampleMs = nowMs;
                                }
                                progress.Report(new ModelDownloadProgress
                                {
                                    Received = received,
                                    Total = model.Length,
                                    BytesPerSecond = speed,
                                    RemainingSeconds = speed > 0
                                        ? (model.Length - received) / speed
                                        : -1
                                });
                                last = percent;
                            }
                        }
                        if (received != model.Length) throw new EndOfStreamException("下载中断，可以继续下载。");
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();
            progress.Report(new ModelDownloadProgress
            {
                Received = model.Length,
                Total = model.Length,
                Verifying = true
            });
            if (RuntimeEnvironment.Hash(partial) != model.Digest)
            {
                File.Delete(partial);
                throw new InvalidDataException("模型校验失败，请重新下载。");
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(partial, target);
            model.UpdateAvailable = false;
            return target;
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

        internal static void DiscardPartial(ModelCatalogEntry model, string folder)
        {
            if (model == null || string.IsNullOrWhiteSpace(folder)) return;
            try
            {
                if (!Directory.Exists(folder)) return;
                string pattern = Path.GetFileName(model.FullPath(folder)) + ".*.part";
                foreach (string file in Directory.GetFiles(folder, pattern))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        private static void EnsureFreeSpace(string folder, long needed)
        {
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)));
                if (drive.AvailableFreeSpace < needed)
                {
                    throw new IOException("目标磁盘空间不足。完整模型需要约 " +
                        ModelCatalog.FormatSize(needed) + "，且旧模型会保留为备份。");
                }
            }
            catch (IOException)
            {
                throw;
            }
            catch
            {
            }
        }

        private static bool TryParseContentRange(string value, out long start, out long end, out long total)
        {
            start = end = total = -1;
            if (string.IsNullOrWhiteSpace(value)) return false;
            string text = value.Trim();
            if (!text.StartsWith("bytes ", StringComparison.OrdinalIgnoreCase)) return false;
            text = text.Substring(6).Trim();
            int dash = text.IndexOf('-');
            int slash = text.IndexOf('/');
            if (dash <= 0 || slash <= dash) return false;
            return long.TryParse(text.Substring(0, dash), out start) &&
                long.TryParse(text.Substring(dash + 1, slash - dash - 1), out end) &&
                long.TryParse(text.Substring(slash + 1), out total);
        }
    }
}
