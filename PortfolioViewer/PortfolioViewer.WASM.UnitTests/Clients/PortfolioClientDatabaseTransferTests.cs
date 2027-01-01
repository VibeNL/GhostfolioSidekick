using AwesomeAssertions;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.Database.Repository;
using GhostfolioSidekick.PortfolioViewer.WASM.Clients;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using GhostfolioSidekick.PortfolioViewer.WASM.Services.ServerData;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Clients
{
	/// <summary>
	/// Focused tests for the database-snapshot fast path wiring in <see cref="PortfolioClient"/>: a
	/// successful transfer short-circuits the gRPC row-sync entirely, and a declined transfer falls
	/// through into the row-sync pipeline instead of silently skipping sync.
	/// </summary>
	public class PortfolioClientDatabaseTransferTests
	{
		private static PortfolioClient CreateClient(
			Mock<IDatabaseTransferService> databaseTransfer,
			Mock<ICurrencyExchange> currencyExchange,
			IDbContextFactory<DatabaseContext> dbContextFactory)
		{
			return new PortfolioClient(
				new HttpClient { BaseAddress = new Uri("https://test.example.com") },
				new Mock<SqlitePersistence>(Mock.Of<Microsoft.JSInterop.IJSRuntime>()).Object,
				currencyExchange.Object,
				dbContextFactory,
				new Mock<ISyncTrackingService>().Object,
				databaseTransfer.Object,
				new Mock<ILogger<PortfolioClient>>().Object);
		}

		/// <summary>Collects progress reports synchronously (Progress&lt;T&gt; may marshal via the
		/// captured SynchronizationContext, which tests do not control).</summary>
		private sealed class ProgressCollector : IProgress<(string action, int progress)>
		{
			public List<(string Action, int Progress)> Reports { get; } = [];

			public void Report((string action, int progress) value) => Reports.Add(value);
		}

		[Fact]
		public async Task SyncPortfolio_OnSuccessfulDatabaseTransfer_SkipsRowSync_AndReportsCompletion()
		{
			// Arrange — the transfer succeeds, so the gRPC path must never be touched. The factory is
			// left unconfigured: any DbContext creation would return null and fail, proving the
			// short-circuit happens before EnsureDatabaseUpToDate.
			var databaseTransfer = new Mock<IDatabaseTransferService>();
			databaseTransfer
				.Setup(t => t.TryTransferDatabaseAsync(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(true);
			var currencyExchange = new Mock<ICurrencyExchange>();
			var dbContextFactory = new Mock<IDbContextFactory<DatabaseContext>>();
			using var client = CreateClient(databaseTransfer, currencyExchange, dbContextFactory.Object);
			var progress = new ProgressCollector();

			// Act
			await client.SyncPortfolio(progress, forceFullSync: false, TestContext.Current.CancellationToken);

			// Assert
			databaseTransfer.Verify(t => t.TryTransferDatabaseAsync(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<CancellationToken>()), Times.Once);
			dbContextFactory.Verify(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()), Times.Never,
				"a successful snapshot transfer must not touch the row-sync database pipeline");
			currencyExchange.Verify(c => c.ClearCache(), Times.Once,
				"the swapped database invalidates cached exchange rates (ReloadCached)");
			progress.Reports.Should().Contain(r => r.Action == "Database transfer completed successfully." && r.Progress == 100);
		}

		[Fact]
		public async Task SyncPortfolio_OnDeclinedDatabaseTransfer_FallsBackToRowSyncPipeline()
		{
			// Arrange — the transfer declines; the client must fall through into the row-sync pipeline.
			// The factory throws a sentinel to prove the fallback was entered without needing the
			// network: in production this is where migrations run and the gRPC sync proceeds.
			var databaseTransfer = new Mock<IDatabaseTransferService>();
			databaseTransfer
				.Setup(t => t.TryTransferDatabaseAsync(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(false);
			var dbContextFactory = new Mock<IDbContextFactory<DatabaseContext>>();
			dbContextFactory
				.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
				.ThrowsAsync(new InvalidOperationException("sentinel: row-sync pipeline entered"));
			using var client = CreateClient(databaseTransfer, new Mock<ICurrencyExchange>(), dbContextFactory.Object);

			// Act & Assert — the sentinel surfaces through the recreate-and-retry path, proving control
			// reached the row-sync fallback rather than short-circuiting on the declined transfer.
			var exception = await Assert.ThrowsAsync<InvalidOperationException>(
				() => client.SyncPortfolio(null, forceFullSync: false, TestContext.Current.CancellationToken));
			exception.Message.Should().Contain("row-sync pipeline entered");
			databaseTransfer.Verify(t => t.TryTransferDatabaseAsync(It.IsAny<IProgress<(string action, int progress)>>(), It.IsAny<CancellationToken>()), Times.Once);
		}
	}
}