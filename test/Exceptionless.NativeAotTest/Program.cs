using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Exceptionless;
using Exceptionless.Configuration;
using Exceptionless.Dependency;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Plugins;
using Exceptionless.Queue;
using Exceptionless.Submission;

namespace Exceptionless.NativeAotTest {
    /// <summary>
    /// Submits events from a trimmed app to a local collector and checks what arrives. Exits with the number of failed checks.
    /// </summary>
    public static class Program {
        private const string ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest";
        private static int _failures;

        public static async Task<int> Main() {
            Check(!RuntimeFeature.IsDynamicCodeSupported, "app is running as Native AOT");

            using var collector = new Collector();
            await RunAsync(() => SubmitsEventsAsync(collector));
            await RunAsync(() => ReplaysEventsFromDiskAsync(collector));
            await RunAsync(() => DoesNotThrowWhenServicesCannotBeCreatedAsync(collector));

            Console.WriteLine(_failures is 0 ? "All checks passed." : $"{_failures} checks failed.");
            return _failures;
        }

        // The serializer only sees the properties of an app's own type when something preserves them.
        [DynamicDependency(DynamicallyAccessedMemberTypes.PublicProperties, typeof(PreservedOrder))]
        private static async Task SubmitsEventsAsync(Collector collector) {
            var log = new InMemoryExceptionlessLog { MinimumLogLevel = LogLevel.Warn };
            using var client = new ExceptionlessClient(c => {
                c.ServerUrl = collector.Url;
                c.UseLogger(log);
                c.UseReferenceIds();
                c.AddPlugin<TagPlugin>();
            });
            client.Startup(ApiKey);

            client.CreateLog("source", "a log message", LogLevel.Error)
                .AddTags("tag")
                .SetUserIdentity("id", "name")
                .SetValue(3.5m)
                .SetGeo(1.5, 2.5)
                .SetManualStackingKey("stacking-key")
                .SetProperty("numbers", new List<int> { 1, 2 })
                .SetProperty("set", new HashSet<int> { 3 })
                .SetProperty("dictionary", new Dictionary<string, object> { ["key"] = 1, ["nested"] = new[] { "a" } })
                .SetProperty("order", new PreservedOrder { Total = 5 })
                .Submit();

            try {
                await FailAsync(1);
            } catch (Exception ex) {
                ex.ToExceptionless(client: client).Submit();
            }

            new AggregateException(new InvalidOperationException("first"), new ArgumentException("second")).ToExceptionless(client: client).Submit();

            await client.ProcessQueueAsync();
            await SettingsManager.UpdateSettingsAsync(client.Configuration);
            await client.SubmitSessionEndAsync("id");
            Check(await client.UpdateUserEmailAndDescriptionAsync("reference", "a@example.com", "description"), "user description is accepted");

            CheckLog(log);

            var ev = collector.GetEvent("a log message");
            Check(String.Equals(ev.GetProperty("type").GetString(), Event.KnownTypes.Log) && String.Equals(ev.GetProperty("source").GetString(), "source"), "log event has its type and source");
            Check(ev.GetProperty("value").GetDecimal() is 3.5m && String.Equals(ev.GetProperty("geo").GetString(), "1.5,2.5"), "log event has its value and location");
            Check(ev.GetProperty("tags").EnumerateArray().Any(t => String.Equals(t.GetString(), nameof(TagPlugin))), "plugin that is registered by type runs");

            var data = ev.GetProperty("data");
            Check(String.Equals(data.GetProperty("@user").GetProperty("identity").GetString(), "id"), "user is serialized");
            Check(data.GetProperty("@stack").GetProperty("signature_data").GetRawText().Contains("stacking-key"), "stacking info is serialized");
            Check(String.Equals(data.GetProperty("@environment").GetProperty("runtime_version").GetString(), Environment.Version.ToString()), "environment is serialized");
            Check(String.Equals(data.GetProperty("numbers").GetString(), "[1,2]") && String.Equals(data.GetProperty("set").GetString(), "[3]"), "collections of value types are serialized");
            Check(String.Equals(data.GetProperty("dictionary").GetString(), """{"key":1,"nested":["a"]}"""), "dictionary is serialized");
            Check(String.Equals(data.GetProperty("order").GetString(), """{"Total":5}"""), "preserved app type is serialized");

            var error = collector.GetError("outer");
            Check(String.Equals(error.GetProperty("type").GetString(), nameof(InvalidOperationException)), "error has its type");
            Check(String.Equals(error.GetProperty("code").GetString(), new InvalidOperationException().HResult.ToString()), "error has its code");
            CheckFrame(error, "Exceptionless.NativeAotTest", $"{nameof(Program)}+<{nameof(FailAsync)}>d__", "MoveNext");

            var inner = error.GetProperty("inner");
            Check(String.Equals(inner.GetProperty("message").GetString(), "inner"), "inner error is serialized");
            CheckFrame(inner, "Exceptionless.NativeAotTest", nameof(Program), nameof(Throw), "Int32", "List`1");

            Check(collector.GetError("first").ValueKind is JsonValueKind.Object && collector.GetError("second").ValueKind is JsonValueKind.Object, "aggregate exception is split");
            Check(String.Equals(client.Configuration.Settings.GetString("setting"), "from server"), "server settings are applied");
            Check(collector.Requests.Any(r => r.Path.Contains("/events/session/heartbeat")), "session end is sent");

            await client.ShutdownAsync();
        }

