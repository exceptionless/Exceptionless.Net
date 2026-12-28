using System;
using System.Collections.Generic;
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
using Exceptionless.Serializer;
using Exceptionless.Submission;
using Xunit;

namespace Exceptionless.Tests.Submission {
    public class DefaultSubmissionClientTests {
        private static ExceptionlessConfiguration CreateConfig() {
            return new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest",
                ServerUrl = "http://localhost:5000",
                UpdateSettingsWhenIdleInterval = TimeSpan.Zero
            };
        }

        [Fact]
        public async Task PostEventsAsync_SmallPayload_SendsUncompressedJsonWithAuthHeader() {
            // Arrange
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new DefaultJsonSerializer();
            var events = new[] {
                new Event { Type = Event.KnownTypes.Log, Message = "Small payload", Date = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero) }
            };

            // Act
            var response = await client.PostEventsAsync(events, config, serializer);

            // Assert
            Assert.True(response.Success);
            Assert.Equal("http://localhost:5000/api/v2/events", handler.LastRequestUri?.ToString());
            Assert.Equal("Bearer", handler.LastAuthorizationScheme);
            Assert.Equal(config.ApiKey, handler.LastAuthorizationParameter);
            Assert.Equal("application/json", handler.LastContentType);
            Assert.Equal("utf-8", handler.LastContentCharSet);
            Assert.Empty(handler.LastContentEncoding);
            Assert.Equal(serializer.Serialize(events), Encoding.UTF8.GetString(handler.LastBody));
        }

        [Fact]
        public async Task PostEventsAsync_LargePayload_SendsGzippedJsonMatchingSerializedOutput() {
            // Arrange
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new DefaultJsonSerializer();
            var events = Enumerable.Range(0, 40).Select(i => new Event {
                Type = Event.KnownTypes.Log,
                Source = "TestSource",
                Message = $"Large payload event {i}: " + new string('x', 200),
                Date = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero)
            }).ToList();

            // Act
            var response = await client.PostEventsAsync(events, config, serializer);

            // Assert
            Assert.True(response.Success);
            Assert.Equal("application/json", handler.LastContentType);
            Assert.Equal("utf-8", handler.LastContentCharSet);
            Assert.Contains("gzip", handler.LastContentEncoding);

            string expectedJson = serializer.Serialize(events);
            Assert.True(handler.LastBody.Length < Encoding.UTF8.GetByteCount(expectedJson));

            string decompressedJson = DecompressGzip(handler.LastBody);
            Assert.Equal(expectedJson, decompressedJson);
        }

        private static string DecompressGzip(byte[] bytes) {
            using var compressed = new MemoryStream(bytes);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        [Fact]
        public async Task PostEventsAsync_CustomSerializerSubclass_UsesOverriddenSerialize() {
            // Arrange
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new TrackingJsonSerializer();
            var events = new[] { new Event { Type = Event.KnownTypes.Log, Message = "Custom" } };

            // Act
            var response = await client.PostEventsAsync(events, config, serializer);

            // Assert
            Assert.True(response.Success);
            Assert.Equal(1, serializer.SerializeCallCount);
            Assert.Equal("[{\"custom\":true}]", Encoding.UTF8.GetString(handler.LastBody));
        }

        [Fact]
        public async Task PostUserDescriptionAsync_ValidDescription_SendsJsonWithAuthHeader() {
            // Arrange
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new DefaultJsonSerializer();
            var description = new Exceptionless.Models.Data.UserDescription("user@example.com", "Steps to reproduce");

            // Act
            var response = await client.PostUserDescriptionAsync("ref-123", description, config, serializer);

            // Assert
            Assert.True(response.Success);
            Assert.Equal("http://localhost:5000/api/v2/events/by-ref/ref-123/user-description", handler.LastRequestUri?.ToString());
            Assert.Equal("Bearer", handler.LastAuthorizationScheme);
            Assert.Equal(config.ApiKey, handler.LastAuthorizationParameter);
            Assert.Equal(serializer.Serialize(description), Encoding.UTF8.GetString(handler.LastBody));
        }

        [Fact]
        public async Task PostEventsAsync_InvalidUnicode_PreservesOtherEvents() {
            // Arrange
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new DefaultJsonSerializer();
            var events = new[] {
                new Event { Message = "broken\uD83D" },
                new Event { Message = "Perfectly valid event" }
            };

            // Act
            var response = await client.PostEventsAsync(events, config, serializer);

            // Assert
            Assert.True(response.Success);
            Assert.Equal(Encoding.UTF8.GetBytes(serializer.Serialize(events)), handler.LastBody);
        }

        [Fact]
        public async Task PostUserDescriptionAsync_StandaloneSerializer_UsesExactPayload() {
            // Arrange
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new Moq.Mock<IJsonSerializer>();
            var description = new Exceptionless.Models.Data.UserDescription("user@example.com", "Steps to reproduce");
            const string payload = "{\"standalone\":true}";
            serializer.Setup(s => s.Serialize(description, null, 10, true)).Returns(payload);

            // Act
            var response = await client.PostUserDescriptionAsync("ref-123", description, config, serializer.Object);

            // Assert
            Assert.True(response.Success);
            Assert.Equal(Encoding.UTF8.GetBytes(payload), handler.LastBody);
            serializer.Verify(s => s.Serialize(description, null, 10, true), Moq.Times.Once);
        }

#if NETSTANDARD
        [Theory]
        [InlineData("events", false)]
        [InlineData("events", true)]
        [InlineData("description", false)]
        [InlineData("description", true)]
        [InlineData("settings", false)]
        [InlineData("settings", true)]
        [InlineData("heartbeat", false)]
        [InlineData("heartbeat", true)]
        public async Task Requests_WithConfiguredHttpVersionAndPolicy_PreserveBoth(string operation, bool http2) {
            // Arrange
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            Version version = http2 ? HttpVersion.Version20 : HttpVersion.Version11;
            using var client = new TestSubmissionClient(config, handler, http => {
                http.DefaultRequestVersion = version;
                http.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            });
            var serializer = new DefaultJsonSerializer();

            // Act
            switch (operation) {
                case "events":
                    await client.PostEventsAsync(new[] { new Event { Message = "test" } }, config, serializer);
                    break;
                case "description":
                    await client.PostUserDescriptionAsync("ref-123", new Exceptionless.Models.Data.UserDescription("test@example.com", "test"), config, serializer);
                    break;
                case "settings":
                    await client.GetSettingsAsync(config, 0, serializer);
                    break;
                case "heartbeat":
                    await client.SendHeartbeatAsync("session-123", false, config);
                    break;
            }

            // Assert
            Assert.NotNull(handler.LastRequestUri);
            Assert.Equal(version, handler.LastVersion);
            Assert.Equal(HttpVersionPolicy.RequestVersionExact, handler.LastVersionPolicy);
        }
#endif

        [Fact]
        public async Task Requests_SentConcurrentlyWithDifferentKeys_KeepAuthorizationOnTheRequest() {
            // Arrange
            var firstConfig = CreateConfig();
            var secondConfig = CreateConfig();
            secondConfig.ApiKey = "SecondSyntheticApiKeyForTests123456789";
            using var handler = new GatedAuthorizationHandler();
            HttpClient http = null;
            using var client = new TestSubmissionClient(firstConfig, handler, value => http = value);
            var serializer = new DefaultJsonSerializer();

            // Act
            Task first = client.PostEventsAsync(new[] { new Event { Message = "first" } }, firstConfig, serializer);
            Task second = client.SendHeartbeatAsync("session-123", false, secondConfig);
            try {
                Assert.Same(handler.BothArrived.Task, await Task.WhenAny(handler.BothArrived.Task, Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken)));
                Assert.Null(http.DefaultRequestHeaders.Authorization);
            } finally {
                handler.Release.TrySetResult(true);
                await Task.WhenAll(first, second);
            }

            // Assert
            Assert.Equal(firstConfig.ApiKey, handler.EventsAuthorization);
            Assert.Equal(secondConfig.ApiKey, handler.HeartbeatAuthorization);
        }

        private sealed class GatedAuthorizationHandler : HttpMessageHandler {
            private int _arrived;
            public TaskCompletionSource<bool> BothArrived { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource<bool> Release { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public string EventsAuthorization { get; private set; }
            public string HeartbeatAuthorization { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                if (Interlocked.Increment(ref _arrived) is 2)
                    BothArrived.TrySetResult(true);

                await Release.Task;
                if (request.Method == HttpMethod.Post)
                    EventsAuthorization = request.Headers.Authorization?.Parameter;
                else
                    HeartbeatAuthorization = request.Headers.Authorization?.Parameter;

                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("") };
            }
        }

        private sealed class TrackingJsonSerializer : DefaultJsonSerializer {
            public int SerializeCallCount { get; private set; }

            public override string Serialize(object model, string[] exclusions = null, int maxDepth = 10, bool continueOnSerializationError = true) {
                SerializeCallCount++;
                return "[{\"custom\":true}]";
            }
        }

        private sealed class TestSubmissionClient : DefaultSubmissionClient {
            private readonly HttpMessageHandler _handler;
            private readonly Action<HttpClient> _configure;

            public TestSubmissionClient(ExceptionlessConfiguration config, HttpMessageHandler handler, Action<HttpClient> configure = null) : base(config) {
                _handler = handler;
                _configure = configure;
            }

            protected override HttpClient CreateHttpClient(ExceptionlessConfiguration config) {
                var client = new HttpClient(_handler, disposeHandler: false);
                _configure?.Invoke(client);
                return client;
            }
        }

        private sealed class CapturingHttpMessageHandler : HttpMessageHandler {
            public Uri LastRequestUri { get; private set; }
#if NETSTANDARD
            public Version LastVersion { get; private set; }
            public HttpVersionPolicy LastVersionPolicy { get; private set; }
#endif
            public string LastAuthorizationScheme { get; private set; }
            public string LastAuthorizationParameter { get; private set; }
            public string LastContentType { get; private set; }
            public string LastContentCharSet { get; private set; }
            public List<string> LastContentEncoding { get; private set; } = new List<string>();
            public byte[] LastBody { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                LastRequestUri = request.RequestUri;
#if NETSTANDARD
                LastVersion = request.Version;
                LastVersionPolicy = request.VersionPolicy;
#endif
                LastAuthorizationScheme = request.Headers.Authorization?.Scheme;
                LastAuthorizationParameter = request.Headers.Authorization?.Parameter;
                LastContentType = request.Content?.Headers.ContentType?.MediaType;
                LastContentCharSet = request.Content?.Headers.ContentType?.CharSet;
                LastContentEncoding = request.Content?.Headers.ContentEncoding.ToList() ?? new List<string>();
                LastBody = request.Content != null ? await request.Content.ReadAsByteArrayAsync() : Array.Empty<byte>();
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("") };
            }
        }
    }
}
