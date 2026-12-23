using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using Exceptionless.Configuration;
using Exceptionless.Dependency;
using Exceptionless.Extensions;
using Exceptionless.Json.Linq;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Serializer;
using Exceptionless.Submission.Net;

namespace Exceptionless.Submission {
    public class DefaultSubmissionClient : ISubmissionClient, IDisposable {
        private const int CompressionThresholdBytes = 1024 * 4;
        // The legacy target frameworks do not expose these public properties, even when running on a newer .NET runtime.
        private static readonly PropertyInfo _defaultRequestVersion = typeof(HttpClient).GetProperty("DefaultRequestVersion");
        private static readonly PropertyInfo _defaultVersionPolicy = typeof(HttpClient).GetProperty("DefaultVersionPolicy");
        private static readonly PropertyInfo _requestVersionPolicy = typeof(HttpRequestMessage).GetProperty("VersionPolicy");
        private readonly Lazy<HttpClient> _client;
        private volatile Tuple<string, AuthenticationHeaderValue> _cachedAuthHeader;
        private volatile Tuple<string, string, string> _cachedServiceEndPoint;
        private volatile Tuple<string, string> _cachedConfigEndPoint;
        private volatile Tuple<string, string> _cachedHeartbeatEndPoint;

        public DefaultSubmissionClient(ExceptionlessConfiguration config) {
            _client = new Lazy<HttpClient>(() => CreateHttpClient(config));
        }

        public async Task<SubmissionResponse> PostEventsAsync(IEnumerable<Event> events, ExceptionlessConfiguration config, IJsonSerializer serializer) {
            if (!config.IsValid)
                return SubmissionResponse.InvalidClientConfig500;

            string url = GetEventsEndPoint(config);

            HttpResponseMessage response;
            try {
                using (HttpContent content = CreateJsonContent(events, serializer))
                using (var request = CreateRequest(HttpMethod.Post, url, config.ApiKey, content)) {
                    response = await _client.Value.SendAsync(request).ConfigureAwait(false);
                }
            } catch (Exception ex) {
                return new SubmissionResponse(500, message: ex.GetMessage(), exception: ex);
            }

            using (response) {
                if (Int32.TryParse(GetSettingsVersionHeader(response.Headers), out int settingsVersion))
                    await SettingsManager.CheckVersionAsync(settingsVersion, config).ConfigureAwait(false);

                string message = await GetResponseMessageAsync(response).ConfigureAwait(false);
                if ((int)response.StatusCode == 200 && "OK".Equals(message, StringComparison.OrdinalIgnoreCase)) {
                    return SubmissionResponse.Ok200;
                }

                return new SubmissionResponse((int)response.StatusCode, message);
            }
        }

        public async Task<SubmissionResponse> PostUserDescriptionAsync(string referenceId, UserDescription description, ExceptionlessConfiguration config, IJsonSerializer serializer) {
            if (!config.IsValid)
                return SubmissionResponse.InvalidClientConfig500;

            string url = $"{GetServiceEndPoint(config)}/events/by-ref/{referenceId}/user-description";

            HttpResponseMessage response;
            try {
                using (HttpContent content = CreateJsonContent(description, serializer))
                using (var request = CreateRequest(HttpMethod.Post, url, config.ApiKey, content)) {
                    response = await _client.Value.SendAsync(request).ConfigureAwait(false);
                }
            } catch (Exception ex) {
                return new SubmissionResponse(500, message: ex.GetMessage(), exception: ex);
            }

            using (response) {
                if (Int32.TryParse(GetSettingsVersionHeader(response.Headers), out int settingsVersion))
                    await SettingsManager.CheckVersionAsync(settingsVersion, config).ConfigureAwait(false);

                string message = await GetResponseMessageAsync(response).ConfigureAwait(false);
                if ((int)response.StatusCode == 200 && "OK".Equals(message, StringComparison.OrdinalIgnoreCase)) {
                    return SubmissionResponse.Ok200;
                }

                return new SubmissionResponse((int)response.StatusCode, message);
            }
        }

