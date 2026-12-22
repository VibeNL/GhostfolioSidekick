using GhostfolioSidekick.Database;
using GhostfolioSidekick.Model.Activities;
using GhostfolioSidekick.Model.Activities.Types;
using GhostfolioSidekick.PortfolioViewer.WASM.Data.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Data.Services
{
	public class DataIssuesService(
		IDbContextFactory<DatabaseContext> databaseContextFactory,
		ILogger<DataIssuesService> logger) : IDataIssuesService
	{
		private const string Error = "Error";
		private const string Warning = "Warning";
		private const string Info = "Info";

		public async Task<List<DataIssueDisplayModel>> GetActivitiesWithoutHoldingsAsync(CancellationToken cancellationToken = default)
		{
			try
			{
				// Query for activities that have no holding assigned - using more conservative approach
				using var databaseContext = await databaseContextFactory.CreateDbContextAsync(cancellationToken);
				var activitiesWithoutHoldings = await databaseContext.Activities
					.Include(a => a.Account)
					.Where(a => a.Holding == null)
					.OrderByDescending(a => a.Date)
					.ThenBy(a => a.Id)
					.ToListAsync(cancellationToken);

				// Only IActivityWithQuantityAndUnitPrice activities can have quantity and unit price
				activitiesWithoutHoldings = [.. activitiesWithoutHoldings.Where(a => a is IActivityWithPartialIdentifier)];

				var dataIssues = new List<DataIssueDisplayModel>();

				foreach (var activity in activitiesWithoutHoldings)
				{
					var dataIssue = new DataIssueDisplayModel
					{
						IssueType = "Activity Without Holding",
						Description = "This activity is not associated with any holding. It may need manual symbol matching or represents orphaned data.",
						Date = activity.Date,
						AccountName = activity.Account.Name ?? "Unknown",
						ActivityType = GetActivityTypeDisplayName(activity),
						TransactionId = activity.TransactionId,
						ActivityDescription = activity.Description,
						Severity = DetermineSeverityByTypeName(activity),
						Id = activity.Id,
					};

					dataIssues.Add(dataIssue);
				}

				// Now try to get more detailed information for activities if possible
				await EnrichWithDetailedActivityData(dataIssues, cancellationToken);

				return dataIssues;
			}
			catch (Exception ex)
			{
				// Log the exception server/client-side and return a single error issue WITHOUT the
				// stack trace: this result is serialized into HTTP responses, and leaking
				// exception details (ex.ToString) would disclose internal structure.
				logger.LogError(ex, "Failed to analyze data issues");
				return
				[
					new DataIssueDisplayModel
					{
						IssueType = "System Error",
						Description = "Failed to analyze data issues. See server logs for technical details.",
						Date = DateTime.Now,
						AccountName = "System",
						ActivityType = Error,
						TransactionId = "ERROR",
						ActivityDescription = "See application logs for technical details.",
						Severity = Error
					}
				];
			}
		}

		private async Task EnrichWithDetailedActivityData(List<DataIssueDisplayModel> dataIssues, CancellationToken cancellationToken)
		{
			try
			{
				var activityIds = dataIssues.Select(d => d.Id).ToList();

				if (activityIds.Count == 0)
				{
					return;
				}

				using var databaseContext = await databaseContextFactory.CreateDbContextAsync(cancellationToken);
				var detailedActivities = await databaseContext.Activities
					.Where(a => activityIds.Contains(a.Id))
					.ToListAsync(cancellationToken);

				foreach (var dataIssue in dataIssues)
				{
					var activity = detailedActivities.FirstOrDefault(a => a.Id == dataIssue.Id);
					if (activity != null)
					{
						EnrichDataIssueWithActivityDetails(dataIssue, activity);
					}
				}
			}
			catch
			{
				// If enrichment fails, continue with basic data
			}
		}

		private static void EnrichDataIssueWithActivityDetails(DataIssueDisplayModel dataIssue, Activity activity)
		{
			try
			{
				// Try to get symbol identifiers if the activity has them
				if (activity is IActivityWithPartialIdentifier activityWithIdentifiers)
				{
					dataIssue.PartialIdentifiers = [.. activityWithIdentifiers.PartialSymbolIdentifiers];
					dataIssue.SymbolIdentifiers = string.Join(", ", activityWithIdentifiers.PartialSymbolIdentifiers.Select(i => i.Identifier));
				}

				// Get quantity and unit price for activities that have them
				if (activity is ActivityWithQuantityAndUnitPrice quantityActivity)
				{
					dataIssue.Quantity = quantityActivity.Quantity;
					dataIssue.UnitPrice = quantityActivity.UnitPrice;
					dataIssue.Amount = quantityActivity.UnitPrice.Times(quantityActivity.Quantity);
				}
				else if (activity is InterestActivity interestActivity)
				{
					dataIssue.Amount = interestActivity.Amount;
				}
				else if (activity is FeeActivity feeActivity)
				{
					dataIssue.Amount = feeActivity.Amount;
				}
				else if (activity is TaxActivity taxActivity)
				{
					dataIssue.Amount = taxActivity.Amount;
				}
				else if (activity is CashDepositActivity cashActivity)
				{
					dataIssue.Amount = cashActivity.Amount;
				}
				else if (activity is CashWithdrawalActivity cashWithdrawal)
				{
					dataIssue.Amount = cashWithdrawal.Amount;
				}

				// Update activity type and severity based on actual activity
				dataIssue.ActivityType = GetActivityTypeName(activity);
				dataIssue.Severity = DetermineSeverity(activity);
			}
			catch
			{
				// If detailed enrichment fails, keep basic data
			}
		}

		private static string GetActivityTypeDisplayName(Activity activity)
		{
			var fullTypeName = activity.GetType().FullName ?? string.Empty;
			var activityName = fullTypeName.Split('.').LastOrDefault() ?? fullTypeName;
			return activityName.Replace("Activity", "").Replace("Proxy", "");
		}

		private static string GetActivityTypeName(Activity activity)
		{
			return activity switch
			{
				BuyActivity => "Buy",
				SellActivity => "Sell",
				DividendActivity => "Dividend",
				CashDepositActivity => "Deposit",
				CashWithdrawalActivity => "Withdrawal",
				FeeActivity => "Fee",
				InterestActivity => "Interest",
				ReceiveActivity => "Receive",
				SendActivity => "Send",
				StakingRewardActivity => "Staking Reward",
				GiftAssetActivity => "Gift",
				GiftFiatActivity => "Gift Cash",
				ValuableActivity => "Valuable",
				LiabilityActivity => "Liability",
				KnownBalanceActivity => "Balance",
				RepayBondActivity => "Bond Repayment",
				_ => activity.GetType().Name.Replace("Activity", "")
			};
		}

		private static string DetermineSeverityByTypeName(Activity activity)
		{
			// Determine severity based on type name
			return activity.GetType().Name switch
			{
				var name when name.Contains("BuySell") => Error,
				var name when name.Contains("Dividend") => Error,
				var name when name.Contains("SendAndReceive") => Error,
				var name when name.Contains("StakingReward") => Error,
				var name when name.Contains("GiftAsset") => Error,
				var name when name.Contains("CashDepositWithdrawal") => Info,
				var name when name.Contains("Fee") => Warning,
				var name when name.Contains("Interest") => Info,
				_ => Warning
			};
		}

		private static string DetermineSeverity(Activity activity)
		{
			// Activities that typically need holdings are more severe
			return activity switch
			{
				BuyActivity => Error,
				SellActivity => Error,
				DividendActivity => Error,
				ReceiveActivity => Error,
				SendActivity => Error,
				StakingRewardActivity => Error,
				GiftAssetActivity => Error,
				CashDepositActivity => Info,
				CashWithdrawalActivity => Info,
				FeeActivity => Warning,
				InterestActivity => Info,
				_ => Warning
			};
		}
	}
}