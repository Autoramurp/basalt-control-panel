using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace BasaltLauncher
{
    /// <summary>Result of one service start attempt.</summary>
    internal enum StartupOutcome
    {
        Ready,
        Cancelled,
        Failed
    }

    /// <summary>Display phase of one startup attempt; independent from UI locale.</summary>
    internal enum StartupPhase
    {
        None,
        Preflight,
        Launch,
        Load,
        Ready,
        Cancelled,
        Failed
    }

    /// <summary>
    /// State for exactly one start attempt. Cancellation is accepted only while
    /// this attempt is still cancelable; committing readiness or starting a
    /// rollback closes the window atomically. A new attempt never inherits a
    /// previous attempt's cancellation request.
    /// </summary>
    internal sealed class StartupAttempt
    {
        private static int nextId;
        private readonly object gate = new object();
        private bool cancelRequested;
        private bool cancelAccepted;
        private bool cancelable;
        private bool committed;
        private bool finished;
        private bool cleanupFailed;
        private Process ownedProcess;
        private string ownedLanKeyPath;
        private int portBeforeStart;
        private readonly Stopwatch clock = Stopwatch.StartNew();

        internal int Id { get; private set; }
        internal TimeSpan Elapsed { get { return clock.Elapsed; } }
        internal bool AllowCancel { get; private set; }
        internal bool IsCancelable
        {
            get
            {
                lock (gate)
                {
                    return cancelable && !cancelRequested && !committed && !finished;
                }
            }
        }
        internal bool CancellationRequested
        {
            get { lock (gate) { return cancelRequested; } }
        }
        internal bool CancellationAccepted
        {
            get { lock (gate) { return cancelAccepted; } }
        }
        internal bool WasCommitted
        {
            get { lock (gate) { return committed; } }
        }
        internal bool CleanupFailed
        {
            get { lock (gate) { return cleanupFailed; } }
        }
        internal string OwnedLanKeyPath
        {
            get { lock (gate) { return ownedLanKeyPath; } }
        }

        internal StartupAttempt(bool allowCancel)
        {
            Id = Interlocked.Increment(ref nextId);
            AllowCancel = allowCancel;
            cancelable = allowCancel;
        }

        /// <summary>User asked to cancel this attempt. Only the first request in the cancelable window wins.</summary>
        internal bool RequestCancel()
        {
            lock (gate)
            {
                if (!cancelable || cancelRequested || committed || finished) return false;
                cancelRequested = true;
                cancelable = false;
                return true;
            }
        }

        /// <summary>Accept a pending request. Returns false after commit/finish or when nothing was requested.</summary>
        internal bool TryAcceptCancel()
        {
            lock (gate)
            {
                if (!cancelRequested || cancelAccepted || committed || finished) return false;
                cancelAccepted = true;
                cancelable = false;
                return true;
            }
        }

        /// <summary>Atomically enter commit. Fails if cancellation was requested before this point.</summary>
        internal bool TryBeginCommit()
        {
            lock (gate)
            {
                if (cancelRequested || finished) return false;
                committed = true;
                cancelable = false;
                return true;
            }
        }

        /// <summary>Close the cancel window without committing (e.g. entering rollback or failure cleanup).</summary>
        internal void CloseCancelWindow()
        {
            lock (gate)
            {
                cancelable = false;
            }
        }

        internal void Finish()
        {
            lock (gate)
            {
                finished = true;
                cancelable = false;
            }
        }

        internal void RecordPortBeforeStart(int port)
        {
            lock (gate)
            {
                portBeforeStart = port;
            }
        }

        internal int PortBeforeStart
        {
            get { lock (gate) { return portBeforeStart; } }
        }

        internal void AttachLaunch(Process process, string lanKeyPath)
        {
            lock (gate)
            {
                ownedProcess = process;
                ownedLanKeyPath = string.IsNullOrWhiteSpace(lanKeyPath) ? null : lanKeyPath;
            }
        }

        internal Process PeekOwnedProcess()
        {
            lock (gate)
            {
                return ownedProcess;
            }
        }

        internal Process DetachOwnedProcess()
        {
            lock (gate)
            {
                Process process = ownedProcess;
                ownedProcess = null;
                return process;
            }
        }

        internal string DetachOwnedLanKeyPath()
        {
            lock (gate)
            {
                string path = ownedLanKeyPath;
                ownedLanKeyPath = null;
                return path;
            }
        }

        internal void MarkCleanupFailed()
        {
            lock (gate)
            {
                cleanupFailed = true;
            }
        }
    }

    /// <summary>Result of the GPU/model preflight phase for one start attempt.</summary>
    internal sealed class StartupPreflightResult
    {
        internal BasaltModelInfo LaunchInfo { get; private set; }
        internal List<int> Cards { get; private set; }
        internal List<int> LaunchCards { get; private set; }
        internal bool Ready { get; private set; }
        internal string Message { get; private set; }
        internal int PeerReserve { get; private set; }

        internal StartupPreflightResult(BasaltModelInfo launchInfo, List<int> cards,
            List<int> launchCards, bool ready, string message, int peerReserve)
        {
            LaunchInfo = launchInfo;
            Cards = cards ?? new List<int>();
            LaunchCards = launchCards ?? new List<int>();
            Ready = ready;
            Message = message;
            PeerReserve = peerReserve;
        }
    }
}