using System.Text.Json;
using AwesomeAssertions;
using GhostfolioSidekick.Model;
using GhostfolioSidekick.Model.Accounts;
using GhostfolioSidekick.PortfolioViewer.ApiService.Controllers;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Services;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit.v3;

namespace GhostfolioSidekick.PortfolioViewer.ApiService.UnitTests.Controllers
{
	/// <summary>
	/// Unit tests for the accounts controller: thin pass-through behaviour plus the critical
	/// Account → AccountDto mapping (the EF entity with virtual navigation properties must never cross the wire).
	/// </summary>
	public class AccountsControllerTests
	{
		private readonly Mock<IAccountDataService> _accountDataService = new();

		private AccountsController CreateController() => new(_accountDataService.Object);

		[Fact]
		public async Task GetAccounts_MapsAccountsToDtoWithoutEfNavigations()
		{
			var account = new Account("Broker")
			{
				Id = 7,
				Comment = "main broker",
				Platform = new Platform("InvestBank"),
			};
			_ = _accountDataService.Setup(x => x.GetAccountsAsync(null, It.IsAny<CancellationToken>()))
				.ReturnsAsync([account]);

			var result = await CreateController().GetAccounts(null, TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeAssignableTo<List<AccountDto>>();
			var dtos = (List<AccountDto>)ok.Value;
			dtos.Should().ContainSingle();
			dtos[0].Id.Should().Be(7);
			dtos[0].Name.Should().Be("Broker");
			dtos[0].Comment.Should().Be("main broker");
			dtos[0].PlatformName.Should().Be("InvestBank");

			// CRITICAL: the EF entity's virtual navigation properties (Balance, Activities) must not be serialized.
			var json = JsonSerializer.Serialize(ok.Value);
			json.Should().NotContain("Activities");
			json.Should().NotContain("Balance");
		}

		[Fact]
		public async Task GetAccountById_MissingAccount_ReturnsOkWithNullValue()
		{
			_ = _accountDataService.Setup(x => x.GetAccountByIdAsync(42))
				.ReturnsAsync((Account?)null);

			var result = await CreateController().GetAccountById(42, TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeNull();
		}

		[Fact]
		public async Task GetAccountById_ExistingAccount_ReturnsDto()
		{
			var account = new Account("Savings") { Id = 3 };
			_ = _accountDataService.Setup(x => x.GetAccountByIdAsync(3))
				.ReturnsAsync(account);

			var result = await CreateController().GetAccountById(3, TestContext.Current.CancellationToken);

			var ok = result.Should().BeOfType<OkObjectResult>().Subject;
			ok.Value.Should().BeAssignableTo<AccountDto>();
			var dto = (AccountDto)ok.Value;
			dto.Id.Should().Be(3);
			dto.Name.Should().Be("Savings");
			dto.PlatformName.Should().BeNull();
		}
	}
}