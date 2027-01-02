using GhostfolioSidekick.Database;
using GhostfolioSidekick.Model.Tasks;
using GhostfolioSidekick.PortfolioViewer.WASM.Clients;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;

namespace GhostfolioSidekick.PortfolioViewer.WASM.Pages
{
	public partial class TaskStatus : ComponentBase, IDisposable
	{
		private ProgressRenderThrottler? _progressRenderThrottler;
		private ProgressRenderThrottler progressRenderThrottler => _progressRenderThrottler ??= new(() => InvokeAsync(StateHasChanged));

		public void Dispose()
		{
			_progressRenderThrottler?.Dispose();
		}
		[Inject] private IDbContextFactory<DatabaseContext> DbContextFactory { get; set; } = default!;
		[Inject] private PortfolioClient PortfolioClient { get; set; } = default!;

		private List<TaskRun>? _taskRuns;
		private bool _isLoading = true;
		private string _sortColumn = nameof(TaskRun.InProgress);
		private string _sortDirection = "desc"; // Start with InProgress tasks at top
		private TaskRun? _selectedTaskError;

		// Logs modal
		private TaskRun? _selectedTaskLogs;
		private List<TaskRunLog>? _taskLogs;
		private LogLevel _logSeverityFilter = LogLevel.Trace;

		// Refresh state
		private bool _isRefreshing;
		private string _refreshStatus = string.Empty;
		private int _refreshProgress;

		// Statistics
		private int _runningTasks;
		private int _scheduledTasks;
		private int _errorTasks;

		protected override async Task OnInitializedAsync()
		{
			await LoadTaskData();
		}

		private async Task LoadTaskData()
		{
			try
			{
				_isLoading = true;
				StateHasChanged();

				using var DbContext = await DbContextFactory.CreateDbContextAsync(CancellationToken.None);
				_taskRuns = await DbContext.Tasks
					.AsNoTracking()
					.ToListAsync(CancellationToken.None);

				CalculateStatistics();
			}
			catch (Exception ex)
			{
				// Handle error gracefully
				Console.WriteLine($"Error loading task data: {ex.Message}");
				_taskRuns = [];
			}
			finally
			{
				_isLoading = false;
				StateHasChanged();
			}
		}

		private void CalculateStatistics()
		{
			if (_taskRuns == null) return;

			_runningTasks = _taskRuns.Count(t => t.InProgress);
			_scheduledTasks = _taskRuns.Count(t => t.Scheduled && !t.InProgress);
			_errorTasks = _taskRuns.Count(t => !string.IsNullOrEmpty(t.LastException));
		}

		private async Task RefreshTasksOnly()
		{
			try
			{
				_isRefreshing = true;
				_refreshStatus = "Syncing task status...";
				_refreshProgress = 0;

				// Create a progress reporter for the task-only sync operation
				var progress = new Progress<(string action, int progress)>(update =>
				{
					_refreshStatus = update.action;
					_refreshProgress = update.progress;
					progressRenderThrottler.Report(); // Coalesced UI update (at most once per ~250 ms)
				});

				// Sync only the Tasks table
				await PortfolioClient.SyncSingleTable("TaskRuns", progress);

				_refreshStatus = "Task sync completed, reloading data...";
				_refreshProgress = 90;
				StateHasChanged();

				// Reload the task data after sync
				await LoadTaskData();

				_refreshStatus = "Task refresh completed successfully.";
				_refreshProgress = 100;
				StateHasChanged();

				// Clear the status after a short delay
				await Task.Delay(1500);
				_refreshStatus = string.Empty;
				_refreshProgress = 0;
			}
			catch (Exception ex)
			{
				_refreshStatus = $"Task refresh failed: {ex.Message}";
				_refreshProgress = 100;
				Console.WriteLine($"Error during task refresh: {ex.Message}");
				StateHasChanged();

				// Clear error status after longer delay
				await Task.Delay(5000);
				_refreshStatus = string.Empty;
				_refreshProgress = 0;
			}
			finally
			{
				// No trailing StateHasChanged: this is an async @onclick handler, so Blazor re-renders
				// automatically on completion (and the handler catches all exceptions, so it always completes).
				_isRefreshing = false;
			}
		}

		private void SortBy(string columnName)
		{
			if (_sortColumn == columnName)
			{
				// Toggle sort direction if clicking the same column
				_sortDirection = _sortDirection == "asc" ? "desc" : "asc";
			}
			else
			{
				// Set new sort column and default to ascending
				_sortColumn = columnName;
				_sortDirection = "asc";
			}

			StateHasChanged();
		}

		private IEnumerable<TaskRun> GetSortedTasks()
		{
			if (_taskRuns == null) return [];

			// Apply primary sorting and then secondary sorts
			return _sortColumn switch
			{
				nameof(TaskRun.InProgress) => _sortDirection == "asc"
					? _taskRuns.OrderBy(t => t.InProgress).ThenBy(t => t.Priority).ThenBy(t => t.NextSchedule)
					: _taskRuns.OrderByDescending(t => t.InProgress).ThenBy(t => t.Priority).ThenBy(t => t.NextSchedule),
				nameof(TaskRun.Priority) => _sortDirection == "asc"
					? _taskRuns.OrderBy(t => t.Priority).ThenByDescending(t => t.InProgress).ThenBy(t => t.NextSchedule)
					: _taskRuns.OrderByDescending(t => t.Priority).ThenByDescending(t => t.InProgress).ThenBy(t => t.NextSchedule),
				nameof(TaskRun.Name) => _sortDirection == "asc"
					? _taskRuns.OrderBy(t => t.Name).ThenByDescending(t => t.InProgress).ThenBy(t => t.Priority)
					: _taskRuns.OrderByDescending(t => t.Name).ThenByDescending(t => t.InProgress).ThenBy(t => t.Priority),
				nameof(TaskRun.NextSchedule) => _sortDirection == "asc"
					? _taskRuns.OrderBy(t => t.NextSchedule).ThenByDescending(t => t.InProgress).ThenBy(t => t.Priority)
					: _taskRuns.OrderByDescending(t => t.NextSchedule).ThenByDescending(t => t.InProgress).ThenBy(t => t.Priority),
				_ => _taskRuns.OrderByDescending(t => t.InProgress).ThenBy(t => t.Priority).ThenBy(t => t.NextSchedule)
			};
		}

