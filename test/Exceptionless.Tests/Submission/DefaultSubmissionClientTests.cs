using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Exceptionless.Dependency;
using Exceptionless.Models.Data;
using Exceptionless.Submission;
using Xunit;

namespace Exceptionless.Tests.Submission {
    public class DefaultSubmissionClientTests {
        [Theory]
        [InlineData("session-123", false)]
        [InlineData("user+tag@example.com", true)]
        [InlineData("a+b&c#d", false)]
        [InlineData("a+b&c#d", true)]
        [InlineData("user&close=True", false)]
        [InlineData("Zoë / 100% %2F", true)]
        public async Task SendHeartbeatAsync_WithReservedCharacters_PreservesIdentifierAndCloseFlag(string sessionIdOrUserId, bool closeSession) {
            // Arrange
            using var resolver = DependencyResolver.CreateDefault();
            var config = new ExceptionlessConfiguration(resolver) { ApiKey = "test-api-key" };
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);

            // Act
            await client.SendHeartbeatAsync(sessionIdOrUserId, closeSession, config);

            // Assert
            Assert.NotNull(handler.RequestUri);
            Assert.Empty(handler.RequestUri.Fragment);
            var query = HttpUtility.ParseQueryString(handler.RequestUri.Query);
            Assert.Equal(sessionIdOrUserId, query["id"]);
            Assert.Equal(closeSession.ToString(), query["close"]);
        }

        [Theory]
        [InlineData("ref-123")]
        [InlineData("a?b#c")]
        [InlineData("../../projects")]
        [InlineData("Zoë / 100% %2F")]
        public async Task PostUserDescriptionAsync_WithReservedCharacters_KeepsReferenceIdInItsPathSegment(string referenceId) {
            // Arrange
            using var resolver = DependencyResolver.CreateDefault();
            var config = new ExceptionlessConfiguration(resolver) { ApiKey = "test-api-key" };
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);

            // Act
            await client.PostUserDescriptionAsync(referenceId, new UserDescription("user@example.com", "It broke"), config, resolver.GetJsonSerializer());

            // Assert
            Assert.NotNull(handler.RequestUri);
            Assert.Empty(handler.RequestUri.Query);
            Assert.Empty(handler.RequestUri.Fragment);
            string[] segments = handler.RequestUri.AbsolutePath.Split('/');
            Assert.Equal(new[] { "", "api", "v2", "events", "by-ref" }, segments.Take(5));
            Assert.Equal(referenceId, Uri.UnescapeDataString(segments[5]));
            Assert.Equal("user-description", Assert.Single(segments.Skip(6)));
        }

        [Fact]
        public async Task SendHeartbeatAsync_WithUnpairedSurrogate_SendsReplacementCharacter() {
            // Arrange
            using var resolver = DependencyResolver.CreateDefault();
            var config = new ExceptionlessConfiguration(resolver) { ApiKey = "test-api-key" };
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);

            // Act
            await client.SendHeartbeatAsync("broken\uD83D", false, config);

            // Assert
            Assert.NotNull(handler.RequestUri);
            Assert.Equal("?id=broken%EF%BF%BD&close=False", handler.RequestUri.Query);
        }

        [Fact]
        public async Task PostUserDescriptionAsync_WithUnpairedSurrogate_SendsReplacementCharacter() {
            // Arrange
            using var resolver = DependencyResolver.CreateDefault();
            var config = new ExceptionlessConfiguration(resolver) { ApiKey = "test-api-key" };
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);

            // Act
            await client.PostUserDescriptionAsync("broken\uD83D", new UserDescription("user@example.com", "It broke"), config, resolver.GetJsonSerializer());

            // Assert
            Assert.NotNull(handler.RequestUri);
            Assert.Equal("/api/v2/events/by-ref/broken%EF%BF%BD/user-description", handler.RequestUri.AbsolutePath);
        }

        private sealed class TestSubmissionClient : DefaultSubmissionClient {
            private readonly HttpMessageHandler _handler;

            public TestSubmissionClient(ExceptionlessConfiguration config, HttpMessageHandler handler) : base(config) {
                _handler = handler;
            }

            protected override HttpClient CreateHttpClient(ExceptionlessConfiguration config) => new HttpClient(_handler);
        }

        private sealed class RecordingHandler : HttpMessageHandler {
            public Uri RequestUri { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                RequestUri = request.RequestUri;
                return Task.FromResult(new HttpResponseMessage());
            }
        }
    }
}