        private static async Task ReplaysEventsFromDiskAsync(Collector collector) {
            string folder = Path.Combine(Path.GetTempPath(), "exceptionless-aot-" + Guid.NewGuid().ToString("N"));
            var log = new InMemoryExceptionlessLog { MinimumLogLevel = LogLevel.Warn };
            try {
                using (var client = CreateClient(collector, log, c => c.UseFolderStorage(folder)))
                    client.CreateLog("source", "a saved message", LogLevel.Error).SetUserIdentity("saved").Submit();

                using (var client = CreateClient(collector, log, c => c.UseFolderStorage(folder)))
                    await client.ProcessQueueAsync();

                CheckLog(log);
                var ev = collector.GetEvent("a saved message");
                Check(ev.GetProperty("data").GetProperty("@user").GetRawText().Contains("saved"), "event is replayed from disk");
            } finally {
                Directory.Delete(folder, true);
            }
        }

        private static async Task DoesNotThrowWhenServicesCannotBeCreatedAsync(Collector collector) {
            var log = new InMemoryExceptionlessLog { MinimumLogLevel = LogLevel.Warn };

            // Nothing preserves the constructor of the dependency, so the container can't create it.
            using (var client = CreateClient(collector, log, c => c.AddPlugin<PluginWithTrimmedDependency>())) {
                client.SubmitLog("source", "a message after a broken plugin", LogLevel.Error);
                await client.ProcessQueueAsync();
                Check(collector.GetEvent("a message after a broken plugin").ValueKind is JsonValueKind.Object, "broken plugin does not lose the event");
                Check(log.GetLogEntries().Any(e => e.Message.Contains(nameof(PluginWithTrimmedDependency))), "broken plugin is logged");
            }

            using (var client = CreateClient(collector, log, c => c.Resolver.Register<IEventQueue, QueueWithTrimmedDependency>())) {
                client.SubmitLog("source", "a message", LogLevel.Error);
                await client.ProcessQueueAsync();
                Check(log.GetLogEntries().Any(e => e.Message.Contains(nameof(QueueWithTrimmedDependency))), "broken queue is logged");
            }

            using (var client = CreateClient(collector, log, c => c.Resolver.Register<ISubmissionClient, SubmissionClientWithTrimmedDependency>()))
                await client.SubmitSessionEndAsync("id");
        }

        private static async Task RunAsync(Func<Task> test) {
            try {
                await test();
            } catch (Exception ex) {
                Check(false, ex.ToString());
            }
        }

