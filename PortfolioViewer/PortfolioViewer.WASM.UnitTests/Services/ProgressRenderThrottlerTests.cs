using GhostfolioSidekick.PortfolioViewer.WASM.Services;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	public class ProgressRenderThrottlerTests
	{
		[Fact]
		public void Report_FirstCall_ShouldRenderImmediately()
		{
			// Arrange
			var renderCount = 0;
			using var throttler = new ProgressRenderThrottler(() =>
			{
				Interlocked.Increment(ref renderCount);
				return Task.CompletedTask;
			});

			// Act
			throttler.Report();

			// Assert
			Assert.Equal(1, Volatile.Read(ref renderCount));
		}

		[Fact]
		public async Task Report_RapidCalls_ShouldCoalesceIntoASingleDelayedRender()
		{
			// Arrange
			var renderCount = 0;
			using var throttler = new ProgressRenderThrottler(() =>
			{
				Interlocked.Increment(ref renderCount);
				return Task.CompletedTask;
			});

			// Act
			throttler.Report(); // Triggers the immediate render
			throttler.Report(); // Coalesced into a pending render
			throttler.Report(); // Still coalesced

			// Assert - only the immediate render happened so far
			Assert.Equal(1, Volatile.Read(ref renderCount));

			// The pending render must fire once, shortly after the throttle window elapses
			var deadline = DateTime.UtcNow.AddMilliseconds(2000);
			while (Volatile.Read(ref renderCount) < 2 && DateTime.UtcNow < deadline)
			{
				await Task.Delay(25, TestContext.Current.CancellationToken);
			}

			Assert.Equal(2, Volatile.Read(ref renderCount));

			// No extra renders should be scheduled without further Report calls
			await Task.Delay(300, TestContext.Current.CancellationToken);
			Assert.Equal(2, Volatile.Read(ref renderCount));
		}

		[Fact]
		public async Task Dispose_ShouldCancelPendingRender()
		{
			// Arrange
			var renderCount = 0;
			var throttler = new ProgressRenderThrottler(() =>
			{
				Interlocked.Increment(ref renderCount);
				return Task.CompletedTask;
			});

			// Act
			throttler.Report(); // Triggers the immediate render
			throttler.Report(); // Schedules a pending render
			throttler.Dispose();

			// Assert - the pending render never fires (wait longer than the throttle window)
			await Task.Delay(500, TestContext.Current.CancellationToken);
			Assert.Equal(1, Volatile.Read(ref renderCount));
		}

		[Fact]
		public void Report_AfterDispose_ShouldNotRender()
		{
			// Arrange
			var renderCount = 0;
			var throttler = new ProgressRenderThrottler(() =>
			{
				Interlocked.Increment(ref renderCount);
				return Task.CompletedTask;
			});

			// Act
			throttler.Dispose();
			throttler.Report();

			// Assert - a disposed throttler must never render
			Assert.Equal(0, Volatile.Read(ref renderCount));
		}

		[Fact]
		public void Report_ShouldSwallowRenderCallbackExceptions()
		{
			// Arrange
			var renderCount = 0;

			// Act & Assert - both callbacks throw synchronously; Report must not propagate either.
			using var disposedRenderer = new ProgressRenderThrottler(() =>
			{
				Interlocked.Increment(ref renderCount);
				throw new ObjectDisposedException("renderer");
			});
			disposedRenderer.Report();

			using var brokenRenderer = new ProgressRenderThrottler(() =>
			{
				Interlocked.Increment(ref renderCount);
				throw new InvalidOperationException("render boom");
			});
			brokenRenderer.Report();

			// Assert - both callbacks ran and their exceptions were swallowed (no propagation).
			Assert.Equal(2, Volatile.Read(ref renderCount));
		}
	}
}