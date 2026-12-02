using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Eventing;
using Microsoft.Extensions.Logging;

namespace GhostfolioSidekick.PortfolioViewer.AppHost;

/// <summary>
/// Temporary workaround for https://github.com/microsoft/aspire/issues/20709: on .NET 11, Aspire injects the
/// multithreaded MSBuild switch (-mt) into managed dotnet builds, but the WebAssembly SDK's custom task factories
/// (e.g. ReadWasmProps) cannot run out of process in that mode. Remove once an Aspire release containing
/// https://github.com/microsoft/aspire/pull/22526 is available.
/// </summary>
internal static class MultithreadedBuildWorkaround
{
	private const string BuildCommand = "build";
	private const string MultithreadedSwitch = "-mt";

	public static IDistributedApplicationBuilder WithoutMultithreadedDotnetBuilds(this IDistributedApplicationBuilder builder)
	{
		if (builder.ExecutionContext.IsPublishMode)
		{
			return builder;
		}

		var subscribed = false;

		// Subscribe after Aspire's own subscribers so the argument filter below runs after its -mt injection.
		builder.Eventing.Subscribe<BeforeStartEvent>((_, _) =>
		{
			if (!subscribed)
			{
				subscribed = true;
				builder.Eventing.Subscribe<BeforeResourceStartedEvent>((@event, _) =>
				{
					if (@event.Resource is not ExecutableResource { Command: "dotnet" } executable)
					{
						return Task.CompletedTask;
					}

					lock (executable.Annotations)
					{
						executable.Annotations.Add(new CommandLineArgsCallbackAnnotation(StripMultithreadedSwitch));
					}

					return Task.CompletedTask;
				});
			}

			return Task.CompletedTask;
		});

		return builder;
	}

	private static Task StripMultithreadedSwitch(CommandLineArgsCallbackContext context)
	{
		if (context.Args.Count == 0 || context.Args[0] is not BuildCommand)
		{
			return Task.CompletedTask;
		}

		for (var index = context.Args.Count - 1; index >= 0; index--)
		{
			if (context.Args[index] is MultithreadedSwitch)
			{
				context.Args.RemoveAt(index);
				context.Logger.LogInformation(
					"Disabled multithreaded MSBuild for {ResourceName} (workaround for microsoft/aspire#20709).",
					context.Resource.Name);
			}
		}

		return Task.CompletedTask;
	}
}