        public async Task<SettingsResponse> GetSettingsAsync(ExceptionlessConfiguration config, int version, IJsonSerializer serializer) {
            if (!config.IsValid)
                return SettingsResponse.InvalidClientConfig;

            string url = $"{GetConfigServiceEndPoint(config)}/projects/config?v={version.ToString(CultureInfo.InvariantCulture)}";

            HttpResponseMessage response;
            try {
                using (var request = CreateRequest(HttpMethod.Get, url, config.ApiKey)) {
                    response = await _client.Value.SendAsync(request).ConfigureAwait(false);
                }
            } catch (Exception ex) {
                return new SettingsResponse(false, message: ex.GetMessage(), exception: ex);
            }

            using (response) {
                if (response != null && response.StatusCode == HttpStatusCode.NotModified)
                    return SettingsResponse.NotModified;

                if (response == null || response.StatusCode != HttpStatusCode.OK) {
                    string message = await GetResponseMessageAsync(response).ConfigureAwait(false);
                    return new SettingsResponse(false, message: message);
                }

                string json = await GetResponseTextAsync(response).ConfigureAwait(false);
                if (String.IsNullOrWhiteSpace(json))
                    return SettingsResponse.InvalidConfig;

                var settings = serializer.Deserialize<ClientConfiguration>(json);
                return new SettingsResponse(true, settings.Settings, settings.Version);
            }
        }

        public async Task SendHeartbeatAsync(string sessionIdOrUserId, bool closeSession, ExceptionlessConfiguration config) {
            if (!config.IsValid)
                return;

            string url = $"{GetHeartbeatServiceEndPoint(config)}/events/session/heartbeat?id={sessionIdOrUserId}&close={closeSession.ToString(CultureInfo.InvariantCulture)}";
            try {
                using (var request = CreateRequest(HttpMethod.Get, url, config.ApiKey)) {
                    using (await _client.Value.SendAsync(request).ConfigureAwait(false)) { }
                }
            } catch (Exception ex) {
                var log = config.Resolver.GetLog();
                log.Error(String.Concat("Error submitting heartbeat: ", ex.GetMessage()), exception: ex);
            }
        }

        private HttpRequestMessage CreateRequest(HttpMethod method, string url, string apiKey, HttpContent content = null) {
            var client = _client.Value;
            var request = new HttpRequestMessage(method, url) { Content = content };
            if (_defaultRequestVersion?.GetValue(client) is Version version)
                request.Version = version;
            if (_defaultVersionPolicy != null && _requestVersionPolicy != null)
                _requestVersionPolicy.SetValue(request, _defaultVersionPolicy.GetValue(client));

            request.Headers.Authorization = GetAuthorizationHeader(apiKey);
            return request;
        }

        private static HttpContent CreateJsonContent(object payload, IJsonSerializer serializer) {
            if (payload == null)
                throw new ArgumentNullException(nameof(payload));

            if (serializer != null && serializer.GetType() == typeof(DefaultJsonSerializer)) {
                using (var stream = new ThresholdGzipStream(CompressionThresholdBytes)) {
                    ((DefaultJsonSerializer)serializer).SerializeToStream(payload, stream);
                    return stream.CreateHttpContent();
                }
            }

            string data = serializer.Serialize(payload);
            HttpContent content = new StringContent(data, Encoding.UTF8, "application/json");

            // don't compress data smaller than 4kb
            if (data.Length > CompressionThresholdBytes)
                content = new GzipContent(content);

            return content;
        }

        private AuthenticationHeaderValue GetAuthorizationHeader(string apiKey) {
            var cached = _cachedAuthHeader;
            if (cached != null && String.Equals(cached.Item1, apiKey, StringComparison.Ordinal))
                return cached.Item2;

            var header = new AuthenticationHeaderValue(ExceptionlessHeaders.Bearer, apiKey);
            _cachedAuthHeader = Tuple.Create(apiKey, header);
            return header;
        }

