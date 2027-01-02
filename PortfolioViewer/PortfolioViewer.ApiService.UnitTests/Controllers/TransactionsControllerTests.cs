using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.ApiService.Controllers;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Controllers
{
	/// <summary>
	/// Unit tests for the transactions controller: thin pass-through of the paginated transaction result
	/// and the distinct transaction types (zero domain logic — the WASM client maps the payloads).
	/// </summary>
	public class TransactionsControllerTests
	{
		private readonly Mock<ITransactionService> _transactionService = new();

		private TransactionsController CreateController() => new(_transactionService.Object);

		[Fact]
		public async Task GetTransactions_PassesThroughThePaginatedResult()
		{
			var result = new PaginatedTransactionResult { TotalCount = 3, PageNumber = 1, PageSize = 25 };
			_ = _transactionService.Setup(x => x.GetTransactionsPaginatedAsync(It.IsAny<TransactionQueryParameters>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync(result);

			var response = await CreateController().GetTransactions(new TransactionQueryParameters(), TestContext.Current.CancellationToken);

			var ok = response.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeSameAs(result);
		}

		[Fact]
		public async Task GetTransactionTypes_PassesThroughTheTypes()
		{
			_ = _transactionService.Setup(x => x.GetTransactionTypesAsync(It.IsAny<CancellationToken>()))
				.ReturnsAsync(new List<string> { "Buy", "Sell" });

			var response = await CreateController().GetTransactionTypes(TestContext.Current.CancellationToken);

			var ok = response.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeEquivalentTo(new List<string> { "Buy", "Sell" });
		}
	}
}