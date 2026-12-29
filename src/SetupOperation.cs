using System;
using System.Threading;

namespace BasaltLauncher
{
    /// <summary>
    /// Cancellation and pause state for one wizard install run. Pausing
    /// cancels the active download (the partial file is kept by the
    /// downloader) and marks the run as paused so the wizard can offer
    /// "继续" instead of treating it as a failure.
    /// </summary>
    internal sealed class SetupOperation : IDisposable
    {
        private readonly CancellationTokenSource source = new CancellationTokenSource();

        internal CancellationTokenSource TokenSource
        {
            get { return source; }
        }

        internal CancellationToken Token
        {
            get { return source.Token; }
        }

        internal bool Paused { get; private set; }

        internal bool Canceled { get; private set; }

        internal void Pause()
        {
            if (Paused || Canceled) return;
            Paused = true;
            try { source.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        internal void Cancel()
        {
            if (Canceled) return;
            Canceled = true;
            Paused = false;
            try { source.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            source.Dispose();
        }
    }
}
