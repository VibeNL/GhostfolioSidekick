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
	/// Unit tests for the transactions controller: thin pass-through behaviour over ITransactionService.
	/// </summary>
	public class TransactionsControllerTests
	{
		private readonly Mock<ITransactionService> _transactionService = new();

		private TransactionsController CreateController() => new(_transactionService.Object);

		[Fact]
		public async Task GetTransactions_PassesQueryParametersThrough()
		{
			var parameters = new TransactionQueryParameters { PageNumber = 2, PageSize = 10, AccountId = 3 };
			var expectedResult = new PaginatedTransactionResult { TotalCount = 57, PageNumber = 2, PageSize = 10 };
			_ = _transactionService.Setup(x => x.GetTransactionsPaginatedAsync(parameters, It.IsAny<CancellationToken>()))
				.ReturnsAsync(expectedResult);

			var result = await CreateController().GetTransactions(parameters, TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeSameAs(expectedResult);
		}
	}
}