        protected virtual HttpClient CreateHttpClient(ExceptionlessConfiguration config) {
#if NET45
            var handler = new WebRequestHandler { UseDefaultCredentials = true };
#else
            var handler = new HttpClientHandler();
            try {
                handler.UseDefaultCredentials = true;
            } catch (PlatformNotSupportedException) { }
#endif

            var callback = config.ServerCertificateValidationCallback;
            if (callback != null) {
#if NET45
                handler.ServerCertificateValidationCallback = (s,c,ch,p) => Validate(s,c,ch,p,callback);
#else
                handler.ServerCertificateCustomValidationCallback = (m,c,ch,p) => Validate(m,c,ch,p,callback);
#endif
            }

            if (handler.SupportsAutomaticDecompression)
                handler.AutomaticDecompression = DecompressionMethods.Deflate | DecompressionMethods.GZip | DecompressionMethods.None;

            if (handler.SupportsRedirectConfiguration)
                handler.AllowAutoRedirect = true;

            if (handler.SupportsProxy && config.Proxy != null)
                handler.Proxy = config.Proxy;

            var client = new HttpClient(handler, true);
            client.DefaultRequestHeaders.ConnectionClose = true;
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.ExpectContinue = false;
            client.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);

            return client;
        }

#if NET45
        private static bool Validate(object sender, X509Certificate certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors, Func<CertificateData, bool> callback) {
            var certData = new CertificateData(sender, certificate, chain, sslPolicyErrors);
            return callback(certData);
        }
#else
        private static bool Validate(HttpRequestMessage httpRequestMessage, X509Certificate2 certificate, X509Chain chain, SslPolicyErrors sslPolicyErrors, Func<CertificateData, bool> callback) {
            var certData = new CertificateData(httpRequestMessage, certificate, chain, sslPolicyErrors);
            return callback(certData);
        }
#endif

        private async Task<string> GetResponseMessageAsync(HttpResponseMessage response) {
            if (response == null || response.IsSuccessStatusCode)
                return null;

            int statusCode = (int)response.StatusCode;
            if (statusCode == 401)
                return "401 Unauthorized.";
            if (statusCode == 404)
                return "404 Page not found.";

            string responseText = await GetResponseTextAsync(response).ConfigureAwait(false);
            string message = responseText.Length < 500 ? responseText : "";

            if (responseText.Trim().StartsWith("{")) {
                try {
                    var responseJson = JObject.Parse(responseText);
                    message = responseJson["message"].Value<string>();
                } catch { }
            }

            return !String.IsNullOrEmpty(message) ? message : $"{statusCode.ToString(CultureInfo.InvariantCulture)} {response.ReasonPhrase}";
        }

        private async Task<string> GetResponseTextAsync(HttpResponseMessage response) {
            try {
                return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            } catch {}

            return null;
        }

        private string GetSettingsVersionHeader(HttpResponseHeaders headers) {
            if (headers != null && headers.TryGetValues(ExceptionlessHeaders.ConfigurationVersion, out var values))
                return values.FirstOrDefault();

            return null;
        }

        private string GetEventsEndPoint(ExceptionlessConfiguration config) {
            string serverUrl = config.ServerUrl;
            var cached = _cachedServiceEndPoint;
            if (cached != null && String.Equals(cached.Item1, serverUrl, StringComparison.Ordinal))
                return cached.Item3;

            string serviceEndPoint = BuildApiV2EndPoint(serverUrl);
            string eventsUrl = $"{serviceEndPoint}/events";
            _cachedServiceEndPoint = Tuple.Create(serverUrl, serviceEndPoint, eventsUrl);
            return eventsUrl;
        }

