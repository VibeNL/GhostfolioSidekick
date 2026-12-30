namespace GhostfolioSidekick.Tools.TestUtilities
{
	/// <summary>
	/// Retry helper for flaky tests (replaces the xRetry.v3 <c>RetryFact</c> attribute).
	/// Runs the test body up to <paramref name="maxAttempts"/> times until it passes.
	/// On success, returns <c>true</c> so callers can assert on the result (keeps the test
	/// method assertion-bearing, e.g. for Sonar S2699). If every attempt fails, the exception
	/// from the final attempt is rethrown; <c>false</c> is only returned when
	/// <paramref name="maxAttempts"/> is less than 1.
	/// </summary>
	public static class TestRetry
	{
		public const int DefaultMaxAttempts = 3;

		/// <summary>
		/// Effective default attempt count. Set the environment variable
		/// <c>GHOSTFOLIO_TEST_RETRY_ATTEMPTS</c> to 1 for a fast-feedback run that does not retry flaky
		/// failures (e.g. local UI iteration); unset or invalid keeps the default of 3.
		/// </summary>
		public static int DefaultMaxAttemptsEffective => ResolveDefaultMaxAttempts();

		private static int ResolveDefaultMaxAttempts()
		{
			var raw = Environment.GetEnvironmentVariable("GHOSTFOLIO_TEST_RETRY_ATTEMPTS");
			if (int.TryParse(raw, out var attempts) && attempts >= 1)
			{
				return attempts;
			}

			return DefaultMaxAttempts;
		}

		public static void Run(Action test, int maxAttempts = DefaultMaxAttempts)
		{
			RunAsync(() =>
			{
				test();
				return Task.CompletedTask;
			}, maxAttempts).GetAwaiter().GetResult();
		}

		public static async Task<bool> RunAsync(Func<Task> test, int maxAttempts = DefaultMaxAttempts)
		{
			// The environment variable overrides the attempt count for fast-feedback runs (set to 1 to
			// skip retries entirely). Callers that pass the default pick up the override; an explicit
			// maxAttempts still wins.
			var attemptsOverride = ResolveDefaultMaxAttempts();
			if (maxAttempts == DefaultMaxAttempts)
			{
				maxAttempts = attemptsOverride;
			}

			for (var attempt = 1; attempt <= maxAttempts; attempt++)
			{
				try
				{
					await test();
					return true;
				}
				catch (Exception ex) when (attempt < maxAttempts && ex is not OperationCanceledException)
				{
					await Console.Error.WriteLineAsync($"[TestRetry] Attempt {attempt} failed ({ex.GetType().Name}: {ex.Message}), retrying...");
				}
			}

			// Only reachable when maxAttempts < 1; otherwise the final attempt's exception rethrows.
			return false;
		}
	}
}
