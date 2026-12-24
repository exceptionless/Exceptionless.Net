#if NET10_0_OR_GREATER
using Exceptionless.Extensions.Logging;
using Xunit;

namespace Exceptionless.Tests.Platforms {
    public class LoggerProviderTests {
        [Fact]
        public void Constructor_WithConfigureAction_DoesNotUseTheSharedDefaultClient() {
            // Arrange
            ExceptionlessConfiguration configured = null;

            // Act
            using var provider = new ExceptionlessLoggerProvider(c => configured = c);

            // Assert
            Assert.NotNull(configured);
            Assert.NotSame(ExceptionlessClient.Default.Configuration, configured);
        }
    }
}
#endif
