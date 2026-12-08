using System;
using System.IO;
using System.Net;
using System.Threading;

namespace BasaltLauncher
{
    internal static class ModelDownload
    {
        internal const string DisplayName = "Qwen4-35B-A3B-NVFP4";
        internal const string Name = DisplayName + ".basalt";
        internal const string Repository = "https://huggingface.co/jesdga/Qwen4-35B-A3B-Basalt";
        private const string Revision = "3d1e574e197542d0609eb1a29729cdb6e8498602";
        private const string Digest = "bf3508be2b110236fe6142182821ef774a7dce3fa18f0c5dc94cd7c49d2531fb";
        internal const long Length = 34384266479L;

        internal static string Fetch(string folder, CancellationToken cancel, IProgress<int> progress)
        {
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, Name);
            if (File.Exists(target))
            {
                if (BasaltModelValidator.IsUsable(target) && new FileInfo(target).Length == Length) return target;
                throw new IOException("同名文件未通过模型检查或大小不完整，请先将它移出 models 目录。");
            }
            string partial = target + "." + Revision + ".part";
            long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (offset > Length) throw new InvalidDataException("临时下载文件过大，请删除 " + partial);
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)));
                if (drive.AvailableFreeSpace < Length - offset)
                    throw new IOException("目标磁盘空间不足。完整模型需要约 34.4 GB。");
            }
            catch (IOException)
            {
                throw;
            }
            catch
            {
            }
            if (offset < Length)
            {
                var request = (HttpWebRequest)WebRequest.Create(Repository + "/resolve/" + Revision + "/" + Name);
                request.UserAgent = "Basalt-Control-Panel/3.0";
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
                            start != offset || total != Length || end != Length - 1)
                            throw new InvalidDataException("模型服务器返回了不一致的续传位置。");
                    }
                    else offset = 0;
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.Read))
                    {
                        var buffer = new byte[1024 * 1024];
                        long received = offset;
                        int last = -1, read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            received += read;
                            if (received > Length) throw new InvalidDataException("下载长度超过模型清单。");
                            output.Write(buffer, 0, read);
                            int percent = (int)(received * 100 / Length);
                            if (percent != last) { progress.Report(percent); last = percent; }
                        }
                        if (received != Length) throw new EndOfStreamException("下载中断，可以继续下载。");
                    }
                }
            }
            cancel.ThrowIfCancellationRequested();
            progress.Report(-1);
            if (RuntimeEnvironment.Hash(partial) != Digest)
            {
                File.Delete(partial);
                throw new InvalidDataException("模型校验失败，请重新下载。");
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(partial, target);
            return target;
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