        private static ExceptionlessClient CreateClient(Collector collector, IExceptionlessLog log, Action<ExceptionlessConfiguration> configure) {
            return new ExceptionlessClient(c => {
                c.ApiKey = ApiKey;
                c.ServerUrl = collector.Url;
                c.UseLogger(log);
                configure(c);
            });
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static async Task FailAsync(int value) {
            await Task.Yield();
            try {
                Throw(value, new List<string>());
            } catch (Exception ex) {
                throw new InvalidOperationException("outer", ex);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Throw(int value, List<string> values) {
            throw new ArgumentException("inner");
        }

        private static void CheckFrame(JsonElement error, string ns, string type, string method, params string[] parameterTypes) {
            var frames = error.GetProperty("stack_trace").EnumerateArray().ToList();
            Check(frames.Any(f => String.Equals(f.GetProperty("declaring_namespace").GetString(), ns)
                && f.GetProperty("declaring_type").GetString()!.StartsWith(type, StringComparison.Ordinal)
                && String.Equals(f.GetProperty("name").GetString(), method)
                && f.GetProperty("parameters").EnumerateArray().Select(p => p.GetProperty("type").GetString()).SequenceEqual(parameterTypes)), $"stack trace has a frame for {type}.{method}");
        }

        private static void CheckLog(InMemoryExceptionlessLog log) {
            var entries = log.GetLogEntries();
            Check(entries.Count is 0, "client logs no warnings or errors" + String.Concat(entries.Select(e => $"{Environment.NewLine}  {e.Message} {e.Exception}")));
        }

        private static void Check(bool condition, string description) {
            Console.WriteLine($"{(condition ? "pass" : "FAIL")}: {description}");
            if (!condition)
                _failures++;
        }

        public class PreservedOrder {
            public int Total { get; set; }
        }

        [Priority(30)]
        public class TagPlugin : IEventPlugin {
            public void Run(EventPluginContext context) => context.Event.Tags.Add(nameof(TagPlugin));
        }

        public class TrimmedDependency { }

        public class PluginWithTrimmedDependency : IEventPlugin {
            public PluginWithTrimmedDependency(TrimmedDependency dependency) { }
            public void Run(EventPluginContext context) { }
        }

        public class QueueWithTrimmedDependency : IEventQueue {
            public QueueWithTrimmedDependency(TrimmedDependency dependency) { }
            public event EventHandler<EventsPostedEventArgs> EventsPosted { add { } remove { } }
            public void Enqueue(Event ev) { }
            public Task ProcessAsync() => Task.CompletedTask;
            public void SuspendProcessing(TimeSpan? duration = null, bool discardFutureQueuedItems = false, bool clearQueue = false) { }
            public void Dispose() { }
        }

        public class SubmissionClientWithTrimmedDependency : DefaultSubmissionClient {
            public SubmissionClientWithTrimmedDependency(ExceptionlessConfiguration config, TrimmedDependency dependency) : base(config) { }
        }

        private sealed record Request(string Path, string Body);

        /// <summary>
        /// Stands in for the Exceptionless server and records each request.
        /// </summary>
        private sealed class Collector : IDisposable {
            private readonly HttpListener _listener = new();
            private readonly List<Request> _requests = new();

            public Collector() {
                using (var socket = new TcpListener(IPAddress.Loopback, 0)) {
                    socket.Start();
                    Url = $"http://localhost:{((IPEndPoint)socket.LocalEndpoint).Port}/";
                }

                _listener.Prefixes.Add(Url);
                _listener.Start();
                _ = ListenAsync();
            }

            public string Url { get; }

            public IReadOnlyCollection<Request> Requests {
                get {
                    lock (_requests)
                        return _requests.ToList();
                }
            }

            public JsonElement GetEvent(string message) => Find(e => String.Equals(e.GetProperty("message").GetString(), message));

            public JsonElement GetError(string message) {
                return Find(e => e.GetProperty("data").TryGetProperty("@error", out var error) && String.Equals(error.GetProperty("message").GetString(), message))
                    .GetProperty("data").GetProperty("@error");
            }

            private JsonElement Find(Func<JsonElement, bool> predicate) {
                return Requests.Where(r => r.Path.EndsWith("/events", StringComparison.Ordinal) && r.Body.Length > 0)
                    .SelectMany(r => JsonDocument.Parse(r.Body).RootElement.EnumerateArray())
                    .First(predicate);
            }

            private async Task ListenAsync() {
                while (_listener.IsListening) {
                    HttpListenerContext context;
                    try {
                        context = await _listener.GetContextAsync();
                    } catch (Exception) when (!_listener.IsListening) {
                        return;
                    }

                    bool isCompressed = String.Equals(context.Request.Headers["Content-Encoding"], "gzip");
                    using (var reader = new StreamReader(isCompressed ? new GZipStream(context.Request.InputStream, CompressionMode.Decompress) : context.Request.InputStream)) {
                        string body = await reader.ReadToEndAsync();
                        lock (_requests)
                            _requests.Add(new Request(context.Request.Url!.AbsolutePath, body));
                    }

                    if (context.Request.Url.AbsolutePath.EndsWith("/projects/config", StringComparison.Ordinal))
                        await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes("""{"version":1,"settings":{"setting":"from server"}}"""));
                    else
                        context.Response.StatusCode = (int)HttpStatusCode.Accepted;

                    context.Response.Close();
                }
            }

            public void Dispose() => _listener.Close();
        }
    }
}
