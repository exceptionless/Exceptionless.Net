using System;
using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Serializer;
using Exceptionless.Submission;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Submission {
    public class DefaultSubmissionClientRequestTests {
        private const string ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest";
        private const string OtherApiKey = "OtherApiKeyForTests12345678901234567890";

        [Theory]
        [InlineData("events")]
        [InlineData("description")]
        [InlineData("settings")]
        [InlineData("heartbeat")]
        public async Task SendAsync_AnyOperation_SendsApiKeyOnRequestOnly(string operation) {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);

            // Act
            await SendAsync(operation, client, config);

            // Assert
            var request = Assert.Single(handler.Requests);
            Assert.Equal("Bearer " + ApiKey, request.Authorization);
            Assert.Null(client.HttpClient.DefaultRequestHeaders.Authorization);
        }

        [Fact(Timeout = 30000)]
        public async Task PostEventsAsync_OverlappingRequestsWithDifferentApiKeys_SendsOwnApiKeyOnEachRequest() {
            // Arrange
            var firstConfig = CreateConfig("http://first.localhost", ApiKey);
            var secondConfig = CreateConfig("http://second.localhost", OtherApiKey);
            var handler = new RecordingHandler(holdUntilRequestCount: 2);
            using var registration = TestContext.Current.CancellationToken.Register(handler.Cancel);
            using var client = new TestSubmissionClient(firstConfig, handler);
            var serializer = new DefaultJsonSerializer();

            // Act
            var first = client.PostEventsAsync(new[] { new Event { Message = "first" } }, firstConfig, serializer);
            var second = client.PostEventsAsync(new[] { new Event { Message = "second" } }, secondConfig, serializer);
            await Task.WhenAll(first, second);

            // Assert
            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal("Bearer " + ApiKey, handler.Requests.Single(r => String.Equals(r.Uri.Host, "first.localhost")).Authorization);
            Assert.Equal("Bearer " + OtherApiKey, handler.Requests.Single(r => String.Equals(r.Uri.Host, "second.localhost")).Authorization);
        }

        [Theory]
        [InlineData("events")]
        [InlineData("description")]
        [InlineData("settings")]
        [InlineData("heartbeat")]
        public async Task SendAsync_AnyOperation_DisposesRequestAndResponse(string operation) {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);

            // Act
            await SendAsync(operation, client, config);

            // Assert
            Assert.True(handler.ResponseContent.IsDisposed);
            Assert.Throws<ObjectDisposedException>(() => handler.Requests.Single().Message.Method = HttpMethod.Head);
        }

        [Theory]
        [InlineData("events")]
        [InlineData("description")]
        public async Task SendAsync_PostWithCustomHttpClient_CallsOverriddenSendAsync(string operation) {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler, createHttpClient: h => new TenantHttpClient(h));

            // Act
            await SendAsync(operation, client, config);

            // Assert
            var request = Assert.Single(handler.Requests);
            Assert.Equal("tenant-1", Assert.Single(request.Message.Headers.GetValues("X-Tenant")));
        }

#if NETSTANDARD
        [Theory]
        [InlineData("events")]
        [InlineData("description")]
        [InlineData("settings")]
        [InlineData("heartbeat")]
        public async Task SendAsync_ClientWithDefaultRequestVersion_UsesClientVersionAndPolicy(string operation) {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler, http => {
                http.DefaultRequestVersion = HttpVersion.Version20;
                http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            });

            // Act
            await SendAsync(operation, client, config);

            // Assert
            var request = Assert.Single(handler.Requests);
            Assert.Equal(HttpVersion.Version20, request.Message.Version);
            Assert.Equal(HttpVersionPolicy.RequestVersionExact, request.Message.VersionPolicy);
        }
