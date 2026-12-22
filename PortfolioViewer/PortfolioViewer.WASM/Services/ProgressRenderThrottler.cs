namespace GhostfolioSidekick.PortfolioViewer.WASM.Services
{
	/// <summary>
	/// Coalesces rapid progress-driven UI refreshes so the render callback runs at most once
	/// per throttle interval. Updates that arrive during an open window are coalesced into a
	/// single delayed render carrying the latest state.
	/// </summary>
	public sealed class ProgressRenderThrottler : IDisposable
	{
		private static readonly TimeSpan RenderInterval = TimeSpan.FromMilliseconds(250);

		private readonly Func<Task> _invokeRenderAsync;
		private readonly object _syncRoot = new();
		private Timer? _pendingRenderTimer;
		private DateTime _lastRenderUtc = DateTime.MinValue;
		private bool _disposed;

		public ProgressRenderThrottler(Func<Task> invokeRenderAsync)
		{
			_invokeRenderAsync = invokeRenderAsync;
		}

		/// <summary>
		/// Signals that progress data changed. Triggers an immediate render when the throttle
		/// window has elapsed, otherwise schedules a single render at the end of the window.
		/// </summary>
		public void Report()
		{
			var shouldRenderNow = false;
			lock (_syncRoot)
			{
				if (_disposed)
				{
					return;
				}

				var elapsed = DateTime.UtcNow - _lastRenderUtc;
				if (elapsed >= RenderInterval)
				{
					_lastRenderUtc = DateTime.UtcNow;
					shouldRenderNow = true;
				}
				else if (_pendingRenderTimer == null)
				{
					// One-shot timer; it will clear itself when it fires and won't fire again.
					_pendingRenderTimer = new Timer(_ => OnPendingRenderElapsed(), null, RenderInterval - elapsed, Timeout.InfiniteTimeSpan);
				}
			}

			// Invoke outside the lock, mirroring OnPendingRenderElapsed, so a slow render callback
			// can never block progress reporting.
			if (shouldRenderNow)
			{
				InvokeRenderSafely();
			}
		}

		private void OnPendingRenderElapsed()
		{
			lock (_syncRoot)
			{
				if (_disposed)
				{
					return;
				}

				// Don't call Dispose() from within the timer's own callback (Timer.Dispose waits
				// for the callback to complete, which would deadlock). Just drop the reference;
				// the one-shot timer won't fire again.
				_pendingRenderTimer = null;
				_lastRenderUtc = DateTime.UtcNow;
			}

			InvokeRenderSafely();
		}

		private void InvokeRenderSafely()
		{
			try
			{
				// Observe the returned task so a faulted render never surfaces as an unobserved exception.
				_ = _invokeRenderAsync().ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
			}
			catch (ObjectDisposedException)
			{
				// Component or renderer was disposed; the final state was already rendered.
			}
			catch (Exception)
			{
				// A render failure must never abort the sync loop.
			}
		}

		public void Dispose()
		{
			Timer? timer;
			lock (_syncRoot)
			{
				_disposed = true;
				timer = _pendingRenderTimer;
				_pendingRenderTimer = null;
			}

			// Dispose the timer OUTSIDE the lock: Timer.Dispose waits for any in-flight callback,
			// and that callback acquires _syncRoot — holding the lock while waiting would deadlock
			// (the callback's _disposed check guarantees no render fires afterwards).
			timer?.Dispose();
		}
	}
}