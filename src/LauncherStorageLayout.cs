using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BasaltLauncher
{
    internal sealed class LauncherStorageFileState
    {
        public string Status { get; set; }
        public string SourceKind { get; set; }
        public string SourceSha256 { get; set; }
        public bool Cleaned { get; set; }
        public bool Conflict { get; set; }
        public string Detail { get; set; }

        public LauncherStorageFileState Clone()
        {
            return new LauncherStorageFileState
            {
                Status = Status,
                SourceKind = SourceKind,
                SourceSha256 = SourceSha256,
                Cleaned = Cleaned,
                Conflict = Conflict,
                Detail = Detail
            };
        }
    }

    internal sealed class LauncherStorageState
    {
        public int Version { get; set; }
        public string ActiveLocation { get; set; }
        public int Generation { get; set; }
        public string InstallDirectory { get; set; }
        public string UpdatedAtUtc { get; set; }
        public Dictionary<string, LauncherStorageFileState> Files { get; set; }
    }

    internal sealed class LauncherStorageRollbackItem
    {
        internal string FileName = "";
        internal string Result = "";
        internal string Detail = "";
    }

    internal sealed class LauncherStorageRollbackReport
    {
        internal bool Success;
        internal string Error = "";
        internal string ReportPath = "";
        internal readonly List<LauncherStorageRollbackItem> Items =
            new List<LauncherStorageRollbackItem>();

        internal string Summary
        {
            get
            {
                var builder = new StringBuilder();
                if (!Success)
                {
                    builder.Append("回滚准备失败：" + Error);
                    return builder.ToString();
                }
                foreach (LauncherStorageRollbackItem item in Items)
                {
                    if (builder.Length > 0) builder.Append("；");
                    builder.Append(item.FileName + "=" + item.Result);
                    if (!string.IsNullOrWhiteSpace(item.Detail))
                        builder.Append("（" + item.Detail + "）");
                }
                return builder.ToString();
            }
        }
    }

    /// <summary>
    /// Installed-layout resolver and one-time migration engine.
    ///
    /// Only a confirmed installed launcher uses Config/Data/Logs. Portable and
    /// uncertain copies keep the legacy locations; they never migrate or delete
    /// legacy files. Legacy sources are selected per file with the old effective
    /// read rule, copied byte-for-byte through a same-directory temporary file,
    /// validated, atomically committed and read back. Existing valid new data is
    /// always authoritative, so an old history file can never resurrect after
    /// the user clears it. Old install-root files are removed only after a
    /// healthy first launch and only when their SHA-256 still matches the
    /// migrated source.
    /// </summary>
    internal sealed class LauncherStorageLayoutEngine
    {
        internal const string StateFileName = "storage-state.json";
        private const string TempMarker = ".basalt-migrate-";
        private const int StateVersion = 1;

        private sealed class StorageDescriptor
        {
            internal string Name;
            internal string Folder;
            internal string Kind;

            internal StorageDescriptor(string name, string folder, string kind)
            {
                Name = name;
                Folder = folder;
                Kind = kind;
            }
        }

        private sealed class LegacySource
        {
            internal string Kind = "";
            internal string Path = "";
        }

        private sealed class PendingUndo
        {
            internal string FileName = "";
            internal string Path = "";
            internal bool OriginalExisted;
            internal byte[] OriginalBytes;
        }

        private static readonly StorageDescriptor[] Descriptors =
        {
            new StorageDescriptor("control_prefs.ini", "Config", "ini"),
            new StorageDescriptor("launcher_paths.ini", "Config", "ini"),
            new StorageDescriptor("official_install_credentials.ini", "Config", "credential"),
            new StorageDescriptor("run_history.json", "Data", "history"),
            new StorageDescriptor("control_error.log", "Logs", "log")
        };

        internal readonly string RootDirectory;
        internal readonly string LegacyFallbackDirectory;
        internal readonly LauncherInstallationState InstallState;
        private readonly Func<string, bool> canWriteDirectory;
        private readonly string installHash;
        private readonly string mutexName;
        private string isolatedFallbackDirectory;
        private readonly string tempFallbackDirectory;
        private readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
        private readonly object gate = new object();

        internal Action<string> TestHook;

        private bool prepared;
        private bool activeFallback;
        private bool degradedReadOnly;
        private string activeBase = "";
        private LauncherStorageState state;
        private readonly List<string> warnings = new List<string>();
        private string startupNotice = "";
        private bool noticeTaken;
        private readonly Dictionary<string, string> readPaths = new Dictionary<string, string>();
        private readonly Dictionary<string, string> writePaths = new Dictionary<string, string>();
        private string historyPath = "";
        private string errorLogPath = "";
        private int stateGeneration = 1;
        private bool stateWriteFailed;
        private bool migrationLockFailed;
        private readonly List<PendingUndo> pendingUndo = new List<PendingUndo>();
        private readonly Dictionary<string, LegacySource> legacySourceCache =
            new Dictionary<string, LegacySource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, bool> legacyConflictCache =
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> changedEntriesThisRun =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal LauncherStorageLayoutEngine(string rootDirectory, string legacyFallbackDirectory,
            LauncherInstallationState installState, Func<string, bool> canWriteOverride,
            Action<string> testHook)
        {
            RootDirectory = NormalizeDirectory(rootDirectory);
            LegacyFallbackDirectory = NormalizeDirectory(legacyFallbackDirectory);
            InstallState = installState;
            canWriteDirectory = canWriteOverride;
            TestHook = testHook;
            installHash = ShortHash(RootDirectory.ToUpperInvariant());
            mutexName = "Local\\BasaltStorageLayout_" + installHash;
            isolatedFallbackDirectory = Path.Combine(
                LegacyFallbackDirectory, "installs", installHash);
            tempFallbackDirectory = Path.Combine(
                Path.Combine(Path.GetTempPath(), "Basalt", "installs"), installHash);
        }

        internal string IsolatedFallbackDirectory { get { return isolatedFallbackDirectory; } }
        internal bool UsedFallback { get { Prepare(); lock (gate) { return activeFallback; } } }
        internal bool DegradedReadOnly { get { Prepare(); lock (gate) { return degradedReadOnly; } } }
        internal string ActiveBaseDirectory { get { Prepare(); lock (gate) { return activeBase; } } }
        internal IList<string> Warnings { get { lock (gate) { return new List<string>(warnings); } } }
        internal LauncherStorageState State
        {
            get
            {
                Prepare();
                lock (gate)
                {
                    return state == null ? null : CloneState(state);
                }
            }
        }
        internal string StateFilePath
        {
            get
            {
                Prepare();
                lock (gate)
                {
                    return string.IsNullOrWhiteSpace(activeBase)
                        ? Path.Combine(RootDirectory, "Config", StateFileName)
                        : Path.Combine(activeBase, "Config", StateFileName);
                }
            }
        }

        internal string StartupNotice
        {
            get
            {
                Prepare();
                lock (gate)
                {
                    if (noticeTaken) return "";
                    noticeTaken = true;
                    return startupNotice ?? "";
                }
            }
        }

        internal string GetReadPath(string name)
        {
            Prepare();
            lock (gate)
            {
                string value;
                return readPaths.TryGetValue(name, out value) ? value : "";
            }
        }

        internal string GetWritePath(string name)
        {
            Prepare();
            lock (gate)
            {
                string value;
                return writePaths.TryGetValue(name, out value) ? value : "";
            }
        }

        internal string HistoryPath
        {
            get { Prepare(); lock (gate) { return historyPath; } }
        }

        internal string ErrorLogPath
        {
            get { Prepare(); lock (gate) { return errorLogPath; } }
        }

        internal bool Prepare()
        {
            lock (gate)
            {
                if (prepared) return false;
            }
            Mutex mutex = null;
            bool acquired = false;
            try
            {
                if (TestHook != null) TestHook("mutex:create");
                mutex = CreateLayoutMutex();
                if (mutex == null)
                {
                    return FailPrepareLocked("无法创建数据迁移互斥锁，已保留原读写路径且未移动、清理任何文件。");
                }
                if (TestHook != null) TestHook("mutex:acquire");
                acquired = WaitMutex(mutex, 15000);
                if (!acquired)
                {
                    return FailPrepareLocked("等待数据迁移互斥锁超时，已保留原读写路径且未移动、清理任何文件。");
                }
                lock (gate)
                {
                    if (prepared) return false;
                    PrepareLocked();
                    return true;
                }
            }
            catch (Exception ex)
            {
                return FailPrepareLocked("获取数据迁移互斥锁失败，已保留原读写路径且未移动、清理任何文件：" +
                    ex.Message);
            }
            finally
            {
                ReleaseMutex(mutex, acquired);
                if (mutex != null)
                {
                    try { mutex.Dispose(); } catch { }
                }
            }
        }

        private bool FailPrepareLocked(string message)
        {
            lock (gate)
            {
                if (prepared) return false;
                prepared = true;
                migrationLockFailed = true;
                degradedReadOnly = true;
                warnings.Add(message);
                if (string.IsNullOrWhiteSpace(startupNotice))
                {
                    startupNotice = "数据目录初始化锁不可用，已保留原有的配置、历史与日志路径。\n\n" +
                        message + "\n\n请关闭其他正在运行的实例后重启。";
                }
                SetLegacyPathsLocked(true);
                return false;
            }
        }

        private Mutex CreateLayoutMutex()
        {
            try { return new Mutex(false, mutexName); }
            catch { return null; }
        }

        private static bool WaitMutex(Mutex mutex, int timeoutMs)
        {
            if (mutex == null) return false;
            try { return mutex.WaitOne(timeoutMs); }
            catch (AbandonedMutexException) { return true; }
        }

        private static void ReleaseMutex(Mutex mutex, bool acquired)
        {
            if (mutex == null || !acquired) return;
            try { mutex.ReleaseMutex(); }
            catch { }
        }

        private bool EnterOperationLock(out Mutex mutex, out bool acquired)
        {
            mutex = null;
            acquired = false;
            try
            {
                if (TestHook != null) TestHook("mutex:acquire");
                mutex = CreateLayoutMutex();
                if (mutex == null) return false;
                acquired = WaitMutex(mutex, 15000);
                return acquired;
            }
            catch
            {
                acquired = false;
                return false;
            }
        }

        private static void ExitOperationLock(Mutex mutex, bool acquired)
        {
            ReleaseMutex(mutex, acquired);
            if (mutex != null)
            {
                try { mutex.Dispose(); } catch { }
            }
        }

        private void PrepareLocked()
        {
            if (prepared) return;
            prepared = true;
            try
            {
                if (InstallState != LauncherInstallationState.Installed)
                {
                    PrepareNonInstalledLocked();
                    return;
                }
                PrepareInstalledLocked();
            }
            catch (Exception ex)
            {
                warnings.Add("数据目录初始化失败，已保留原有读写路径：" + ex.Message);
                if (string.IsNullOrWhiteSpace(startupNotice))
                {
                    startupNotice = "数据目录初始化失败，配置仍按原有路径读取，未移动或覆盖任何原文件。";
                }
                degradedReadOnly = true;
                SetLegacyPathsLocked(true);
            }
        }

        private void PrepareInstalledLocked()
        {
            stateWriteFailed = false;
            migrationLockFailed = false;
            pendingUndo.Clear();
            legacySourceCache.Clear();
            legacyConflictCache.Clear();
            changedEntriesThisRun.Clear();
            bool rootWritable = CanWrite(RootDirectory, false);
            string primaryStatePath = Path.Combine(RootDirectory, "Config", StateFileName);
            LauncherStorageState primaryState;
            LauncherStorageState fallbackState;
            string error;
            primaryState = LoadState(primaryStatePath, out error);
            if (!string.IsNullOrWhiteSpace(error) && File.Exists(primaryStatePath))
            {
                warnings.Add("现有新版配置状态记录无法解析，原件已保留：" + error);
            }
            string fallbackStatePath = Path.Combine(isolatedFallbackDirectory, "Config", StateFileName);
            fallbackState = LoadState(fallbackStatePath, out error);
            if (!string.IsNullOrWhiteSpace(error) && File.Exists(fallbackStatePath))
            {
                warnings.Add("回退目录配置状态记录无法解析，原件已保留：" + error);
            }

            LauncherStorageState chosen = null;
            bool chosenFallback = false;
            PickState(primaryState, fallbackState, out chosen, out chosenFallback);
            bool loadedState = chosen != null;
            if (chosen != null) stateGeneration = chosen.Generation;

            if (chosen != null && chosenFallback)
            {
                if (CanWrite(isolatedFallbackDirectory, true) ||
                    Directory.Exists(isolatedFallbackDirectory))
                {
                    activeBase = isolatedFallbackDirectory;
                    activeFallback = true;
                    degradedReadOnly = !CanWrite(isolatedFallbackDirectory, true);
                    state = chosen;
                }
                else
                {
                    activeBase = isolatedFallbackDirectory;
                    activeFallback = true;
                    degradedReadOnly = true;
                    state = chosen;
                }
            }
            else if (chosen != null)
            {
                if (rootWritable)
                {
                    activeBase = RootDirectory;
                    activeFallback = false;
                    state = chosen;
                }
                else if (CanWrite(isolatedFallbackDirectory, true))
                {
                    LauncherStorageState switched;
                    if (SwitchPrimaryToFallbackLocked(chosen, out switched))
                    {
                        activeBase = isolatedFallbackDirectory;
                        activeFallback = true;
                        state = switched;
                        stateGeneration = switched.Generation;
                        if (!SaveStateLocked())
                        {
                            HandleStateSaveFailureLocked();
                        }
                        else
                        {
                            pendingUndo.Clear();
                        }
                    }
                    else
                    {
                        activeBase = RootDirectory;
                        activeFallback = false;
                        degradedReadOnly = true;
                        state = chosen;
                    }
                }
                else
                {
                    activeBase = RootDirectory;
                    activeFallback = false;
                    degradedReadOnly = true;
                    state = chosen;
                }
            }
            else
            {
                if (rootWritable)
                {
                    activeBase = RootDirectory;
                    activeFallback = false;
                    state = NewState("primary", 1);
                }
                else if (CanWrite(isolatedFallbackDirectory, true))
                {
                    activeBase = isolatedFallbackDirectory;
                    activeFallback = true;
                    state = NewState("fallback", 1);
                    // A fresh primary may already contain new-layout files from
                    // an earlier run before the directory became read-only.
                    MigratePrimaryNewFilesLocked(state);
                }
                else
                {
                    activeBase = RootDirectory;
                    activeFallback = false;
                    degradedReadOnly = true;
                    state = NewState("primary", 1);
                }
                stateGeneration = state.Generation;
            }

            if (!degradedReadOnly)
            {
                CleanupOwnTempFilesLocked();
                RunLegacyMigrationLocked();
                if (loadedState || activeFallback || (state.Files != null && state.Files.Count > 0))
                {
                    if (!SaveStateLocked())
                    {
                        HandleStateSaveFailureLocked();
                    }
                    else
                    {
                        pendingUndo.Clear();
                    }
                }
            }
            SetInstalledPathsLocked();
        }

        private void HandleStateSaveFailureLocked()
        {
            stateWriteFailed = true;
            degradedReadOnly = true;
            RollbackPendingDestinationsLocked();
            foreach (PendingUndo undo in pendingUndo)
            {
                if (state == null || state.Files == null) continue;
                LauncherStorageFileState entry;
                if (state.Files.TryGetValue(undo.FileName, out entry) && entry != null &&
                    (string.Equals(entry.Status, "Migrated", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(entry.Status, "MigratedToFallback", StringComparison.OrdinalIgnoreCase)))
                {
                    entry.Status = "Failed";
                    entry.Cleaned = false;
                    entry.Detail = "迁移状态未能保存，已撤销未确认的新位置副本并保留原文件";
                }
            }
            if (string.IsNullOrWhiteSpace(startupNotice))
            {
                startupNotice = "数据目录迁移状态保存失败，本次未完成迁移，已撤销未确认的新位置副本并保留全部旧文件。\n\n" +
                    "没有删除或覆盖任何有效数据；请检查磁盘空间和目录写入权限后重新启动。";
            }
        }

        private void RecordPendingUndo(string fileName, string path, bool originalExisted,
            byte[] originalBytes)
        {
            for (int i = pendingUndo.Count - 1; i >= 0; i--)
            {
                if (string.Equals(pendingUndo[i].Path, path, StringComparison.OrdinalIgnoreCase))
                    pendingUndo.RemoveAt(i);
            }
            pendingUndo.Add(new PendingUndo
            {
                FileName = fileName ?? "",
                Path = path ?? "",
                OriginalExisted = originalExisted,
                OriginalBytes = originalBytes
            });
        }

        private void RollbackPendingDestinationsLocked()
        {
            for (int i = pendingUndo.Count - 1; i >= 0; i--)
            {
                PendingUndo undo = pendingUndo[i];
                try
                {
                    if (!undo.OriginalExisted)
                    {
                        if (File.Exists(undo.Path)) File.Delete(undo.Path);
                    }
                    else
                    {
                        byte[] bytes = undo.OriginalBytes ?? new byte[0];
                        WriteBytesAtomicRaw(undo.Path, bytes);
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add("撤销未确认的迁移副本失败（原文件仍保留）：" + undo.Path + "：" + ex.Message);
                }
            }
        }

        private LauncherStorageState NewState(string location, int generation)
        {
            return new LauncherStorageState
            {
                Version = StateVersion,
                ActiveLocation = location,
                Generation = generation,
                InstallDirectory = RootDirectory,
                UpdatedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                Files = new Dictionary<string, LauncherStorageFileState>(
                    StringComparer.OrdinalIgnoreCase)
            };
        }

        private void PickState(LauncherStorageState primaryState,
            LauncherStorageState fallbackState, out LauncherStorageState chosen,
            out bool chosenFallback)
        {
            chosen = null;
            chosenFallback = false;
            LauncherStorageState p = ValidateStateForRoot(primaryState);
            LauncherStorageState f = ValidateStateForRoot(fallbackState);
            if (p == null && f == null) return;
            if (p != null && f == null)
            {
                chosen = p;
                chosenFallback = false;
                return;
            }
            if (f != null && p == null)
            {
                chosen = f;
                chosenFallback = true;
                return;
            }
            if (f.Generation > p.Generation)
            {
                chosen = f;
                chosenFallback = true;
            }
            else
            {
                chosen = p;
                chosenFallback = false;
            }
        }

        private LauncherStorageState ValidateStateForRoot(LauncherStorageState candidate)
        {
            if (candidate == null || candidate.Version != StateVersion) return null;
            if (candidate.Files == null)
            {
                candidate.Files = new Dictionary<string, LauncherStorageFileState>(
                    StringComparer.OrdinalIgnoreCase);
            }
            if (string.IsNullOrWhiteSpace(candidate.InstallDirectory) ||
                !string.Equals(NormalizeDirectory(candidate.InstallDirectory),
                    RootDirectory, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("发现属于其它安装目录的数据状态记录，已忽略且未移动任何文件。");
                return null;
            }
            if (!string.Equals(candidate.ActiveLocation, "primary",
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(candidate.ActiveLocation, "fallback",
                    StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (candidate.Generation <= 0) candidate.Generation = 1;
            return candidate;
        }

        private LauncherStorageState LoadState(string path, out string error)
        {
            error = "";
            try
            {
                if (!File.Exists(path)) return null;
                string raw = File.ReadAllText(path, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(raw))
                {
                    error = "状态文件为空";
                    return null;
                }
                LauncherStorageState parsed = serializer.Deserialize<LauncherStorageState>(raw);
                if (parsed == null || parsed.Version != StateVersion)
                {
                    error = "状态文件版本无效";
                    return null;
                }
                if (parsed.Files == null)
                {
                    parsed.Files = new Dictionary<string, LauncherStorageFileState>(
                        StringComparer.OrdinalIgnoreCase);
                }
                return parsed;
            }
            catch
            {
                error = "状态文件损坏";
                return null;
            }
        }

        private bool SaveStateLocked()
        {
            if (degradedReadOnly || string.IsNullOrWhiteSpace(activeBase) || state == null)
            {
                stateWriteFailed = true;
                return false;
            }
            if (ContainsReparsePoint(activeBase, "Config", StateFileName))
            {
                stateWriteFailed = true;
                warnings.Add("新版配置目录或状态文件路径包含重解析点，已拒绝写入状态文件并保留旧版路径。");
                return false;
            }
            string tmp = "";
            try
            {
                state.Version = StateVersion;
                state.ActiveLocation = activeFallback ? "fallback" : "primary";
                state.Generation = stateGeneration;
                state.InstallDirectory = RootDirectory;
                state.UpdatedAtUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
                if (state.Files == null)
                {
                    state.Files = new Dictionary<string, LauncherStorageFileState>(
                        StringComparer.OrdinalIgnoreCase);
                }
                string dir = Path.Combine(activeBase, "Config");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, StateFileName);
                string json = serializer.Serialize(state);
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                string expectedHash = ComputeSha256Bytes(bytes);
                tmp = path + TempMarker + Guid.NewGuid().ToString("N") + ".tmp";
                if (TestHook != null) TestHook("state-save:" + path);
                using (var stream = new FileStream(tmp, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (!string.Equals(ComputeSha256(tmp), expectedHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("状态临时文件回读哈希不一致");
                }
                if (TestHook != null) TestHook("state-before-commit:" + path);
                if (File.Exists(path))
                {
                    try
                    {
                        File.Replace(tmp, path, null);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Copy(tmp, path, true);
                        File.Delete(tmp);
                    }
                    catch (IOException)
                    {
                        File.Copy(tmp, path, true);
                        File.Delete(tmp);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
                tmp = "";
                if (!File.Exists(path) ||
                    !string.Equals(ComputeSha256(path), expectedHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("状态文件提交后回读校验失败");
                }
                string verifyError;
                LauncherStorageState verify = LoadState(path, out verifyError);
                if (verify == null)
                {
                    throw new IOException("状态文件提交后无法解析：" + verifyError);
                }
                return true;
            }
            catch (Exception ex)
            {
                stateWriteFailed = true;
                warnings.Add("保存数据迁移状态失败，原文件未改动，本次不执行任何旧文件清理：" + ex.Message);
                return false;
            }
            finally
            {
                try { if (!string.IsNullOrEmpty(tmp) && File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static void WriteBytesAtomicRaw(string path, byte[] bytes)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            string tmp = path + TempMarker + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(tmp, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes ?? new byte[0], 0, (bytes ?? new byte[0]).Length);
                    stream.Flush(true);
                }
                if (File.Exists(path))
                {
                    try { File.Replace(tmp, path, null); }
                    catch (PlatformNotSupportedException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                    catch (IOException) { File.Copy(tmp, path, true); File.Delete(tmp); }
                }
                else
                {
                    File.Move(tmp, path);
                }
                tmp = "";
            }
            finally
            {
                try { if (!string.IsNullOrEmpty(tmp) && File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private LauncherStorageState CloneState(LauncherStorageState source)
        {
            var clone = new LauncherStorageState
            {
                Version = source.Version,
                ActiveLocation = source.ActiveLocation,
                Generation = source.Generation,
                InstallDirectory = source.InstallDirectory,
                UpdatedAtUtc = source.UpdatedAtUtc,
                Files = new Dictionary<string, LauncherStorageFileState>(
                    StringComparer.OrdinalIgnoreCase)
            };
            if (source.Files != null)
            {
                foreach (KeyValuePair<string, LauncherStorageFileState> pair in source.Files)
                {
                    clone.Files[pair.Key] = pair.Value == null
                        ? new LauncherStorageFileState()
                        : pair.Value.Clone();
                }
            }
            return clone;
        }

        private bool SwitchPrimaryToFallbackLocked(LauncherStorageState previous,
            out LauncherStorageState switched)
        {
            switched = null;
            LauncherStorageState next = NewState("fallback", previous.Generation + 1);
            bool allCopied = true;
            foreach (StorageDescriptor descriptor in Descriptors)
            {
                string source = Path.Combine(RootDirectory, descriptor.Folder, descriptor.Name);
                string destination = Path.Combine(isolatedFallbackDirectory,
                    descriptor.Folder, descriptor.Name);
                LauncherStorageFileState oldEntry;
                previous.Files.TryGetValue(descriptor.Name, out oldEntry);
                if (ContainsReparsePoint(RootDirectory, descriptor.Folder, descriptor.Name) ||
                    ContainsReparsePoint(isolatedFallbackDirectory, descriptor.Folder, descriptor.Name))
                {
                    warnings.Add(descriptor.Name + " 的主目录或回退目标路径包含重解析点，已跳过回退复制并保留原状态。");
                    if (oldEntry != null) next.Files[descriptor.Name] = oldEntry.Clone();
                    continue;
                }
                if (File.Exists(destination))
                {
                    if (ValidateFile(destination, descriptor))
                    {
                        next.Files[descriptor.Name] = oldEntry != null
                            ? oldEntry.Clone()
                            : new LauncherStorageFileState { Status = "AlreadyPresent" };
                        continue;
                    }
                    warnings.Add(descriptor.Name + " 的回退目录目标文件已损坏，已保留原件且未覆盖。");
                    if (oldEntry != null) next.Files[descriptor.Name] = oldEntry.Clone();
                    continue;
                }
                if (!File.Exists(source))
                {
                    if (oldEntry != null) next.Files[descriptor.Name] = oldEntry.Clone();
                    continue;
                }
                if (!ValidateFile(source, descriptor))
                {
                    warnings.Add(descriptor.Name + " 无法安全复制到回退目录（原文件校验失败），已保留原位置。");
                    allCopied = false;
                    continue;
                }
                string sha = ComputeSha256(source);
                string error;
                RecordPendingUndo(descriptor.Name, destination, false, null);
                if (!AtomicCopyValidated(source, destination, descriptor,
                    "switch:" + descriptor.Name, out error))
                {
                    warnings.Add(descriptor.Name + " 无法复制到回退目录：" + error);
                    allCopied = false;
                    continue;
                }
                if (oldEntry != null)
                {
                    LauncherStorageFileState kept = oldEntry.Clone();
                    if (!string.Equals(kept.Status, "MissingAfterMigration",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        kept.Status = "MigratedToFallback";
                    }
                    kept.Detail = "主目录不可写，当前新版数据已复制到按安装位置隔离的回退目录";
                    next.Files[descriptor.Name] = kept;
                }
                else
                {
                    next.Files[descriptor.Name] = new LauncherStorageFileState
                    {
                        Status = "MigratedToFallback",
                        SourceKind = "primary",
                        SourceSha256 = sha,
                        Detail = "主目录不可写，当前新版数据已复制到按安装位置隔离的回退目录"
                    };
                }
            }
            if (!allCopied)
            {
                RollbackPendingDestinationsLocked();
                pendingUndo.Clear();
                return false;
            }
            switched = next;
            return true;
        }

        private void MigratePrimaryNewFilesLocked(LauncherStorageState targetState)
        {
            // Used only when there is no state file yet and the root is already
            // read-only. Existing valid files in Config/Data/Logs are copied to
            // the isolated fallback without touching the root files.
            foreach (StorageDescriptor descriptor in Descriptors)
            {
                if (ContainsReparsePoint(RootDirectory, descriptor.Folder, descriptor.Name)) continue;
                string source = Path.Combine(RootDirectory, descriptor.Folder, descriptor.Name);
                string destination = Path.Combine(isolatedFallbackDirectory,
                    descriptor.Folder, descriptor.Name);
                if (!File.Exists(source) || File.Exists(destination)) continue;
                if (!ValidateFile(source, descriptor))
                {
                    warnings.Add(descriptor.Name + " 无法安全复制到回退目录（原文件校验失败），已保留原位置。");
                    continue;
                }
                string sha = ComputeSha256(source);
                string error;
                RecordPendingUndo(descriptor.Name, destination, false, null);
                if (!AtomicCopyValidated(source, destination, descriptor,
                    "primary-fallback:" + descriptor.Name, out error))
                {
                    warnings.Add(descriptor.Name + " 无法复制到回退目录：" + error);
                    continue;
                }
                targetState.Files[descriptor.Name] = new LauncherStorageFileState
                {
                    Status = "MigratedToFallback",
                    SourceKind = "primary",
                    SourceSha256 = sha
                };
            }
        }

        private void RunLegacyMigrationLocked()
        {
            if (state == null) return;
            foreach (StorageDescriptor descriptor in Descriptors)
            {
                string destination = ActiveFilePath(descriptor);
                LauncherStorageFileState existing;
                state.Files.TryGetValue(descriptor.Name, out existing);
                bool destExists = File.Exists(destination);
                bool destEmpty = destExists && IsEmptyFile(destination);
                if (ContainsReparsePoint(activeBase, descriptor.Folder, descriptor.Name))
                {
                    AddSeriousWarning(descriptor.Name + " 的新版目标路径包含重解析点（junction/symlink），已保守跳过迁移与清理，继续使用旧版有效数据。");
                    state.Files[descriptor.Name] = new LauncherStorageFileState
                    {
                        Status = "UnsafeDestination",
                        SourceKind = existing != null ? existing.SourceKind : "",
                        SourceSha256 = existing != null ? existing.SourceSha256 : "",
                        Cleaned = false,
                        Conflict = existing != null && existing.Conflict,
                        Detail = "目标路径包含重解析点"
                    };
                    changedEntriesThisRun.Add(descriptor.Name);
                    continue;
                }
                if (destExists && !destEmpty && !ValidateFile(destination, descriptor))
                {
                    AddSeriousWarning(descriptor.Name + " 的目标文件损坏，已保留原件，不会用空配置或旧文件覆盖；将继续使用旧版已验证数据。");
                    state.Files[descriptor.Name] = new LauncherStorageFileState
                    {
                        Status = "DestinationCorrupt",
                        SourceKind = existing != null ? existing.SourceKind : "",
                        SourceSha256 = existing != null ? existing.SourceSha256 : "",
                        Cleaned = false,
                        Conflict = existing != null && existing.Conflict,
                        Detail = "目标文件无法按原格式解析，已保留原件"
                    };
                    changedEntriesThisRun.Add(descriptor.Name);
                    continue;
                }
                if (destExists && !destEmpty)
                {
                    if (existing != null && IsPreservedExistingStatus(existing.Status))
                    {
                        bool conflictNow;
                        GetLegacySource(descriptor.Name, out conflictNow);
                        if (existing.Conflict && !conflictNow)
                        {
                            existing.Conflict = false;
                            changedEntriesThisRun.Add(descriptor.Name);
                        }
                        continue;
                    }
                    bool conflictSeen;
                    LegacySource legacy = GetLegacySource(descriptor.Name, out conflictSeen);
                    bool legacyValid = legacy != null && File.Exists(legacy.Path) &&
                        !PathIsReparsePoint(legacy.Path) && ValidateFile(legacy.Path, descriptor);
                    if (existing != null &&
                        string.Equals(existing.Status, "Failed", StringComparison.OrdinalIgnoreCase) &&
                        legacyValid)
                    {
                        string legacySha = ComputeSha256(legacy.Path);
                        string destSha = ComputeSha256(destination);
                        if (string.Equals(legacySha, destSha, StringComparison.OrdinalIgnoreCase))
                        {
                            state.Files[descriptor.Name] = new LauncherStorageFileState
                            {
                                Status = "Migrated",
                                SourceKind = legacy.Kind,
                                SourceSha256 = legacySha,
                                Cleaned = false
                            };
                            changedEntriesThisRun.Add(descriptor.Name);
                            continue;
                        }
                        if (!conflictSeen && !string.IsNullOrWhiteSpace(existing.SourceSha256) &&
                            string.Equals(destSha, existing.SourceSha256, StringComparison.OrdinalIgnoreCase))
                        {
                            byte[] oldDestination = ReadAllBytesShared(destination);
                            string archived = ArchiveOriginalFile(descriptor.Name, oldDestination);
                            if (string.IsNullOrWhiteSpace(archived))
                            {
                                warnings.Add(descriptor.Name + " 上次失败提交留下的旧目标副本无法安全归档，未替换且保留源文件。");
                                existing.Detail = "旧目标副本归档失败，暂不重试覆盖";
                                continue;
                            }
                            string retryError;
                            if (AtomicCopyValidated(legacy.Path, destination, descriptor,
                                "legacy-retry:" + descriptor.Name, true, true, out retryError))
                            {
                                RecordPendingUndo(descriptor.Name, destination, true, oldDestination);
                                state.Files[descriptor.Name] = new LauncherStorageFileState
                                {
                                    Status = "Migrated",
                                    SourceKind = legacy.Kind,
                                    SourceSha256 = legacySha,
                                    Cleaned = false,
                                    Detail = "上次失败提交的旧目标副本已归档：" + archived
                                };
                                changedEntriesThisRun.Add(descriptor.Name);
                                continue;
                            }
                            warnings.Add(descriptor.Name + " 重试迁移未完成，原文件保持不变：" + retryError);
                            existing.Status = "Failed";
                            existing.Detail = retryError;
                            continue;
                        }
                    }
                    if (legacyValid)
                    {
                        string legacySha = ComputeSha256(legacy.Path);
                        string destSha = ComputeSha256(destination);
                        if (string.Equals(legacySha, destSha, StringComparison.OrdinalIgnoreCase))
                        {
                            state.Files[descriptor.Name] = new LauncherStorageFileState
                            {
                                Status = "Migrated",
                                SourceKind = legacy.Kind,
                                SourceSha256 = legacySha,
                                Cleaned = false,
                                Conflict = conflictSeen
                            };
                            changedEntriesThisRun.Add(descriptor.Name);
                        }
                        else
                        {
                            state.Files[descriptor.Name] = new LauncherStorageFileState
                            {
                                Status = "AlreadyPresent",
                                Cleaned = false,
                                Conflict = conflictSeen,
                                Detail = "已有新版数据与旧文件不同，已保留新版数据且未覆盖旧文件"
                            };
                            changedEntriesThisRun.Add(descriptor.Name);
                            warnings.Add(descriptor.Name + " 已存在新版数据，与旧版文件不同；已保留新版数据且未覆盖旧文件。");
                        }
                    }
                    else
                    {
                        if (existing == null || existing.Status == null ||
                            !IsPreservedExistingStatus(existing.Status))
                        {
                            state.Files[descriptor.Name] = new LauncherStorageFileState
                            {
                                Status = "AlreadyPresent",
                                Cleaned = false,
                                Conflict = conflictSeen,
                                Detail = "已有新版数据，旧版文件缺失或无效，已保留新版数据"
                            };
                            changedEntriesThisRun.Add(descriptor.Name);
                        }
                    }
                    continue;
                }

                if (existing != null && IsPreservedExistingStatus(existing.Status))
                {
                    if (existing.Status == "AlreadyPresent" || existing.Status == "Migrated" ||
                        existing.Status == "MigratedToFallback")
                    {
                        existing.Status = "MissingAfterMigration";
                        existing.Cleaned = false;
                        existing.Detail = "迁移后目标文件缺失；保留旧版有效副本，不自动重新导入";
                        changedEntriesThisRun.Add(descriptor.Name);
                    }
                    AddMissingAfterMigrationWarning(descriptor, destination);
                    continue;
                }

                bool sourceConflictSeen;
                LegacySource source = GetLegacySource(descriptor.Name, out sourceConflictSeen);
                if (source == null) continue;
                if (PathIsReparsePoint(source.Path) || !ValidateFile(source.Path, descriptor))
                {
                    AddSeriousWarning(descriptor.Name + " 旧文件损坏或路径不安全，已保留原件且未导入；不会生成空文件覆盖它。");
                    state.Files[descriptor.Name] = new LauncherStorageFileState
                    {
                        Status = "SourceCorrupt",
                        SourceKind = source.Kind,
                        SourceSha256 = ComputeSha256OrEmpty(source.Path),
                        Cleaned = false
                    };
                    changedEntriesThisRun.Add(descriptor.Name);
                    continue;
                }
                string sourceHash = ComputeSha256(source.Path);
                string error;
                if (destExists && destEmpty)
                    RecordPendingUndo(descriptor.Name, destination, true, new byte[0]);
                else
                    RecordPendingUndo(descriptor.Name, destination, false, null);
                if (!AtomicCopyValidated(source.Path, destination, descriptor,
                    "legacy:" + descriptor.Name, out error))
                {
                    AddSeriousWarning(descriptor.Name + " 数据迁移未完成，原文件保持不变，下次启动会重试：" + error);
                    if (existing == null)
                    {
                        state.Files[descriptor.Name] = new LauncherStorageFileState
                        {
                            Status = "Failed",
                            SourceKind = source.Kind,
                            SourceSha256 = sourceHash,
                            Cleaned = false,
                            Detail = error
                        };
                    }
                    else
                    {
                        existing.Status = "Failed";
                        existing.SourceKind = source.Kind;
                        existing.SourceSha256 = sourceHash;
                        existing.Cleaned = false;
                        existing.Conflict = false;
                        existing.Detail = error;
                    }
                    changedEntriesThisRun.Add(descriptor.Name);
                    continue;
                }
                state.Files[descriptor.Name] = new LauncherStorageFileState
                {
                    Status = "Migrated",
                    SourceKind = source.Kind,
                    SourceSha256 = sourceHash,
                    Cleaned = false,
                    Conflict = sourceConflictSeen
                };
                changedEntriesThisRun.Add(descriptor.Name);
            }
        }

        private static bool IsPreservedExistingStatus(string status)
        {
            return string.Equals(status, "Migrated", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "AlreadyPresent", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "MigratedToFallback", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "MissingAfterMigration", StringComparison.OrdinalIgnoreCase);
        }

        private void AddMissingAfterMigrationWarning(StorageDescriptor descriptor, string destination)
        {
            string rootFile = Path.Combine(RootDirectory, descriptor.Name);
            string fallbackFile = Path.Combine(LegacyFallbackDirectory, descriptor.Name);
            string preserved = File.Exists(rootFile) ? rootFile :
                (File.Exists(fallbackFile) ? fallbackFile : "旧版数据位置（原文件可能已被移动或删除）");
            string message = descriptor.Name + " 迁移后目标文件不存在：" + destination +
                "。旧版有效副本仍保留在：" + preserved +
                "。本次不会自动从旧文件重新导入，以免错误复活已清空的数据；如确认需要恢复，请先备份现有文件，再将保留的旧副本手动复制到目标位置后重启。";
            warnings.Add(message);
            if (string.IsNullOrWhiteSpace(startupNotice))
            {
                startupNotice = "检测到迁移后的新版数据文件缺失，旧版文件已原样保留。\n\n" +
                    message + "\n\n请勿直接删除旧文件；如需恢复请先备份。";
            }
        }

        private LegacySource GetLegacySource(string name, out bool conflictNoted)
        {
            LegacySource cached;
            if (legacySourceCache.TryGetValue(name, out cached))
            {
                conflictNoted = legacyConflictCache.ContainsKey(name) && legacyConflictCache[name];
                return cached;
            }
            bool conflict;
            LegacySource source = SelectLegacySource(name, out conflict);
            legacySourceCache[name] = source;
            legacyConflictCache[name] = conflict;
            if (conflict)
            {
                string message = name + " 在根目录与旧用户回退目录各有一份且内容不同；已按旧版读取规则选源并迁移，两份原文件均原样保留、未覆盖。";
                warnings.Add(message);
            }
            conflictNoted = conflict;
            return source;
        }

        private LegacySource SelectLegacySource(string name, out bool conflictNoted)
        {
            conflictNoted = false;
            string rootFile = Path.Combine(RootDirectory, name);
            string fallbackFile = Path.Combine(LegacyFallbackDirectory, name);
            bool rootExists = File.Exists(rootFile);
            bool fallbackExists = File.Exists(fallbackFile);
            if (rootExists && fallbackExists)
            {
                string rootHash = ComputeSha256OrEmpty(rootFile);
                string fallbackHash = ComputeSha256OrEmpty(fallbackFile);
                conflictNoted = !string.Equals(rootHash, fallbackHash,
                    StringComparison.OrdinalIgnoreCase);
            }
            bool rootCanWrite = CanWriteLegacyRootFile(rootFile);
            LegacySource source = new LegacySource();
            if (rootCanWrite)
            {
                if (rootExists)
                {
                    source.Kind = "root";
                    source.Path = rootFile;
                }
                else if (fallbackExists)
                {
                    source.Kind = "legacyFallback";
                    source.Path = fallbackFile;
                }
            }
            else
            {
                if (fallbackExists)
                {
                    source.Kind = "legacyFallback";
                    source.Path = fallbackFile;
                }
                else if (rootExists)
                {
                    source.Kind = "root";
                    source.Path = rootFile;
                }
            }
            if (string.IsNullOrEmpty(source.Path)) return null;
            return source;
        }

        private bool CanWriteLegacyRootFile(string rootFile)
        {
            if (canWriteDirectory != null)
            {
                try { return canWriteDirectory(RootDirectory); }
                catch { return false; }
            }
            return CanWriteActual(rootFile);
        }

        private bool AtomicCopyValidated(string sourcePath, string destinationPath,
            StorageDescriptor descriptor, string hookName, out string error)
        {
            return AtomicCopyValidatedInternal(sourcePath, destinationPath, descriptor, hookName,
                true, false, out error);
        }

        private bool AtomicCopyValidated(string sourcePath, string destinationPath,
            StorageDescriptor descriptor, string hookName, bool allowReplaceEmpty,
            bool allowReplaceNonEmpty, out string error)
        {
            return AtomicCopyValidatedInternal(sourcePath, destinationPath, descriptor, hookName,
                allowReplaceEmpty, allowReplaceNonEmpty, out error);
        }

        private bool AtomicCopyValidatedInternal(string sourcePath, string destinationPath,
            StorageDescriptor descriptor, string hookName, bool allowReplaceEmpty,
            bool allowReplaceNonEmpty, out string error)
        {
            error = "";
            string tmp = "";
            try
            {
                byte[] bytes = ReadAllBytesShared(sourcePath);
                if (!ValidateBytes(bytes, descriptor))
                {
                    error = "源文件格式校验失败";
                    return false;
                }
                string expectedHash = ComputeSha256Bytes(bytes);
                string directory = Path.GetDirectoryName(destinationPath);
                if (string.IsNullOrWhiteSpace(directory))
                {
                    error = "目标目录无效";
                    return false;
                }
                Directory.CreateDirectory(directory);
                tmp = destinationPath + TempMarker + Guid.NewGuid().ToString("N") + ".tmp";
                if (TestHook != null) TestHook("write-temp:" + hookName);
                using (var stream = new FileStream(tmp, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (!ValidateFile(tmp, descriptor))
                {
                    error = "临时文件校验失败";
                    return false;
                }
                if (!string.Equals(ComputeSha256(tmp), expectedHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    error = "临时文件哈希不一致";
                    return false;
                }
                if (TestHook != null) TestHook("before-commit:" + hookName);
                bool replacing = false;
                if (File.Exists(destinationPath))
                {
                    long existingLength = new FileInfo(destinationPath).Length;
                    if (string.Equals(ComputeSha256(destinationPath), expectedHash,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    if ((existingLength == 0 && !allowReplaceEmpty) ||
                        (existingLength > 0 && !allowReplaceNonEmpty))
                    {
                        error = "目标文件已存在且内容不同，未覆盖";
                        return false;
                    }
                    replacing = true;
                }
                if (replacing)
                {
                    try
                    {
                        File.Replace(tmp, destinationPath, null);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Delete(destinationPath);
                        File.Move(tmp, destinationPath);
                    }
                    catch (IOException)
                    {
                        File.Delete(destinationPath);
                        File.Move(tmp, destinationPath);
                    }
                }
                else
                {
                    File.Move(tmp, destinationPath);
                }
                tmp = "";
                if (TestHook != null) TestHook("after-commit:" + hookName);
                if (!File.Exists(destinationPath) || !ValidateFile(destinationPath, descriptor) ||
                    !string.Equals(ComputeSha256(destinationPath), expectedHash,
                        StringComparison.OrdinalIgnoreCase))
                {
                    error = "目标文件回读确认失败";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                try { if (!string.IsNullOrEmpty(tmp) && File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static bool IsWithinAuthorizedRoot(string root, string path)
        {
            try
            {
                string normalizedRoot = NormalizeDirectory(root);
                string normalizedPath = NormalizeDirectory(path);
                if (string.IsNullOrWhiteSpace(normalizedRoot) || string.IsNullOrWhiteSpace(normalizedPath) ||
                    !Path.IsPathRooted(normalizedRoot) || !Path.IsPathRooted(normalizedPath))
                {
                    return false;
                }
                if (string.Equals(normalizedRoot, normalizedPath, StringComparison.OrdinalIgnoreCase))
                    return true;
                string prefix = normalizedRoot.TrimEnd(Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryGetPathAttributes(string path, out bool exists, out FileAttributes attributes)
        {
            exists = false;
            attributes = 0;
            try
            {
                attributes = File.GetAttributes(path);
                exists = true;
                return true;
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool ValidateExistingDirectoryChain(string authorizedRoot, string targetDirectory,
            bool createMissing, out string error)
        {
            error = "";
            try
            {
                string root = NormalizeDirectory(authorizedRoot);
                string target = NormalizeDirectory(targetDirectory);
                if (string.IsNullOrWhiteSpace(root) || !Path.IsPathRooted(root))
                {
                    error = "授权根目录为空或无效";
                    return false;
                }
                if (!IsWithinAuthorizedRoot(root, target))
                {
                    error = "目标目录不在授权根目录内：" + target;
                    return false;
                }
                bool exists;
                FileAttributes attributes;
                if (!TryGetPathAttributes(root, out exists, out attributes))
                {
                    error = "无法确认授权根目录属性：" + root;
                    return false;
                }
                if (!exists)
                {
                    if (!createMissing)
                    {
                        error = "授权根目录不存在：" + root;
                        return false;
                    }
                    try { Directory.CreateDirectory(root); }
                    catch (Exception ex)
                    {
                        error = "无法创建授权根目录：" + ex.Message;
                        return false;
                    }
                    if (!TryGetPathAttributes(root, out exists, out attributes) || !exists)
                    {
                        error = "新建授权根目录后无法确认实际落点：" + root;
                        return false;
                    }
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    error = "授权根目录是联接或符号链接：" + root;
                    return false;
                }
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    error = "授权根路径不是目录：" + root;
                    return false;
                }

                string current = root;
                string prefix = root.TrimEnd(Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string remainder = string.Equals(root, target, StringComparison.OrdinalIgnoreCase)
                    ? "" : target.Substring(prefix.Length);
                string[] segments = remainder.Split(new[] { Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string segment in segments)
                {
                    if (segment == "." || segment == "..")
                    {
                        error = "路径包含不确定的相对片段：" + target;
                        return false;
                    }
                    current = Path.Combine(current, segment);
                    if (!IsWithinAuthorizedRoot(root, current))
                    {
                        error = "路径实际落点超出授权根目录：" + current;
                        return false;
                    }
                    if (!TryGetPathAttributes(current, out exists, out attributes))
                    {
                        error = "无法确认目录属性：" + current;
                        return false;
                    }
                    if (!exists)
                    {
                        if (!createMissing)
                        {
                            error = "目录不存在：" + current;
                            return false;
                        }
                        try { Directory.CreateDirectory(current); }
                        catch (Exception ex)
                        {
                            error = "无法创建目录 " + current + "：" + ex.Message;
                            return false;
                        }
                        if (!TryGetPathAttributes(current, out exists, out attributes) || !exists)
                        {
                            error = "新建目录后无法确认实际落点：" + current;
                            return false;
                        }
                    }
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        error = "目录包含联接或符号链接：" + current;
                        return false;
                    }
                    if ((attributes & FileAttributes.Directory) == 0)
                    {
                        error = "路径已存在但不是目录：" + current;
                        return false;
                    }
                }
                if (!IsWithinAuthorizedRoot(root, current) ||
                    !string.Equals(NormalizeDirectory(current), target, StringComparison.OrdinalIgnoreCase))
                {
                    error = "目录实际落点与预期不一致：" + target;
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool ValidateExistingSafeFile(string authorizedRoot, string directory, string filePath,
            out string error)
        {
            error = "";
            if (!ValidateExistingDirectoryChain(authorizedRoot, directory, false, out error)) return false;
            try
            {
                string normalizedDirectory = NormalizeDirectory(directory);
                string normalizedFile = NormalizeDirectory(filePath);
                if (!IsWithinAuthorizedRoot(authorizedRoot, normalizedFile) ||
                    !string.Equals(NormalizeDirectory(Path.GetDirectoryName(normalizedFile)),
                        normalizedDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    error = "文件路径不在已授权的批次目录内：" + filePath;
                    return false;
                }
                bool exists;
                FileAttributes attributes;
                if (!TryGetPathAttributes(normalizedFile, out exists, out attributes) || !exists)
                {
                    error = "文件不存在或无法确认：" + filePath;
                    return false;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    error = "文件路径是联接或符号链接：" + filePath;
                    return false;
                }
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    error = "文件路径实际是目录：" + filePath;
                    return false;
                }
                // Re-check the directory after observing the file to catch path swaps.
                return ValidateExistingDirectoryChain(authorizedRoot, directory, false, out error);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static FileStream CreateExclusiveFileInside(string authorizedRoot, string directory,
            string filePath, out string error)
        {
            error = "";
            try
            {
                if (!ValidateExistingDirectoryChain(authorizedRoot, directory, true, out error))
                    return null;
                string normalizedDirectory = NormalizeDirectory(directory);
                string normalizedFile = NormalizeDirectory(filePath);
                if (!IsWithinAuthorizedRoot(authorizedRoot, normalizedFile) ||
                    !string.Equals(NormalizeDirectory(Path.GetDirectoryName(normalizedFile)),
                        normalizedDirectory, StringComparison.OrdinalIgnoreCase))
                {
                    error = "目标文件不在已授权目录内：" + filePath;
                    return null;
                }
                bool exists;
                FileAttributes attributes;
                if (!TryGetPathAttributes(normalizedFile, out exists, out attributes))
                {
                    error = "无法确认目标文件是否已存在：" + normalizedFile;
                    return null;
                }
                if (exists)
                {
                    error = "目标文件已存在，已拒绝覆盖：" + normalizedFile;
                    return null;
                }
                FileStream stream = new FileStream(normalizedFile, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None);
                try
                {
                    if (!ValidateExistingSafeFile(authorizedRoot, directory, normalizedFile, out error))
                    {
                        stream.Dispose();
                        return null;
                    }
                }
                catch
                {
                    try { stream.Dispose(); } catch { }
                    throw;
                }
                return stream;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static string CreateSafeUniqueDirectory(string authorizedRoot, string parentDirectory,
            string namePrefix, out string error)
        {
            error = "";
            try
            {
                if (!ValidateExistingDirectoryChain(authorizedRoot, parentDirectory, true, out error))
                    return "";
                string safeName = (namePrefix ?? "").Trim();
                if (safeName.Length == 0 ||
                    safeName.IndexOf(Path.DirectorySeparatorChar) >= 0 ||
                    safeName.IndexOf(Path.AltDirectorySeparatorChar) >= 0 ||
                    safeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    error = "批次目录名称无效";
                    return "";
                }
                for (int attempt = 0; attempt < 1000; attempt++)
                {
                    string candidateName = attempt == 0 ? safeName
                        : safeName + "-" + (attempt + 1).ToString(CultureInfo.InvariantCulture);
                    string candidate = Path.Combine(parentDirectory, candidateName);
                    if (!IsWithinAuthorizedRoot(authorizedRoot, candidate))
                    {
                        error = "批次目录超出授权根：" + candidate;
                        return "";
                    }
                    bool exists;
                    FileAttributes attributes;
                    if (!TryGetPathAttributes(candidate, out exists, out attributes))
                    {
                        error = "无法确认批次目录是否已存在：" + candidate;
                        return "";
                    }
                    if (exists) continue;
                    try
                    {
                        Directory.CreateDirectory(candidate);
                    }
                    catch (IOException)
                    {
                        continue;
                    }
                    catch (Exception ex)
                    {
                        error = "无法创建批次目录：" + ex.Message;
                        return "";
                    }
                    // Re-check the actual landing path after creation.
                    if (!ValidateExistingDirectoryChain(authorizedRoot, candidate, false, out error))
                        return "";
                    if (!string.Equals(NormalizeDirectory(candidate),
                            NormalizeDirectory(Path.Combine(parentDirectory, candidateName)),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        error = "批次目录实际落点不一致：" + candidate;
                        return "";
                    }
                    return candidate;
                }
                error = "无法分配唯一的批次目录：" + safeName;
                return "";
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return "";
            }
        }

        private string ArchiveOriginalFile(string fileName, byte[] bytes)
        {
            try
            {
                string stamp = "migration-stale-" + DateTime.Now.ToString("yyyyMMdd-HHmmss",
                    CultureInfo.InvariantCulture);
                string error;
                string dir = CreateSafeUniqueDirectory(activeBase,
                    Path.Combine(activeBase, "Backups"), stamp, out error);
                if (string.IsNullOrWhiteSpace(dir)) return "";
                string path = Path.Combine(dir, fileName);
                byte[] data = bytes ?? new byte[0];
                using (FileStream stream = CreateExclusiveFileInside(activeBase, dir, path, out error))
                {
                    if (stream == null) return "";
                    // Check again immediately before writing into the exclusive file.
                    if (!ValidateExistingSafeFile(activeBase, dir, path, out error)) return "";
                    stream.Write(data, 0, data.Length);
                    stream.Flush(true);
                }
                if (!ValidateExistingSafeFile(activeBase, dir, path, out error)) return "";
                if (!string.Equals(ComputeSha256(path), ComputeSha256Bytes(data),
                        StringComparison.OrdinalIgnoreCase))
                {
                    // Keep the verified batch directory for inspection; never clean up paths blindly.
                    return "";
                }
                return path;
            }
            catch
            {
                return "";
            }
        }

        private static bool IsEmptyFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                return new FileInfo(path).Length == 0;
            }
            catch
            {
                return false;
            }
        }

        private static bool PathIsReparsePoint(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return true;
            try
            {
                if (File.Exists(path))
                {
                    FileAttributes attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) return true;
                }
                string parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                {
                    FileAttributes parentAttributes = File.GetAttributes(parent);
                    if ((parentAttributes & FileAttributes.ReparsePoint) != 0) return true;
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static bool ContainsReparsePoint(string baseDirectory, string folder, string fileName)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory)) return true;
            try
            {
                if (Directory.Exists(baseDirectory))
                {
                    FileAttributes baseAttributes = File.GetAttributes(baseDirectory);
                    if ((baseAttributes & FileAttributes.ReparsePoint) != 0) return true;
                }
                if (!string.IsNullOrWhiteSpace(folder))
                {
                    string targetFolder = Path.Combine(baseDirectory, folder);
                    if (Directory.Exists(targetFolder))
                    {
                        FileAttributes folderAttributes = File.GetAttributes(targetFolder);
                        if ((folderAttributes & FileAttributes.ReparsePoint) != 0) return true;
                    }
                }
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    string file = string.IsNullOrWhiteSpace(folder)
                        ? Path.Combine(baseDirectory, fileName)
                        : Path.Combine(Path.Combine(baseDirectory, folder), fileName);
                    if (File.Exists(file))
                    {
                        FileAttributes fileAttributes = File.GetAttributes(file);
                        if ((fileAttributes & FileAttributes.ReparsePoint) != 0) return true;
                    }
                }
                return false;
            }
            catch
            {
                return true;
            }
        }

        private void PrepareNonInstalledLocked()
        {
            SetLegacyPathsLocked(true);
        }

        private void SetLegacyPathsLocked(bool includeNewFallbackRead)
        {
            bool rootWritable = CanWrite(RootDirectory, false);
            foreach (StorageDescriptor descriptor in Descriptors)
            {
                string newPath = Path.Combine(RootDirectory, descriptor.Folder, descriptor.Name);
                string legacyPrimary = Path.Combine(RootDirectory, descriptor.Name);
                string legacyFallback = Path.Combine(LegacyFallbackDirectory, descriptor.Name);
                string legacyRead = ChooseLegacyReadPath(legacyPrimary, legacyFallback, rootWritable);
                string legacyWrite = descriptor.Name == "run_history.json"
                    ? Path.Combine(rootWritable ? RootDirectory : LegacyFallbackDirectory,
                        "run_history.json")
                    : (rootWritable ? legacyPrimary : legacyFallback);

                string read = legacyRead;
                if (includeNewFallbackRead && !File.Exists(legacyRead) &&
                    File.Exists(newPath))
                {
                    read = newPath;
                }
                string write = legacyWrite;
                if (includeNewFallbackRead && File.Exists(newPath) &&
                    !File.Exists(legacyRead))
                {
                    write = newPath;
                }
                // Never create Config/Data/Logs for portable/unknown copies.
                if (string.Equals(read, newPath) && !File.Exists(newPath))
                    read = legacyRead;
                if (string.Equals(write, newPath) && !File.Exists(newPath))
                    write = legacyWrite;
                readPaths[descriptor.Name] = read;
                writePaths[descriptor.Name] = write;
                if (descriptor.Name == "run_history.json") historyPath = read;
                if (descriptor.Name == "control_error.log") errorLogPath = write;
            }
        }

        private string ChooseLegacyReadPath(string primary, string fallback, bool rootWritable)
        {
            bool primaryExists = File.Exists(primary);
            bool fallbackExists = File.Exists(fallback);
            if (rootWritable)
            {
                return primaryExists || !fallbackExists ? primary : fallback;
            }
            return fallbackExists ? fallback : primary;
        }

        private void SetInstalledPathsLocked()
        {
            foreach (StorageDescriptor descriptor in Descriptors)
            {
                string read;
                string write;
                ResolveInstalledPathsLocked(descriptor, out read, out write);
                readPaths[descriptor.Name] = read ?? "";
                writePaths[descriptor.Name] = write ?? "";
                if (descriptor.Name == "run_history.json")
                    historyPath = string.IsNullOrEmpty(write) ? (read ?? "") : write;
                if (descriptor.Name == "control_error.log")
                    errorLogPath = string.IsNullOrEmpty(write) ? (read ?? "") : write;
            }
        }

        private void ResolveInstalledPathsLocked(StorageDescriptor descriptor,
            out string readPath, out string writePath)
        {
            readPath = "";
            writePath = "";
            LauncherStorageFileState entry = null;
            if (state != null && state.Files != null)
                state.Files.TryGetValue(descriptor.Name, out entry);
            string destination = ActiveFilePath(descriptor);
            bool destSafe = !ContainsReparsePoint(activeBase, descriptor.Folder, descriptor.Name);
            bool destExists = destSafe && File.Exists(destination);
            bool destValid = destExists && ValidateFile(destination, descriptor);
            string status = entry != null && entry.Status != null ? entry.Status : "";
            bool conflict;
            LegacySource source = GetLegacySource(descriptor.Name, out conflict);
            string legacyPath = source != null ? (source.Path ?? "") : "";
            bool legacyValid = !string.IsNullOrEmpty(legacyPath) &&
                File.Exists(legacyPath) && !PathIsReparsePoint(legacyPath) &&
                ValidateFile(legacyPath, descriptor);

            if (string.Equals(status, "MissingAfterMigration", StringComparison.OrdinalIgnoreCase))
            {
                if (destSafe)
                {
                    readPath = destination;
                    writePath = destination;
                }
                return;
            }
            if (string.Equals(status, "UnsafeDestination", StringComparison.OrdinalIgnoreCase))
            {
                if (legacyValid)
                {
                    readPath = legacyPath;
                    writePath = legacyPath;
                }
                return;
            }
            if (string.Equals(status, "SourceCorrupt", StringComparison.OrdinalIgnoreCase))
            {
                if (destValid)
                {
                    readPath = destination;
                    writePath = destination;
                }
                return;
            }
            if (string.Equals(status, "DestinationCorrupt", StringComparison.OrdinalIgnoreCase))
            {
                if (legacyValid && !PathIsReparsePoint(legacyPath))
                {
                    readPath = legacyPath;
                    writePath = legacyPath;
                }
                return;
            }
            if (string.Equals(status, "Conflict", StringComparison.OrdinalIgnoreCase))
            {
                if (legacyValid)
                {
                    readPath = legacyPath;
                    writePath = legacyPath;
                }
                else if (destValid)
                {
                    readPath = destination;
                    writePath = destination;
                }
                return;
            }
            if (string.Equals(status, "Failed", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "Unpersisted", StringComparison.OrdinalIgnoreCase))
            {
                if (legacyValid)
                {
                    readPath = legacyPath;
                    writePath = legacyPath;
                }
                else if (destValid)
                {
                    readPath = destination;
                    writePath = destination;
                }
                return;
            }
            if (destValid || (destSafe && !destExists))
            {
                readPath = destination;
                writePath = destination;
                return;
            }
            if (legacyValid)
            {
                readPath = legacyPath;
                writePath = legacyPath;
            }
        }

        private string ActiveFilePath(StorageDescriptor descriptor)
        {
            return Path.Combine(activeBase, descriptor.Folder, descriptor.Name);
        }

        private StorageDescriptor DescriptorFor(string name)
        {
            foreach (StorageDescriptor descriptor in Descriptors)
            {
                if (string.Equals(descriptor.Name, name, StringComparison.OrdinalIgnoreCase))
                    return descriptor;
            }
            return null;
        }

        private bool ValidateFile(string path, StorageDescriptor descriptor)
        {
            if (!File.Exists(path)) return false;
            try
            {
                byte[] bytes = ReadAllBytesShared(path);
                return ValidateBytes(bytes, descriptor);
            }
            catch
            {
                return false;
            }
        }

        private static bool ValidateBytes(byte[] bytes, StorageDescriptor descriptor)
        {
            if (descriptor.Kind == "history")
            {
                if (bytes == null) return false;
                string ignoredError;
                string raw = DecodeStrictText(bytes, out ignoredError);
                if (raw == null) return false;
                return RunHistoryStore.ValidateSerializedHistory(raw);
            }
            if (descriptor.Kind == "ini")
            {
                return ValidateIniBytes(bytes);
            }
            // control_error.log is a plain append log; it must at least be readable.
            return bytes != null;
        }

        internal static bool ValidateIniBytes(byte[] bytes)
        {
            if (bytes == null) return false;
            if (bytes.Length == 0) return true;
            string decodeError;
            string text = DecodeStrictText(bytes, out decodeError);
            if (text == null) return false;
            if (text.IndexOf('\0') >= 0) return false;
            string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            bool hasKey = false;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                int split = line.IndexOf('=');
                if (split <= 0) return false;
                string key = line.Substring(0, split).Trim();
                if (key.Length == 0) return false;
                hasKey = true;
            }
            return hasKey || AllCommentOrEmpty(lines);
        }

        private static bool AllCommentOrEmpty(string[] lines)
        {
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
                return false;
            }
            return true;
        }

        private static string DecodeStrictText(byte[] bytes, out string error)
        {
            error = "";
            try
            {
                if (bytes == null) return null;
                if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
                {
                    return new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3);
                }
                if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
                {
                    return new UnicodeEncoding(false, false, true).GetString(bytes, 2, bytes.Length - 2);
                }
                if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
                {
                    return new UnicodeEncoding(true, false, true).GetString(bytes, 2, bytes.Length - 2);
                }
                string text = new UTF8Encoding(false, true).GetString(bytes);
                if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
                return text;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private void AddSeriousWarning(string message)
        {
            warnings.Add(message);
            if (string.IsNullOrWhiteSpace(startupNotice))
            {
                startupNotice = "检测到旧版或新版数据文件异常，原始文件已完整保留。\n\n" +
                    message + "\n\n请先备份原文件后再处理；本次启动不会用空数据覆盖它。";
            }
        }

        private void CleanupOwnTempFilesLocked()
        {
            if (degradedReadOnly) return;
            foreach (StorageDescriptor descriptor in Descriptors)
            {
                if (ContainsReparsePoint(activeBase, descriptor.Folder, "")) continue;
                string folder = Path.Combine(activeBase, descriptor.Folder);
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    foreach (string tmp in Directory.GetFiles(folder,
                        descriptor.Name + TempMarker + "*.tmp"))
                    {
                        try { File.Delete(tmp); } catch { }
                    }
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// Called after the new UI has started normally. Only legacy files in
        /// the install root with a recorded migration and unchanged SHA-256 are
        /// removed. Legacy fallback files and modified files are always kept.
        /// </summary>
        internal bool ConfirmFirstRunHealthy()
        {
            Prepare();
            Mutex mutex;
            bool acquired;
            EnterOperationLock(out mutex, out acquired);
            if (mutex == null || !acquired)
            {
                ExitOperationLock(mutex, acquired);
                return false;
            }
            try
            {
                if (TestHook != null) TestHook("confirm-enter");
                lock (gate)
                {
                    if (InstallState != LauncherInstallationState.Installed ||
                        degradedReadOnly || state == null || state.Files == null ||
                        migrationLockFailed || stateWriteFailed || activeFallback ||
                        string.IsNullOrWhiteSpace(activeBase))
                    {
                        return false;
                    }
                    if (ContainsReparsePoint(activeBase, "", ""))
                    {
                        warnings.Add("新版数据目录包含重解析点，已保守跳过旧文件清理。");
                        return false;
                    }
                    string statePath = Path.Combine(activeBase, "Config", StateFileName);
                    string stateReadError;
                    LauncherStorageState persisted = LoadState(statePath, out stateReadError);
                    if (persisted == null)
                    {
                        warnings.Add("迁移状态尚未可靠持久化（" + stateReadError +
                            "），已保留根目录旧文件，本次不清理。");
                        return false;
                    }
                    persisted = ValidateStateForRoot(persisted);
                    if (persisted == null ||
                        !string.Equals(persisted.ActiveLocation, "primary",
                            StringComparison.OrdinalIgnoreCase) ||
                        persisted.Generation != stateGeneration)
                    {
                        warnings.Add("已持久化的迁移状态与当前状态不一致，已保留根目录旧文件，本次不清理。");
                        return false;
                    }
                    bool changed = false;
                    foreach (StorageDescriptor descriptor in Descriptors)
                    {
                        LauncherStorageFileState entry;
                        if (!state.Files.TryGetValue(descriptor.Name, out entry) || entry == null)
                            continue;
                        if (entry.Cleaned) continue;
                        if (!string.Equals(entry.Status, "Migrated", StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(entry.SourceKind, "root", StringComparison.OrdinalIgnoreCase) ||
                            string.IsNullOrWhiteSpace(entry.SourceSha256) ||
                            entry.Conflict)
                        {
                            continue;
                        }
                        LauncherStorageFileState persistedEntry;
                        if (persisted.Files == null ||
                            !persisted.Files.TryGetValue(descriptor.Name, out persistedEntry) ||
                            persistedEntry == null ||
                            persistedEntry.Cleaned ||
                            persistedEntry.Conflict ||
                            !string.Equals(persistedEntry.Status, "Migrated", StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(persistedEntry.SourceKind, "root", StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(persistedEntry.SourceSha256, entry.SourceSha256,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            warnings.Add(descriptor.Name + " 的迁移状态未按预期持久化，已保留根目录旧文件。");
                            continue;
                        }
                        bool conflictNow;
                        GetLegacySource(descriptor.Name, out conflictNow);
                        if (conflictNow)
                        {
                            warnings.Add(descriptor.Name + " 当前旧版根目录与回退目录仍存在不同内容，暂不清理根目录旧文件。");
                            continue;
                        }
                        if (ContainsReparsePoint(activeBase, descriptor.Folder, descriptor.Name))
                        {
                            warnings.Add(descriptor.Name + " 的新版目标路径包含重解析点，已保留根目录旧文件。");
                            continue;
                        }
                        string destination = ActiveFilePath(descriptor);
                        if (!ValidateFile(destination, descriptor))
                        {
                            warnings.Add(descriptor.Name + " 新版目标文件不可用，已保留根目录旧文件。");
                            continue;
                        }
                        string source = Path.Combine(RootDirectory, descriptor.Name);
                        if (PathIsReparsePoint(source))
                        {
                            warnings.Add(descriptor.Name + " 的根目录旧文件路径不安全（重解析点），已保留原件。");
                            continue;
                        }
                        if (!File.Exists(source))
                        {
                            string missingTargetHash = ComputeSha256OrEmpty(destination);
                            if (string.Equals(missingTargetHash, entry.SourceSha256,
                                    StringComparison.OrdinalIgnoreCase))
                            {
                                entry.Cleaned = true;
                                changed = true;
                            }
                            else
                            {
                                warnings.Add(descriptor.Name + " 新版目标内容与迁移记录不一致，未标记旧文件已清理。");
                            }
                            continue;
                        }
                        string targetHash = ComputeSha256OrEmpty(destination);
                        if (!string.Equals(targetHash, entry.SourceSha256,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            warnings.Add(descriptor.Name + " 的新版目标文件在迁移后被修改，已保留根目录旧文件、未删除。");
                            continue;
                        }
                        string currentHash = ComputeSha256OrEmpty(source);
                        if (!string.Equals(currentHash, entry.SourceSha256,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            warnings.Add(descriptor.Name + " 的根目录旧文件在迁移后被修改，已保留、未删除。");
                            continue;
                        }
                        LauncherStorageState recheck = LoadState(statePath, out stateReadError);
                        if (recheck == null || recheck.Files == null)
                        {
                            warnings.Add(descriptor.Name + " 删除前无法重新读取持久化迁移状态，已保留根目录旧文件。");
                            continue;
                        }
                        LauncherStorageFileState recheckEntry;
                        if (!recheck.Files.TryGetValue(descriptor.Name, out recheckEntry) ||
                            recheckEntry == null || recheckEntry.Cleaned ||
                            !string.Equals(recheckEntry.Status, "Migrated",
                                StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(recheckEntry.SourceSha256, entry.SourceSha256,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            warnings.Add(descriptor.Name + " 删除前持久化迁移状态发生不一致，已保留根目录旧文件。");
                            continue;
                        }
                        try
                        {
                            if (TestHook != null) TestHook("cleanup-delete:" + descriptor.Name);
                            File.Delete(source);
                            entry.Cleaned = true;
                            changed = true;
                        }
                        catch (Exception ex)
                        {
                            warnings.Add(descriptor.Name + " 的根目录旧文件暂时无法整理：" + ex.Message);
                        }
                    }
                    if (changed)
                    {
                        if (!SaveStateLocked())
                        {
                            warnings.Add("根目录旧文件已按校验结果整理，但更新清理状态失败；下次启动会重新核验，不会删除被修改的文件。");
                            return false;
                        }
                        pendingUndo.Clear();
                    }
                    return changed;
                }
            }
            finally
            {
                ExitOperationLock(mutex, acquired);
            }
        }

        internal bool AppendErrorLog(string line, out string actualPath)
        {
            Prepare();
            lock (gate)
            {
                string primary = errorLogPath;
                if (TryAppendText(primary, line))
                {
                    actualPath = primary;
                    return true;
                }
                string fallback;
                if (IsInstalled() && !activeFallback && !string.IsNullOrWhiteSpace(isolatedFallbackDirectory))
                {
                    fallback = Path.Combine(isolatedFallbackDirectory, "Logs", "control_error.log");
                }
                else if (IsInstalled())
                {
                    fallback = Path.Combine(tempFallbackDirectory, "Logs", "control_error.log");
                }
                else
                {
                    fallback = Path.Combine(LegacyFallbackDirectory, "control_error.log");
                    if (string.Equals(fallback, primary, StringComparison.OrdinalIgnoreCase))
                    {
                        fallback = Path.Combine(Path.GetTempPath(), "Basalt", "control_error.log");
                    }
                }
                if (TryAppendText(fallback, line))
                {
                    errorLogPath = fallback;
                    actualPath = fallback;
                    return true;
                }
                actualPath = "";
                return false;
            }
        }

        private bool TryAppendText(string path, string line)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return false;
                if (PathIsReparsePoint(path)) return false;
                if (TestHook != null) TestHook("error-log:" + path);
                string folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(folder)) Directory.CreateDirectory(folder);
                byte[] bytes = new UTF8Encoding(false).GetBytes(line ?? "");
                using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool IsInstalled()
        {
            return InstallState == LauncherInstallationState.Installed;
        }

        /// <summary>
        /// Prepares the legacy root (or old fallback when root is read-only) so
        /// an older launcher can read the latest data after a downgrade. Files
        /// already present with different content are never overwritten; the
        /// newest new-layout copy is preserved under Backups instead.
        /// </summary>
        internal LauncherStorageRollbackReport PrepareLegacyRollback()
        {
            Prepare();
            Mutex mutex;
            bool acquired;
            EnterOperationLock(out mutex, out acquired);
            if (mutex == null || !acquired)
            {
                ExitOperationLock(mutex, acquired);
                return new LauncherStorageRollbackReport
                {
                    Success = false,
                    Error = "无法获取数据迁移锁，请关闭正在运行的实例后重试。"
                };
            }
            try
            {
                lock (gate)
                {
                    var report = new LauncherStorageRollbackReport();
                    if (!IsInstalled())
                    {
                        report.Error = "仅安装版使用新数据目录，便携版不需要回滚数据位置。";
                        return report;
                    }
                    if (migrationLockFailed)
                    {
                        report.Error = "数据目录锁定失败，本次未迁移且未改动旧版位置，无需也无法生成回滚副本。";
                        return report;
                    }
                    if (degradedReadOnly)
                    {
                        report.Error = "当前数据目录处于迁移降级保护状态（禁止迁移与自动清理，正常保存仍使用已验证的旧有效位置），无法安全准备回滚，请先重启完成迁移。";
                        return report;
                    }
                    bool rootWritable = CanWrite(RootDirectory, false);
                    string legacyBase = rootWritable ? RootDirectory : LegacyFallbackDirectory;
                    DateTime now = DateTime.Now;
                    string reportBase = legacyBase;
                    string pathError;
                    string reportDir = CreateSafeUniqueDirectory(reportBase,
                        Path.Combine(reportBase, "Backups"),
                        "rollback-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture),
                        out pathError);
                    if (string.IsNullOrWhiteSpace(reportDir))
                    {
                        report.Success = false;
                        report.Error = "回滚报告与备份位置不安全或无法创建（可能包含 junction/symlink、不是普通目录或被占用），已在恢复任何文件前停止：" + pathError;
                        return report;
                    }
                    string reportPath = Path.Combine(reportDir, "report.txt");
                    FileStream reportStream = CreateExclusiveFileInside(reportBase, reportDir,
                        reportPath, out pathError);
                    if (reportStream == null)
                    {
                        report.Success = false;
                        report.Error = "无法独占创建本次回滚报告文件，已在恢复任何文件前停止：" + pathError;
                        return report;
                    }
                    report.ReportPath = reportPath;
                    bool anyFailure = false;
                    Exception reportError = null;
                    try
                    {
                        foreach (StorageDescriptor descriptor in Descriptors)
                        {
                            if (descriptor.Kind == "log") continue;
                            var item = new LauncherStorageRollbackItem { FileName = descriptor.Name };
                            string source = ActiveFilePath(descriptor);
                            if (ContainsReparsePoint(activeBase, descriptor.Folder, descriptor.Name) ||
                                ContainsReparsePoint(legacyBase, "", descriptor.Name))
                            {
                                anyFailure = true;
                                item.Result = "失败（路径安全检查未通过）";
                                item.Detail = "源或目标路径包含重解析点或无法验证，已跳过该文件";
                                report.Items.Add(item);
                                continue;
                            }
                            if (!File.Exists(source))
                            {
                                item.Result = "无需恢复（新版数据不存在）";
                                item.Detail = source;
                                report.Items.Add(item);
                                continue;
                            }
                            if (!ValidateFile(source, descriptor))
                            {
                                item.Result = "新版数据无效，未写入旧版位置";
                                item.Detail = source;
                                anyFailure = true;
                                report.Items.Add(item);
                                continue;
                            }
                            string target = Path.Combine(legacyBase, descriptor.Name);
                            try
                            {
                                if (File.Exists(target))
                                {
                                    if (string.Equals(ComputeSha256(source), ComputeSha256(target),
                                            StringComparison.OrdinalIgnoreCase))
                                    {
                                        item.Result = "已在旧版位置且内容一致";
                                    }
                                    else
                                    {
                                        string saved = Path.Combine(reportDir, descriptor.Name);
                                        byte[] latest = ReadAllBytesShared(source);
                                        string backupError;
                                        using (FileStream stream = CreateExclusiveFileInside(reportBase,
                                            reportDir, saved, out backupError))
                                        {
                                            if (stream == null)
                                                throw new IOException("无法独占创建冲突备份：" + backupError);
                                            if (!ValidateExistingSafeFile(reportBase, reportDir, saved,
                                                    out backupError))
                                                throw new IOException("冲突备份路径复验失败：" + backupError);
                                            stream.Write(latest, 0, latest.Length);
                                            stream.Flush(true);
                                        }
                                        if (!ValidateExistingSafeFile(reportBase, reportDir, saved,
                                                out backupError))
                                            throw new IOException("冲突备份落点复验失败：" + backupError);
                                        if (!string.Equals(ComputeSha256(saved),
                                                ComputeSha256Bytes(latest),
                                                StringComparison.OrdinalIgnoreCase))
                                        {
                                            throw new IOException("冲突备份文件回读哈希不一致：" + saved);
                                        }
                                        item.Result = "检测到旧版位置已有不同文件，未覆盖；最新新版数据已保全";
                                        item.Detail = saved;
                                    }
                                }
                                else
                                {
                                    string error;
                                    if (!AtomicCopyValidated(source, target, descriptor,
                                        "rollback:" + descriptor.Name, out error))
                                    {
                                        item.Result = "复制失败";
                                        item.Detail = error;
                                        anyFailure = true;
                                    }
                                    else
                                    {
                                        item.Result = "已恢复到旧版可读位置";
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                item.Result = "失败";
                                item.Detail = ex.Message;
                                anyFailure = true;
                            }
                            report.Items.Add(item);
                        }
                        report.Success = !anyFailure;
                        if (anyFailure)
                        {
                            report.Error = "至少一项回滚准备失败或新版源文件无效，请检查报告明细。";
                        }
                        var text = new StringBuilder();
                        text.AppendLine("Basalt 控制台 旧版回滚准备报告");
                        text.AppendLine("生成时间：" + now.ToString("yyyy-MM-dd HH:mm:ss",
                            CultureInfo.InvariantCulture));
                        text.AppendLine("安装目录：" + RootDirectory);
                        text.AppendLine("旧版读取位置：" + legacyBase);
                        text.AppendLine("结果：" + (report.Success ? "成功" : "存在失败或警告"));
                        if (report.Error.Length > 0) text.AppendLine("说明：" + report.Error);
                        text.AppendLine();
                        foreach (LauncherStorageRollbackItem item in report.Items)
                        {
                            text.AppendLine("文件：" + item.FileName);
                            text.AppendLine("  结果：" + item.Result);
                            if (!string.IsNullOrWhiteSpace(item.Detail))
                                text.AppendLine("  详情：" + item.Detail);
                        }
                        text.AppendLine();
                        text.AppendLine("文件归属与恢复验证：");
                        text.AppendLine("1. 旧版程序只读取安装根目录或旧用户回退目录中的同名文件，不读取 Config/Data。");
                        text.AppendLine("2. 结果为“已恢复到旧版可读位置”或“已在旧版位置且内容一致”的文件，旧版可直接读取到最新新版内容。");
                        text.AppendLine("3. 结果为“检测到旧版位置已有不同文件，未覆盖；最新新版数据已保全”时，旧版仍读取原来的冲突文件（不是新值）；");
                        text.AppendLine("   最新新版副本保存在本报告同目录的文件中，请先备份并人工核对，再决定是否替换旧位置文件。");
                        text.AppendLine("4. 重解析点（junction/symlink）路径会被保守跳过，不会写入。");
                        text.AppendLine("报告结束：以上为本次命令的完整结果。");
                        byte[] reportBytes = new UTF8Encoding(true).GetBytes(text.ToString());
                        try
                        {
                            if (TestHook != null) TestHook("rollback:report-before-write");
                            if (!ValidateExistingSafeFile(reportBase, reportDir, reportPath, out pathError))
                                throw new IOException("报告路径写入前复验失败：" + pathError);
                            reportStream.Write(reportBytes, 0, reportBytes.Length);
                            if (TestHook != null) TestHook("rollback:report-before-flush");
                            reportStream.Flush(true);
                            if (TestHook != null) TestHook("rollback:report-before-close");
                        }
                        catch (Exception ex)
                        {
                            reportError = ex;
                        }
                        finally
                        {
                            if (reportStream != null)
                            {
                                try { reportStream.Dispose(); }
                                catch (Exception ex)
                                {
                                    if (reportError == null)
                                        reportError = ex;
                                    else
                                        reportError = new IOException(reportError.Message +
                                            "；关闭报告失败：" + ex.Message, reportError);
                                }
                                reportStream = null;
                            }
                        }
                        if (reportError == null)
                        {
                            try
                            {
                                if (TestHook != null) TestHook("rollback:report-before-readback");
                                if (!ValidateExistingSafeFile(reportBase, reportDir, reportPath, out pathError))
                                    throw new IOException("报告回读前路径复验失败：" + pathError);
                                byte[] readback = File.ReadAllBytes(reportPath);
                                if (!ByteArraysEqual(readback, reportBytes))
                                    throw new IOException("回读内容与写入内容不一致");
                                if (TestHook != null) TestHook("rollback:report-after-readback");
                            }
                            catch (Exception ex)
                            {
                                reportError = ex;
                            }
                        }
                        if (reportError != null)
                        {
                            report.Success = false;
                            report.Error = "回滚准备报告写入、刷新、关闭或回读失败（" +
                                reportError.Message + "）。本次回滚文件可能已部分处理，不能按成功降级；" +
                                "请核对旧版读取位置、新版源文件和本次占位报告：" + reportPath;
                        }
                        return report;
                    }
                    catch (Exception ex)
                    {
                        report.Success = false;
                        report.Error = "回滚准备中断（文件可能已部分处理）：" + ex.Message;
                        return report;
                    }
                    finally
                    {
                        if (reportStream != null)
                        {
                            try { reportStream.Dispose(); } catch { }
                        }
                    }
                }
            }
            finally
            {
                ExitOperationLock(mutex, acquired);
            }
        }

        private static bool ByteArraysEqual(byte[] left, byte[] right)
        {
            if (ReferenceEquals(left, right)) return true;
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
            {
                if (left[i] != right[i]) return false;
            }
            return true;
        }

        private static byte[] ReadAllBytesShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    memory.Write(buffer, 0, read);
                }
                return memory.ToArray();
            }
        }

        private static string ComputeSha256(string path)
        {
            return ComputeSha256Bytes(ReadAllBytesShared(path));
        }

        private static string ComputeSha256OrEmpty(string path)
        {
            try
            {
                if (!File.Exists(path)) return "";
                return ComputeSha256(path);
            }
            catch
            {
                return "";
            }
        }

        private static string ComputeSha256Bytes(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes ?? new byte[0]);
                var text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    text.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return text.ToString();
            }
        }

        private static string ShortHash(string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? "");
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(bytes);
                var builder = new StringBuilder();
                for (int i = 0; i < 8 && i < hash.Length; i++)
                    builder.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return builder.ToString();
            }
        }

        internal static string NormalizeDirectory(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            try
            {
                string full = Path.GetFullPath(raw.Trim().Trim('"'));
                if (full.Length > 3)
                    full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return full;
            }
            catch
            {
                return raw;
            }
        }

        private bool CanWrite(string directory, bool create)
        {
            if (string.IsNullOrWhiteSpace(directory)) return false;
            if (canWriteDirectory != null)
            {
                try
                {
                    if (create && !Directory.Exists(directory))
                    {
                        try { Directory.CreateDirectory(directory); } catch { return false; }
                    }
                    return canWriteDirectory(directory);
                }
                catch
                {
                    return false;
                }
            }
            return CanWriteDirectoryActual(directory, create);
        }

        private static bool CanWriteDirectoryActual(string directory, bool create)
        {
            try
            {
                if (!Directory.Exists(directory))
                {
                    if (!create) return false;
                    Directory.CreateDirectory(directory);
                }
                string probe = Path.Combine(directory,
                    ".basalt-write-probe-" + Guid.NewGuid().ToString("N"));
                try
                {
                    using (var stream = new FileStream(probe, FileMode.CreateNew,
                        FileAccess.Write, FileShare.None))
                    {
                    }
                }
                finally
                {
                    try { if (File.Exists(probe)) File.Delete(probe); } catch { }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool CanWriteFileActual(string file)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(file)) return false;
                if (File.Exists(file))
                {
                    using (new FileStream(file, FileMode.Open, FileAccess.Write,
                        FileShare.ReadWrite))
                    {
                    }
                }
                string directory = Path.GetDirectoryName(file);
                if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                    return false;
                string probe = file + "." + Guid.NewGuid().ToString("N") + ".probe";
                try
                {
                    using (new FileStream(probe, FileMode.CreateNew,
                        FileAccess.Write, FileShare.None))
                    {
                    }
                }
                finally
                {
                    try { if (File.Exists(probe)) File.Delete(probe); } catch { }
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool CanWriteActual(string file)
        {
            return CanWriteFileActual(file);
        }
    }
}
