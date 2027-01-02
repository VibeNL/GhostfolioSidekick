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

		public static void Run(Action test, int? maxAttempts = null)
		{
			RunAsync(() =>
			{
				test();
				return Task.CompletedTask;
			}, maxAttempts).GetAwaiter().GetResult();
		}

		public static async Task<bool> RunAsync(Func<Task> test, int? maxAttempts = null)
		{
			// An explicit maxAttempts always wins. Only when the caller passes nothing (null) does the
			// environment variable override the default — so setting GHOSTFOLIO_TEST_RETRY_ATTEMPTS=1 for a
			// fast-feedback run never silently changes a test that deliberately pins its own attempt count.
			var attempts = maxAttempts ?? ResolveDefaultMaxAttempts();

			for (var attempt = 1; attempt <= attempts; attempt++)
			{
				try
				{
					await test();
					return true;
				}
				catch (Exception ex) when (attempt < attempts && ex is not OperationCanceledException)
				{
					await Console.Error.WriteLineAsync($"[TestRetry] Attempt {attempt} failed ({ex.GetType().Name}: {ex.Message}), retrying...");
				}
			}

			// Only reachable when attempts < 1; otherwise the final attempt's exception rethrows.
			return false;
		}
	}
}
