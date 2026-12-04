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
	}
}
