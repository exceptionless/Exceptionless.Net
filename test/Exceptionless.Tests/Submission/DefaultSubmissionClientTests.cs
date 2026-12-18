using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Exceptionless.Dependency;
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
        public async Task SendHeartbeatAsync_PreservesIdentifierAndCloseFlag(string sessionIdOrUserId, bool closeSession) {
            using var resolver = DependencyResolver.CreateDefault();
            var config = new ExceptionlessConfiguration(resolver) { ApiKey = "test-api-key" };
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);

            await client.SendHeartbeatAsync(sessionIdOrUserId, closeSession, config);

            Assert.NotNull(handler.RequestUri);
            Assert.Empty(handler.RequestUri.Fragment);
            var query = HttpUtility.ParseQueryString(handler.RequestUri.Query);
            Assert.Equal(sessionIdOrUserId, query["id"]);
            Assert.Equal(closeSession.ToString(), query["close"]);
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