        private string GetServiceEndPoint(ExceptionlessConfiguration config) {
            string serverUrl = config.ServerUrl;
            var cached = _cachedServiceEndPoint;
            if (cached != null && String.Equals(cached.Item1, serverUrl, StringComparison.Ordinal))
                return cached.Item2;

            string serviceEndPoint = BuildApiV2EndPoint(serverUrl);
            string eventsUrl = $"{serviceEndPoint}/events";
            _cachedServiceEndPoint = Tuple.Create(serverUrl, serviceEndPoint, eventsUrl);
            return serviceEndPoint;
        }

        private string GetConfigServiceEndPoint(ExceptionlessConfiguration config) {
            string serverUrl = config.ConfigServerUrl;
            var cached = _cachedConfigEndPoint;
            if (cached != null && String.Equals(cached.Item1, serverUrl, StringComparison.Ordinal))
                return cached.Item2;

            string endPoint = BuildApiV2EndPoint(serverUrl);
            _cachedConfigEndPoint = Tuple.Create(serverUrl, endPoint);
            return endPoint;
        }

        private string GetHeartbeatServiceEndPoint(ExceptionlessConfiguration config) {
            string serverUrl = config.HeartbeatServerUrl;
            var cached = _cachedHeartbeatEndPoint;
            if (cached != null && String.Equals(cached.Item1, serverUrl, StringComparison.Ordinal))
                return cached.Item2;

            string endPoint = BuildApiV2EndPoint(serverUrl);
            _cachedHeartbeatEndPoint = Tuple.Create(serverUrl, endPoint);
            return endPoint;
        }

        private static string BuildApiV2EndPoint(string url) {
            var builder = new UriBuilder(url);
            builder.Path += builder.Path.EndsWith("/") ? "api/v2" : "/api/v2";

            // EnableSSL
            if (builder.Scheme == "https" && builder.Port == 80 && !builder.Host.Contains("local"))
                builder.Port = 443;

            return builder.Uri.ToString();
        }

        public void Dispose() {
            if (_client.IsValueCreated)
                _client.Value.Dispose();
        }

        private sealed class ThresholdGzipStream : Stream {
            private readonly int _threshold;
            private MemoryStream _bufferStream;
            private MemoryStream _compressedStream;
            private GZipStream _gzipStream;

            public ThresholdGzipStream(int threshold) {
                _threshold = threshold;
                _bufferStream = new MemoryStream(512);
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public override void Write(byte[] buffer, int offset, int count) {
                if (count == 0)
                    return;

                if (_gzipStream != null) {
                    _gzipStream.Write(buffer, offset, count);
                    return;
                }

                if (_bufferStream.Length + count <= _threshold) {
                    _bufferStream.Write(buffer, offset, count);
                    return;
                }

                _compressedStream = new MemoryStream(4096);
                _gzipStream = new GZipStream(_compressedStream, CompressionMode.Compress, leaveOpen: true);

                if (_bufferStream.Length > 0)
                    _gzipStream.Write(_bufferStream.GetBuffer(), 0, (int)_bufferStream.Length);

                _bufferStream.Dispose();
                _bufferStream = null;

                _gzipStream.Write(buffer, offset, count);
            }

            public HttpContent CreateHttpContent() {
                ByteArrayContent content;
                if (_gzipStream != null) {
                    _gzipStream.Dispose();
                    _gzipStream = null;

                    content = new ByteArrayContent(_compressedStream.GetBuffer(), 0, (int)_compressedStream.Length);
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                    content.Headers.ContentEncoding.Add("gzip");
                    return content;
                }

                content = new ByteArrayContent(_bufferStream.GetBuffer(), 0, (int)_bufferStream.Length);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
                return content;
            }

            public override void Flush() {
                _gzipStream?.Flush();
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            protected override void Dispose(bool disposing) {
                if (disposing) {
                    _gzipStream?.Dispose();
                    _gzipStream = null;
                    _bufferStream?.Dispose();
                    _bufferStream = null;
                    _compressedStream?.Dispose();
                    _compressedStream = null;
                }

                base.Dispose(disposing);
            }
        }
    }
}
