using System;
using System.Threading;
using System.Threading.Tasks;
using Convai.Editor.ConfigurationWindow.Components.Sections.LongTermMemory;

namespace Convai.Editor.Inspectors
{
    /// <summary>
    ///     A character's long-term memory settings as the Inspector shows them: loaded per context (character and
    ///     credentials), refreshed and changed on request. A result for an older context is dropped.
    /// </summary>
    internal sealed class ConvaiCharacterMemorySettingsState : IDisposable
    {
        private readonly Action _repaint;
        private object _context;
        private bool _hasContext;
        private bool _disposed;
        private Func<CancellationToken, Task<ConvaiMemorySettingsSnapshot>> _fetch;
        private Func<bool?, bool?, CancellationToken, Task<ConvaiMemorySettingsSnapshot>> _update;
        private CancellationTokenSource _pending;
        private Task _loadTask = Task.CompletedTask;

        internal ConvaiCharacterMemorySettingsState(Action repaint = null) => _repaint = repaint;

        /// <summary>The settings last read or written, or <c>null</c> before the first load.</summary>
        internal ConvaiMemorySettingsSnapshot Settings { get; private set; }

        /// <summary>True while a read or a write is in flight.</summary>
        internal bool IsLoading { get; private set; }

        /// <summary>True while a write is in flight.</summary>
        internal bool IsSaving { get; private set; }

        internal bool HasLoaded { get; private set; }

        /// <summary>Why the settings can't be shown, or <c>null</c>.</summary>
        internal string Error { get; private set; }

        internal int Generation { get; private set; }
        internal bool CanRefresh => !_disposed && _fetch != null;

        internal bool IsCurrentContext(object context) =>
            !_disposed && _hasContext && Equals(_context, context);

        /// <summary>
        ///     Switches to <paramref name="context" /> and loads its settings, unless
        ///     <paramref name="unavailableReason" /> says why they can't be loaded.
        /// </summary>
        internal Task SetContextAsync(object context,
            Func<CancellationToken, Task<ConvaiMemorySettingsSnapshot>> fetch,
            Func<bool?, bool?, CancellationToken, Task<ConvaiMemorySettingsSnapshot>> update,
            string unavailableReason = null)
        {
            if (_disposed) return Task.CompletedTask;
            if (IsCurrentContext(context)) return _loadTask;

            CancelPending();
            _context = context;
            _hasContext = true;
            bool available = string.IsNullOrEmpty(unavailableReason);
            _fetch = available ? fetch : null;
            _update = available ? update : null;
            Settings = null;
            HasLoaded = false;
            Error = unavailableReason;
            return _fetch == null ? _loadTask = Task.CompletedTask : RefreshAsync();
        }

        internal Task RefreshAsync()
        {
            if (_disposed || _fetch == null) return Task.CompletedTask;
            if (IsLoading) return _loadTask;

            Settings = null;
            HasLoaded = false;
            return Run(_fetch, false);
        }

        /// <summary>Writes the given changes; <c>null</c> keeps a setting. The shown settings stay until it ends.</summary>
        internal Task UpdateAsync(bool? enabled, bool? endUserIdRequired)
        {
            if (_disposed || _update == null || IsLoading) return _loadTask;

            Func<bool?, bool?, CancellationToken, Task<ConvaiMemorySettingsSnapshot>> update = _update;
            return Run(token => update(enabled, endUserIdRequired, token), true);
        }

        private Task Run(Func<CancellationToken, Task<ConvaiMemorySettingsSnapshot>> operation, bool saving)
        {
            Generation++;
            Error = null;
            IsLoading = true;
            IsSaving = saving;
            _pending = new CancellationTokenSource();
            _loadTask = RunAsync(operation, _pending, Generation);
            return _loadTask;
        }

        private async Task RunAsync(Func<CancellationToken, Task<ConvaiMemorySettingsSnapshot>> operation,
            CancellationTokenSource cancellation, int generation)
        {
            try
            {
                ConvaiMemorySettingsSnapshot settings = await operation(cancellation.Token);
                if (_disposed || generation != Generation) return;
                if (settings.Succeeded)
                {
                    Settings = settings;
                    HasLoaded = true;
                }
                else
                {
                    Error = settings.Error;
                }
            }
            catch (OperationCanceledException)
            {
                if (_disposed || generation != Generation) return;
                Error = "Loading the memory settings was cancelled. Refresh to retry.";
            }
            finally
            {
                cancellation.Dispose();
                if (!_disposed && generation == Generation)
                {
                    _pending = null;
                    IsLoading = false;
                    IsSaving = false;
                    _repaint?.Invoke();
                }
            }
        }

        private void CancelPending()
        {
            Generation++;
            _pending?.Cancel();
            _pending = null;
            IsLoading = false;
            IsSaving = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelPending();
            _fetch = null;
            _update = null;
            _context = null;
            Settings = null;
        }
    }
}
