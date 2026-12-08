using AwesomeAssertions;
using GhostfolioSidekick.AI.Common;

namespace GhostfolioSidekick.PortfolioViewer.WASM.AI.UnitTests.WebLLM
{
	/// <summary>
	/// Tests for the Qwen3 model catalog and its preference-ladder semantics.
	/// </summary>
	public class AiModelCatalogTests
	{
		[Fact]
		public void Options_ShouldBeOrderedLargestToSmallest()
		{
			AiModelCatalog.Options.Should().HaveCount(3);

			for (var i = 1; i < AiModelCatalog.Options.Count; i++)
			{
				AiModelCatalog.Options[i].VramMb.Should().BeLessThan(AiModelCatalog.Options[i - 1].VramMb, "smaller models must come after larger ones");
			}
		}

		[Fact]
		public void DefaultId_ShouldBeLargestOption()
		{
			AiModelCatalog.DefaultId.Should().Be(AiModelCatalog.Options[0].Id);
		}

		[Fact]
		public void PreferenceLadder_Auto_ReturnsAllOptionsInOrder()
		{
			var ladder = AiModelCatalog.PreferenceLadder(AiModelCatalog.Auto);

			ladder.Should().Equal(
				"Qwen3-4B-q4f32_1-MLC",
				"Qwen3-1.7B-q4f32_1-MLC",
				"Qwen3-0.6B-q4f32_1-MLC");
		}

		[Fact]
		public void PreferenceLadder_MiddleSelection_StartsAtSelectedModel()
		{
			var ladder = AiModelCatalog.PreferenceLadder("Qwen3-1.7B-q4f32_1-MLC");

			ladder.Should().Equal(
				"Qwen3-1.7B-q4f32_1-MLC",
				"Qwen3-0.6B-q4f32_1-MLC");
		}

		[Fact]
		public void PreferenceLadder_SmallestModel_HasNoFallbacks()
		{
			var ladder = AiModelCatalog.PreferenceLadder("Qwen3-0.6B-q4f32_1-MLC");

			ladder.Should().Equal("Qwen3-0.6B-q4f32_1-MLC");
		}

		[Fact]
		public void PreferenceLadder_UnknownId_ReturnsFullList()
		{
			var ladder = AiModelCatalog.PreferenceLadder("not-a-model");

			ladder.Should().HaveCount(AiModelCatalog.Options.Count);
			ladder[0].Should().Be(AiModelCatalog.DefaultId);
		}

		[Fact]
		public void IsKnown_ShouldRecognizeAutoAndCatalogIdsOnly()
		{
			AiModelCatalog.IsKnown(AiModelCatalog.Auto).Should().BeTrue();
			AiModelCatalog.Options.Should().AllSatisfy(o => AiModelCatalog.IsKnown(o.Id).Should().BeTrue());

			AiModelCatalog.IsKnown("not-a-model").Should().BeFalse();
			AiModelCatalog.IsKnown(null).Should().BeFalse();
		}

		[Fact]
		public void ResolveForServer_ExplicitSelection_IsHonored()
		{
			AiModelCatalog.ResolveForServer("Qwen3-1.7B-q4f32_1-MLC").Should().Be(AiModelCatalog.Options[1]);
		}

		[Fact]
		public void ResolveForServer_AutoOrUnknown_FallsBackToLightest()
		{
			AiModelCatalog.ResolveForServer(AiModelCatalog.Auto).Should().Be(AiModelCatalog.Options[^1]);
			AiModelCatalog.ResolveForServer("not-a-model").Should().Be(AiModelCatalog.Options[^1]);
			AiModelCatalog.ResolveForServer(null).Should().Be(AiModelCatalog.Options[^1]);
		}

		[Fact]
		public void FindByGgufFile_MatchesCaseInsensitive()
		{
			AiModelCatalog.FindByGgufFile("qwen3-4b-q4_k_m.gguf").Should().Be(AiModelCatalog.Options[0]);
			AiModelCatalog.FindByGgufFile(null).Should().BeNull();
			AiModelCatalog.FindByGgufFile("nope.gguf").Should().BeNull();
		}

		[Fact]
		public void Options_HaveDistinctGgufFiles()
		{
			var files = AiModelCatalog.Options.Select(o => o.GgufFile).ToList();

			files.Should().HaveCount(3);
			files.Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(3);
		}
	}
}
