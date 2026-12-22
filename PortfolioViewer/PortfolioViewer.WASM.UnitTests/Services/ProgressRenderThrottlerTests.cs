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
	}
}