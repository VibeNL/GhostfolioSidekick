using AwesomeAssertions;
using GhostfolioSidekick.PortfolioViewer.WASM.Services;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;
using Moq;

namespace GhostfolioSidekick.PortfolioViewer.WASM.UnitTests.Services
{
	public class SyncTrackingServiceTests
	{
		private readonly Mock<IJSRuntime> _jsRuntimeMock;
		private readonly SyncTrackingService _syncTrackingService;

		public SyncTrackingServiceTests()
		{
			_jsRuntimeMock = new Mock<IJSRuntime>();
			_syncTrackingService = new SyncTrackingService(_jsRuntimeMock.Object);
		}

		[Fact]
		public async Task GetLastSyncTimeAsync_WhenNoStoredValue_ReturnsNull()
		{
			// Arrange
			_jsRuntimeMock.Setup(js => js.InvokeAsync<string?>(It.IsAny<string>(), It.IsAny<object?[]?>()))
						 .ReturnsAsync((string?)null);

			// Act
			var result = await _syncTrackingService.GetLastSyncTimeAsync();

			// Assert
			Assert.Null(result);
		}

		[Fact]
		public async Task GetLastSyncTimeAsync_WhenValidStoredValue_ReturnsDateTime()
		{
			// Arrange
			var expectedDate = DateTime.UtcNow;
			var isoString = expectedDate.ToString("O");
			_jsRuntimeMock.Setup(js => js.InvokeAsync<string?>(It.IsAny<string>(), It.IsAny<object?[]?>()))
						 .ReturnsAsync(isoString);

			// Act
			var result = await _syncTrackingService.GetLastSyncTimeAsync();

			// Assert
			Assert.NotNull(result);
			Assert.Equal(expectedDate, result.Value, TimeSpan.FromSeconds(1)); // Allow small time difference
		}

		[Fact]
		public async Task GetLastSyncTimeAsync_WhenInvalidStoredValue_ReturnsNull()
		{
			// Arrange
			_jsRuntimeMock.Setup(js => js.InvokeAsync<string?>(It.IsAny<string>(), It.IsAny<object?[]?>()))
						 .ReturnsAsync("invalid-date-string");

			// Act
			var result = await _syncTrackingService.GetLastSyncTimeAsync();

			// Assert
			Assert.Null(result);
		}

		[Fact]
		public async Task SetLastSyncTimeAsync_CallsLocalStorageSetItem()
		{
			// Arrange
			var syncTime = DateTime.UtcNow;

			// Act
			await _syncTrackingService.SetLastSyncTimeAsync(syncTime);

			// Assert
			// InvokeVoidAsync dispatches the interface method InvokeAsync<IJSVoidResult> (Microsoft.JSInterop.Infrastructure);
			// Moq ignores generic type arguments when matching, so the setup must use the exact dispatched signature.
			_jsRuntimeMock.Verify(js => js.InvokeAsync<IJSVoidResult>(It.IsAny<string>(), It.IsAny<object?[]?>()), Times.Once);
		}

		[Fact]
		public async Task HasEverSyncedAsync_WhenNoStoredValue_ReturnsFalse()
		{
			// Arrange
			_jsRuntimeMock.Setup(js => js.InvokeAsync<string?>(It.IsAny<string>(), It.IsAny<object?[]?>()))
						 .ReturnsAsync((string?)null);

			// Act
			var result = await _syncTrackingService.HasEverSyncedAsync();

			// Assert
			Assert.False(result);
		}

		[Fact]
		public async Task HasEverSyncedAsync_WhenValidStoredValue_ReturnsTrue()
		{
			// Arrange
			var isoString = DateTime.UtcNow.ToString("O");
			_jsRuntimeMock.Setup(js => js.InvokeAsync<string?>(It.IsAny<string>(), It.IsAny<object?[]?>()))
						 .ReturnsAsync(isoString);

			// Act
			var result = await _syncTrackingService.HasEverSyncedAsync();

			// Assert
			Assert.True(result);
		}

		[Fact]
		public async Task GetLastSyncTimeAsync_WhenJSRuntimeThrows_ReturnsNull()
		{
			// Arrange
			_jsRuntimeMock.Setup(js => js.InvokeAsync<string?>(It.IsAny<string>(), It.IsAny<object?[]?>()))
						 .ThrowsAsync(new InvalidOperationException());

			// Act
			var result = await _syncTrackingService.GetLastSyncTimeAsync();

			// Assert
			Assert.Null(result);
		}

		[Fact]
		public async Task SetLastSyncTimeAsync_WhenJSRuntimeThrows_DoesNotThrow()
		{
			// Arrange
			var syncTime = DateTime.UtcNow;
			// InvokeVoidAsync dispatches InvokeAsync<IJSVoidResult>; Moq ignores generic type arguments, so an
			// InvokeAsync<object> setup would hijack the call and fail the return-type cast instead of throwing.
			_jsRuntimeMock.Setup(js => js.InvokeAsync<IJSVoidResult>(It.IsAny<string>(), It.IsAny<object?[]?>()))
						 .ThrowsAsync(new InvalidOperationException());

			// Act
			var action = async () => await _syncTrackingService.SetLastSyncTimeAsync(syncTime);

			// Assert
			await action.Should().NotThrowAsync();
		}
	}
}