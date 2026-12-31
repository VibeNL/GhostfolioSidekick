using AwesomeAssertions;
using GhostfolioSidekick.Database;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.Model.Accounts;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	/// <summary>
	/// Direct tests for <see cref="LocalDataReadinessProbe"/> against a real in-memory SQLite database.
	/// The probe decides whether the persisted last-sync marker may be trusted; its "any failure means
	/// not ready" safety choice is load-bearing for the empty-screen regression (marker present + empty
	/// local database must never claim readiness).
	/// </summary>
	public class LocalDataReadinessProbeTests : IDisposable
	{
		private readonly SqliteConnection _connection;
		private readonly DbContextOptions<DatabaseContext> _contextOptions;
		private bool _disposed;

		public LocalDataReadinessProbeTests()
		{
			// An open :memory: connection keeps the in-memory database alive for the whole test.
			_connection = new SqliteConnection("Filename=:memory:");
			_connection.Open();
			_contextOptions = new DbContextOptionsBuilder<DatabaseContext>()
				.UseSqlite(_connection)
				.Options;

			using var context = new DatabaseContext(_contextOptions);
			context.Database.EnsureCreated();
		}

		private static LocalDataReadinessProbe CreateProbe(DbContextOptions<DatabaseContext> options)
		{
			var factory = new Mock<IDbContextFactory<DatabaseContext>>();
			// Lazy: a fresh context per call so repeated probe calls never hit a disposed context.
			factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
				.Returns(() => Task.FromResult(new DatabaseContext(options)));
			return new LocalDataReadinessProbe(factory.Object, NullLogger<LocalDataReadinessProbe>.Instance);
		}

		[Fact]
		public async Task HasSyncedDataAsync_EmptyDatabase_ReturnsFalse()
		{
			var probe = CreateProbe(_contextOptions);

			var result = await probe.HasSyncedDataAsync(TestContext.Current.CancellationToken);

			result.Should().BeFalse("a schema-only database behind the sync marker is a desync, not readiness");
		}

		[Fact]
		public async Task HasSyncedDataAsync_WithHoldings_ReturnsTrue()
		{
			using (var context = new DatabaseContext(_contextOptions))
			{
				context.Holdings.Add(new Holding());
				await context.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var probe = CreateProbe(_contextOptions);

			var result = await probe.HasSyncedDataAsync(TestContext.Current.CancellationToken);

			result.Should().BeTrue();
		}

		[Fact]
		public async Task HasSyncedDataAsync_WithOnlyPlatforms_ReturnsTrue()
		{
			// Covers the OR chain: empty Holdings/Accounts must not mask a populated Platforms table.
			using (var context = new DatabaseContext(_contextOptions))
			{
				context.Platforms.Add(new Platform("TestPlatform"));
				await context.SaveChangesAsync(TestContext.Current.CancellationToken);
			}

			var probe = CreateProbe(_contextOptions);

			var result = await probe.HasSyncedDataAsync(TestContext.Current.CancellationToken);

			result.Should().BeTrue();
		}

		[Fact]
		public async Task HasSyncedDataAsync_FactoryThrows_ReturnsFalse()
		{
			var factory = new Mock<IDbContextFactory<DatabaseContext>>();
			factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>()))
				.ThrowsAsync(new InvalidOperationException("database unavailable"));
			var probe = new LocalDataReadinessProbe(factory.Object, NullLogger<LocalDataReadinessProbe>.Instance);

			var result = await probe.HasSyncedDataAsync(TestContext.Current.CancellationToken);

			result.Should().BeFalse("an unusable database must never be treated as ready");
		}

		[Fact]
		public async Task HasSyncedDataAsync_MissingTables_ReturnsFalse()
		{
			// A database file without the schema (e.g. a failed migration) makes every query fail.
			using var bareConnection = new SqliteConnection("Filename=:memory:");
			bareConnection.Open();
			var bareOptions = new DbContextOptionsBuilder<DatabaseContext>()
				.UseSqlite(bareConnection)
				.Options;
			var probe = CreateProbe(bareOptions);

			var result = await probe.HasSyncedDataAsync(TestContext.Current.CancellationToken);

			result.Should().BeFalse();
		}

		public void Dispose()
		{
			if (!_disposed)
			{
				_disposed = true;
				_connection.Dispose();
			}
		}
	}
}