#endif

        [Fact]
        public async Task PostEventsAsync_SmallPayload_SendsUncompressedJson() {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new DefaultJsonSerializer();
            var events = new[] { new Event { Type = Event.KnownTypes.Log, Message = "Zo\u00eb \uD83D\uDE80" } };

            // Act
            var response = await client.PostEventsAsync(events, config, serializer);

            // Assert
            Assert.True(response.Success);
            var request = Assert.Single(handler.Requests);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("http://localhost:5000/api/v2/events", request.Uri.ToString());
            Assert.Equal("application/json; charset=utf-8", request.ContentType);
            Assert.Empty(request.ContentEncoding);
            Assert.Equal(serializer.Serialize(events), Encoding.UTF8.GetString(request.Body));
        }

        [Fact]
        public async Task PostEventsAsync_PayloadLargerThanFourKilobytes_SendsGzippedJson() {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new DefaultJsonSerializer();
            var events = new[] { new Event { Type = Event.KnownTypes.Log, Message = new string('x', 1024 * 4) } };

            // Act
            var response = await client.PostEventsAsync(events, config, serializer);

            // Assert
            Assert.True(response.Success);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("application/json; charset=utf-8", request.ContentType);
            Assert.Equal("gzip", Assert.Single(request.ContentEncoding));
            Assert.Equal(serializer.Serialize(events), Decompress(request.Body));
        }

        [Fact]
        public async Task PostEventsAsync_MessageWithUnpairedSurrogate_SendsReplacementCharacter() {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);
            var events = new[] { new Event { Message = "broken\uD83D" }, new Event { Message = "valid" } };

            // Act
            var response = await client.PostEventsAsync(events, config, new DefaultJsonSerializer());

            // Assert
            Assert.True(response.Success);
            string json = Encoding.UTF8.GetString(Assert.Single(handler.Requests).Body);
            Assert.Contains("\"message\":\"broken\uFFFD\"", json);
            Assert.Contains("\"message\":\"valid\"", json);
        }

        [Fact]
        public async Task PostEventsAsync_ErrorResponseWithJsonMessage_ReturnsStatusCodeAndMessage() {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler(HttpStatusCode.BadRequest, "{\"message\":\"Invalid event\"}");
            using var client = new TestSubmissionClient(config, handler);

            // Act
            var response = await client.PostEventsAsync(new[] { new Event { Message = "test" } }, config, new DefaultJsonSerializer());

            // Assert
            Assert.False(response.Success);
            Assert.True(response.BadRequest);
            Assert.Equal("Invalid event", response.Message);
        }

        [Fact]
        public async Task PostEventsAsync_HandlerThrows_ReturnsServerErrorWithException() {
            // Arrange
            var config = CreateConfig();
            var exception = new HttpRequestException("Connection refused");
            using var client = new TestSubmissionClient(config, new ThrowingHandler(exception));

            // Act
            var response = await client.PostEventsAsync(new[] { new Event { Message = "test" } }, config, new DefaultJsonSerializer());

            // Assert
            Assert.Equal(500, response.StatusCode);
            Assert.Same(exception, response.Exception);
        }

        [Fact]
        public async Task PostEventsAsync_SerializerThrows_PropagatesException() {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);
            var events = new[] { new Event { Message = "test" } };
            var serializer = new Mock<IJsonSerializer>(MockBehavior.Strict);
            serializer.Setup(s => s.Serialize(It.IsAny<object>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<bool>())).Throws(new InvalidOperationException("Serializer failed"));

            // Act
            var exception = await Record.ExceptionAsync(async () => await client.PostEventsAsync(events, config, serializer.Object));

            // Assert
            Assert.IsType<InvalidOperationException>(exception);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task PostUserDescriptionAsync_SerializerThrows_PropagatesException() {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);
            var description = new UserDescription("user@example.com", "Steps to reproduce");
            var serializer = new Mock<IJsonSerializer>(MockBehavior.Strict);
            serializer.Setup(s => s.Serialize(It.IsAny<object>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<bool>())).Throws(new InvalidOperationException("Serializer failed"));

            // Act
            var exception = await Record.ExceptionAsync(async () => await client.PostUserDescriptionAsync("ref-123", description, config, serializer.Object));

            // Assert
            Assert.IsType<InvalidOperationException>(exception);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task PostUserDescriptionAsync_CustomSerializer_SendsSerializerOutput() {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler();
            using var client = new TestSubmissionClient(config, handler);
            var description = new UserDescription("user@example.com", "Steps to reproduce");
            var serializer = new Mock<IJsonSerializer>(MockBehavior.Strict);
            serializer.Setup(s => s.Serialize(It.IsAny<object>(), It.IsAny<string[]>(), It.IsAny<int>(), It.IsAny<bool>())).Returns("{\"custom\":true}");

            // Act
            var response = await client.PostUserDescriptionAsync("ref-123", description, config, serializer.Object);

            // Assert
            Assert.True(response.Success);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("http://localhost:5000/api/v2/events/by-ref/ref-123/user-description", request.Uri.ToString());
            Assert.Equal("{\"custom\":true}", Encoding.UTF8.GetString(request.Body));
        }

        [Fact]
        public async Task GetSettingsAsync_OkResponse_ReturnsSettingsAndVersion() {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler(HttpStatusCode.OK, "{\"version\":5,\"settings\":{\"FeatureX\":\"true\"}}");
            using var client = new TestSubmissionClient(config, handler);

            // Act
            var response = await client.GetSettingsAsync(config, 4, new DefaultJsonSerializer());

            // Assert
            Assert.True(response.Success);
            Assert.Equal(5, response.SettingsVersion);
            Assert.Equal("true", response.Settings["FeatureX"]);
            var request = Assert.Single(handler.Requests);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("http://localhost:5000/api/v2/projects/config?v=4", request.Uri.ToString());
        }

        [Theory]
        [InlineData(HttpStatusCode.NotModified, "", "Settings have not been modified.")]
        [InlineData(HttpStatusCode.OK, "", "Invalid configuration settings.")]
        [InlineData(HttpStatusCode.BadRequest, "{\"message\":\"Invalid version\"}", "Invalid version")]
        public async Task GetSettingsAsync_ResponseWithoutSettings_ReturnsFailureWithMessage(HttpStatusCode statusCode, string body, string expectedMessage) {
            // Arrange
            var config = CreateConfig();
            var handler = new RecordingHandler(statusCode, body);
            using var client = new TestSubmissionClient(config, handler);

            // Act
            var response = await client.GetSettingsAsync(config, 4, new DefaultJsonSerializer());

            // Assert
            Assert.False(response.Success);
            Assert.Null(response.Settings);
            Assert.Equal(expectedMessage, response.Message);
        }

        private static ExceptionlessConfiguration CreateConfig(string serverUrl = "http://localhost:5000", string apiKey = ApiKey) {
            return new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = apiKey,
                ServerUrl = serverUrl,
                UpdateSettingsWhenIdleInterval = TimeSpan.Zero
            };
        }

        private static Task SendAsync(string operation, DefaultSubmissionClient client, ExceptionlessConfiguration config) {
            var serializer = new DefaultJsonSerializer();
            switch (operation) {
                case "events":
                    return client.PostEventsAsync(new[] { new Event { Message = "test" } }, config, serializer);
                case "description":
                    return client.PostUserDescriptionAsync("ref-123", new UserDescription("user@example.com", "test"), config, serializer);
                case "settings":
                    return client.GetSettingsAsync(config, 0, serializer);
                case "heartbeat":
                    return client.SendHeartbeatAsync("session-123", false, config);
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        private static string Decompress(byte[] body) {
            using var gzip = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private sealed class TestSubmissionClient : DefaultSubmissionClient {
            private readonly HttpMessageHandler _handler;
            private readonly Action<HttpClient> _configure;
            private readonly Func<HttpMessageHandler, HttpClient> _createHttpClient;

            public TestSubmissionClient(ExceptionlessConfiguration config, HttpMessageHandler handler, Action<HttpClient> configure = null, Func<HttpMessageHandler, HttpClient> createHttpClient = null) : base(config) {
                _handler = handler;
                _configure = configure;
                _createHttpClient = createHttpClient ?? (h => new HttpClient(h));
            }

            public HttpClient HttpClient { get; private set; }

            protected override HttpClient CreateHttpClient(ExceptionlessConfiguration config) {
                HttpClient = _createHttpClient(_handler);
                _configure?.Invoke(HttpClient);
                return HttpClient;
            }
        }

        private sealed class TenantHttpClient : HttpClient {
            public TenantHttpClient(HttpMessageHandler handler) : base(handler) {}

            public override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                request.Headers.Add("X-Tenant", "tenant-1");
                return base.SendAsync(request, cancellationToken);
            }
        }

        private sealed class RecordedRequest {
            public HttpRequestMessage Message { get; set; }
            public HttpMethod Method { get; set; }
            public Uri Uri { get; set; }
            public string Authorization { get; set; }
            public string ContentType { get; set; }
            public string[] ContentEncoding { get; set; }
            public byte[] Body { get; set; }
        }

        private sealed class RecordingHandler : HttpMessageHandler {
            private readonly HttpStatusCode _statusCode;
            private readonly string _responseBody;
            private readonly int _holdUntilRequestCount;
            private readonly TaskCompletionSource<bool> _release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _requestCount;

            public RecordingHandler(HttpStatusCode statusCode = HttpStatusCode.Accepted, string responseBody = "", int holdUntilRequestCount = 1) {
                _statusCode = statusCode;
                _responseBody = responseBody;
                _holdUntilRequestCount = holdUntilRequestCount;
            }

            public ConcurrentQueue<RecordedRequest> Requests { get; } = new ConcurrentQueue<RecordedRequest>();
            public TrackingContent ResponseContent { get; private set; }

            public void Cancel() {
                _release.TrySetCanceled();
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                Requests.Enqueue(new RecordedRequest {
                    Message = request,
                    Method = request.Method,
                    Uri = request.RequestUri,
                    Authorization = request.Headers.Authorization?.ToString(),
                    ContentType = request.Content?.Headers.ContentType?.ToString(),
                    ContentEncoding = request.Content?.Headers.ContentEncoding.ToArray(),
                    Body = request.Content != null ? await request.Content.ReadAsByteArrayAsync() : null
                });

                if (Interlocked.Increment(ref _requestCount) >= _holdUntilRequestCount)
                    _release.TrySetResult(true);

                await _release.Task;
                ResponseContent = new TrackingContent(_responseBody);
                return new HttpResponseMessage(_statusCode) { Content = ResponseContent };
            }
        }

        private sealed class TrackingContent : StringContent {
            public TrackingContent(string content) : base(content) {}

            public bool IsDisposed { get; private set; }

            protected override void Dispose(bool disposing) {
                IsDisposed = true;
                base.Dispose(disposing);
            }
        }

        private sealed class ThrowingHandler : HttpMessageHandler {
            private readonly Exception _exception;

            public ThrowingHandler(Exception exception) {
                _exception = exception;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                throw _exception;
            }
        }
    }
}
