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
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new DefaultJsonSerializer();
            var events = new[] {
                new Event { Type = Event.KnownTypes.Log, Message = "Small payload", Date = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero) }
            };

            var response = await client.PostEventsAsync(events, config, serializer);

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

            var response = await client.PostEventsAsync(events, config, serializer);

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
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new TrackingJsonSerializer();
            var events = new[] { new Event { Type = Event.KnownTypes.Log, Message = "Custom" } };

            var response = await client.PostEventsAsync(events, config, serializer);

            Assert.True(response.Success);
            Assert.Equal(1, serializer.SerializeCallCount);
            Assert.Equal("[{\"custom\":true}]", Encoding.UTF8.GetString(handler.LastBody));
        }

        [Fact]
        public async Task PostUserDescriptionAsync_SendsJsonWithAuthHeader() {
            var config = CreateConfig();
            var handler = new CapturingHttpMessageHandler();
            using var client = new TestSubmissionClient(config, handler);
            var serializer = new DefaultJsonSerializer();
            var description = new Exceptionless.Models.Data.UserDescription("user@example.com", "Steps to reproduce");

            var response = await client.PostUserDescriptionAsync("ref-123", description, config, serializer);

            Assert.True(response.Success);
            Assert.Equal("http://localhost:5000/api/v2/events/by-ref/ref-123/user-description", handler.LastRequestUri?.ToString());
            Assert.Equal("Bearer", handler.LastAuthorizationScheme);
            Assert.Equal(config.ApiKey, handler.LastAuthorizationParameter);
            Assert.Equal(serializer.Serialize(description), Encoding.UTF8.GetString(handler.LastBody));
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

            public TestSubmissionClient(ExceptionlessConfiguration config, HttpMessageHandler handler) : base(config) {
                _handler = handler;
            }

            protected override HttpClient CreateHttpClient(ExceptionlessConfiguration config) {
                return new HttpClient(_handler, disposeHandler: false);
            }
        }

        private sealed class CapturingHttpMessageHandler : HttpMessageHandler {
            public Uri LastRequestUri { get; private set; }
            public string LastAuthorizationScheme { get; private set; }
            public string LastAuthorizationParameter { get; private set; }
            public string LastContentType { get; private set; }
            public string LastContentCharSet { get; private set; }
            public List<string> LastContentEncoding { get; private set; } = new List<string>();
            public byte[] LastBody { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
                LastRequestUri = request.RequestUri;
                LastAuthorizationScheme = request.Headers.Authorization?.Scheme;
                LastAuthorizationParameter = request.Headers.Authorization?.Parameter;
                LastContentType = request.Content?.Headers.ContentType?.MediaType;
                LastContentCharSet = request.Content?.Headers.ContentType?.CharSet;
                LastContentEncoding = request.Content?.Headers.ContentEncoding.ToList() ?? new List<string>();
                LastBody = request.Content != null ? await request.Content.ReadAsByteArrayAsync().ConfigureAwait(false) : Array.Empty<byte>();
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("") };
            }
        }
    }
}