		private static string GetRowClass(TaskRun task)
		{
			if (task.InProgress)
				return "row-running";
			if (!string.IsNullOrEmpty(task.LastException))
				return "row-error";
			if (task.NextSchedule != DateTimeOffset.MaxValue && task.NextSchedule < DateTimeOffset.Now)
				return "row-overdue";
			return string.Empty;
		}

		private static string GetNextScheduleClass(DateTimeOffset nextSchedule)
		{
			if (nextSchedule < DateTimeOffset.Now)
				return "text-warning fw-bold";
			if (nextSchedule < DateTimeOffset.Now.AddHours(1))
				return "text-info";
			return string.Empty;
		}

		private static string GetRelativeTime(DateTimeOffset dateTime)
		{
			if (dateTime == DateTimeOffset.MinValue || dateTime == DateTimeOffset.MaxValue)
				return string.Empty;

			var timeDiff = DateTimeOffset.Now - dateTime;
			var isInFuture = timeDiff < TimeSpan.Zero;
			timeDiff = timeDiff.Duration(); // Get absolute value

			var prefix = isInFuture ? "in " : "";
			var suffix = isInFuture ? "" : " ago";

			if (timeDiff.TotalMinutes < 1)
				return isInFuture ? "in a few seconds" : "a few seconds ago";
			if (timeDiff.TotalMinutes < 60)
				return $"{prefix}{(int)timeDiff.TotalMinutes} min{suffix}";
			if (timeDiff.TotalHours < 24)
				return $"{prefix}{(int)timeDiff.TotalHours} hr{suffix}";
			if (timeDiff.TotalDays < 7)
				return $"{prefix}{(int)timeDiff.TotalDays} day{(timeDiff.TotalDays >= 2 ? "s" : "")}{suffix}";
			if (timeDiff.TotalDays < 30)
				return $"{prefix}{(int)(timeDiff.TotalDays / 7)} week{(timeDiff.TotalDays >= 14 ? "s" : "")}{suffix}";
			return $"{prefix}{(int)(timeDiff.TotalDays / 30)} month{(timeDiff.TotalDays >= 60 ? "s" : "")}{suffix}";
		}

		private void ShowErrorDetails(TaskRun task)
		{
			_selectedTaskError = task;
			StateHasChanged();
		}

		private void CloseErrorDetails()
		{
			_selectedTaskError = null;
		}

		private async Task ShowLogs(TaskRun task)
		{
			_selectedTaskLogs = task;
			_taskLogs = null;
			StateHasChanged();

			using var dbContext = await DbContextFactory.CreateDbContextAsync(CancellationToken.None);
			_taskLogs = await dbContext.Set<TaskRunLog>()
					.AsNoTracking()
					.Where(l => l.TaskRun == task)
					.ToListAsync(CancellationToken.None);
			_taskLogs = [.. _taskLogs.OrderBy(l => l.Timestamp)];

			StateHasChanged();
		}

		private void CloseLogs()
		{
			_selectedTaskLogs = null;
			_taskLogs = null;
		}

		private IEnumerable<TaskRunLog> GetFilteredLogs()
		{
			if (_taskLogs == null)
			{
				return [];
			}

			return _taskLogs.Where(l => (LogLevel)l.Severity >= _logSeverityFilter);
		}

		private static string GetSeverityBadgeClass(int severity)
		{
			return (LogLevel)severity switch
			{
				LogLevel.Trace => "bg-secondary",
				LogLevel.Debug => "bg-info text-dark",
				LogLevel.Information => "bg-primary",
				LogLevel.Warning => "bg-warning text-dark",
				LogLevel.Error => "bg-danger",
				LogLevel.Critical => "bg-dark",
				_ => "bg-secondary"
			};
		}

		private static string GetSeverityLabel(int severity)
		{
			return ((LogLevel)severity).ToString();
		}

		private static string FormatDuration(TaskRun task)
		{
			DateTimeOffset? start = task.StartTime;
			DateTimeOffset? end = task.InProgress ? DateTimeOffset.Now : task.EndTime;

			if (start == null || end == null)
			{
				return string.Empty;
			}

			var duration = end.Value - start.Value;
			if (duration.TotalSeconds < 1)
			{
				return $"{(int)duration.TotalMilliseconds} ms";
			}
			if (duration.TotalMinutes < 1)
			{
				return $"{(int)duration.TotalSeconds} s";
			}
			if (duration.TotalHours < 1)
			{
				return $"{(int)duration.TotalMinutes} min {duration.Seconds} s";
			}
			return $"{(int)duration.TotalHours} hr {duration.Minutes} min";
		}
	}
}