using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Plugins;
using Exceptionless.Plugins.Default;
using Exceptionless.Queue;
using Exceptionless.Storage;
using Exceptionless.Submission;
using Moq;
using Xunit;

namespace Exceptionless.Tests {
    public class ExceptionlessClientDisposeTests {
        private const string API_KEY = "test-api-key";
        private static readonly TimeSpan _queueInterval = TimeSpan.FromMilliseconds(50);
        private readonly TestSubmissionClient _submissionClient = new TestSubmissionClient();

        [Fact]
        public async Task Dispose_WithDefaultQueue_PostsNothingAfterwards() {
            // Arrange
            var client = CreateClient();
            client.SubmitLog("Before");

            // Act
            Dispose(client);
            int postedByDispose = _submissionClient.PostedEvents;
            client.SubmitLog("After");

            // The queue timer starts after two seconds.
            await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(postedByDispose, _submissionClient.PostedEvents);
        }

        [Fact]
        public void Dispose_WithQueuedEvents_SendsThemBeforeReturning() {
            // Arrange
            var client = CreateClient();
            client.SubmitLog("One");
            client.SubmitLog("Two");

            // Act
            Dispose(client);

            // Assert
            Assert.Equal(2, _submissionClient.PostedEvents);
        }

        [Fact]
        public async Task Dispose_WithUploadInProgress_WaitsForIt() {
            // Arrange
            var response = new TaskCompletionSource<SubmissionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            _submissionClient.Response = () => response.Task;
            var client = CreateClient();
            client.SubmitLog("Test");
            var upload = client.ProcessQueueAsync();

            // Act
            var dispose = Task.Run(() => Dispose(client), TestContext.Current.CancellationToken);
            var firstCompleted = await Task.WhenAny(dispose, Task.Delay(200, TestContext.Current.CancellationToken));
            response.SetResult(new SubmissionResponse(202));
            await dispose;
            int postedEvents = _submissionClient.PostedEvents;
            await upload;

            // Assert
            Assert.NotSame(dispose, firstCompleted);
            Assert.Equal(1, postedEvents);
        }

        [Fact]
        public void Dispose_WhenUploadHangs_ReturnsAfterTheTimeout() {
            // Arrange
            _submissionClient.Response = () => new TaskCompletionSource<SubmissionResponse>().Task;
            var client = CreateClient();
            client.DisposeTimeout = TimeSpan.FromMilliseconds(100);
            client.SubmitLog("Test");
            var stopwatch = Stopwatch.StartNew();

            // Act
            Dispose(client);

            // Assert
            Assert.InRange(stopwatch.Elapsed, TimeSpan.FromMilliseconds(90), TimeSpan.FromSeconds(10));
        }

        [Fact]
        public async Task Dispose_WhenCalledTwice_SendsQueuedEventsOnce() {
            // Arrange
            var client = CreateClient();
            client.SubmitLog("Test");

            // Act
            Dispose(client);
            await client.ProcessQueueAsync();
            Dispose(client);

            // Assert
            Assert.Equal(1, _submissionClient.PostedEvents);
        }

        [Fact]
        public async Task ProcessQueueAsync_AfterDispose_SendsNewEvents() {
            // Arrange
            var client = CreateClient();
            Dispose(client);

            // An unhandled exception is reported this way when a using statement already disposed the client.
            client.SubmitLog("Test");

            // Act
            await client.ProcessQueueAsync();

            // Assert
            Assert.Equal(1, _submissionClient.PostedEvents);
        }

        [Fact]
        public async Task ProcessQueueAsync_AfterUnusedClientIsDisposed_SendsDuplicates() {
            // Arrange
            var client = CreateClient();
            Dispose(client);
            client.SubmitLog("Test");
            client.SubmitLog("Test");

            // Act
            await client.ProcessQueueAsync();

            // Assert
            Assert.Equal(2, _submissionClient.PostedEvents);
        }

        [Fact]
        public void Dispose_WithMergedDuplicates_SendsThem() {
            // Arrange
            var client = CreateClient();
            for (int i = 0; i < 3; i++)
                client.SubmitLog("Test");

            // Act
            Dispose(client);

            // Assert
            Assert.Equal(new int?[] { null, 2 }, _submissionClient.Events.Select(e => e.Count).OrderBy(c => c));
        }

        [Fact]
        public async Task Dispose_WhileTimerSubmitsMergedDuplicate_SendsIt() {
            // Arrange
            using var isSubmitting = new ManualResetEventSlim();
            using var canContinue = new ManualResetEventSlim();
            var client = CreateClient(c => c.AddPlugin(new DuplicateCheckerPlugin(TimeSpan.FromSeconds(1))));
            client.SubmitLog("Test");
            client.SubmitLog("Test");
            client.SubmittingEvent += (sender, args) => {
                isSubmitting.Set();
                canContinue.Wait(TimeSpan.FromSeconds(10));
            };
            bool timerIsSubmitting = isSubmitting.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            // Act
            var dispose = Task.Run(() => Dispose(client), TestContext.Current.CancellationToken);
            await Task.WhenAny(dispose, Task.Delay(200, TestContext.Current.CancellationToken));
            canContinue.Set();
            await dispose;

            // Assert
            Assert.True(timerIsSubmitting);
            Assert.Equal(2, _submissionClient.PostedEvents);
        }

        [Fact]
        public void Dispose_WithDisposablePlugin_DisposesItBeforeSendingEvents() {
            // Arrange
            var plugin = new SubmitOnDisposePlugin();
            var client = CreateClient(c => c.AddPlugin(plugin));
            client.SubmitLog("Test");

            // Act
            Dispose(client);

            // Assert
            Assert.Equal(1, plugin.DisposeCount);
            Assert.Contains(_submissionClient.Events, e => String.Equals(e.Message, "Disposed"));
        }

        [Fact]
        public void Dispose_WithPendingClientData_SavesItBeforeReturning() {
            // Arrange
            var client = CreateClient();
            var storage = client.Configuration.Resolver.GetFileStorage();
            string installId = client.Configuration.GetInstallId();

            // Act
            Dispose(client);

            // Assert
            Assert.Equal(installId, storage.GetObject<PersistedDictionary>("client-data.json")["ExceptionlessInstallId"]);
        }

        [Fact]
        public void Dispose_WithQueueInstanceFromApp_ProcessesButDoesNotDisposeIt() {
            // Arrange
            var queue = new Mock<IEventQueue>();
            queue.Setup(q => q.ProcessAsync()).Returns(Task.CompletedTask);
            var client = CreateClient(c => c.Resolver.Register<IEventQueue>(queue.Object));
            client.SubmitLog("Test");

            // Act
            Dispose(client);

            // Assert
            queue.Verify(q => q.ProcessAsync(), Times.Once);
            queue.Verify(q => q.Dispose(), Times.Never);
        }

        [Fact]
        public void Dispose_WithQueueInstanceSharedByTwoClients_KeepsSendingForTheOtherClient() {
            // Arrange
            var client = CreateClient();
            var resolver = client.Configuration.Resolver;
            using var queue = new DefaultEventQueue(client.Configuration, resolver.GetLog(), _submissionClient, resolver.GetFileStorage(), resolver.GetJsonSerializer(), _queueInterval, _queueInterval);
            resolver.Register<IEventQueue>(queue);
            using var otherClient = CreateClient(c => c.Resolver.Register<IEventQueue>(queue));
            client.SubmitLog("Client");

            // Act
            Dispose(client);
            otherClient.SubmitLog("Other client");

            // Assert
            AssertPosted(2);
        }

        [Fact]
        public void Dispose_WithQueueTypeFromApp_ProcessesItBeforeTheResolverDisposesIt() {
            // Arrange
            var client = CreateClient(c => c.Resolver.Register<IEventQueue, RecordingQueue>());
            var queue = (RecordingQueue)client.Configuration.Resolver.GetEventQueue();
            client.SubmitLog("Test");

            // Act
            Dispose(client);

            // Assert
            Assert.Equal(new[] { "Enqueue", "Process", "Dispose" }, queue.Calls);
        }

        [Fact]
        public void Dispose_WithQueueFromAppThatOnlyAPluginUsed_ProcessesIt() {
            // Arrange
            var queue = new RecordingQueue();
            var client = CreateClient(c => c.Resolver.Register<IEventQueue>(queue));
            client.Configuration.Resolver.GetEventQueue().Enqueue(new Event { Type = Event.KnownTypes.Log, Message = "Test" });

            // Act
            Dispose(client);

            // Assert
            Assert.Equal(new[] { "Enqueue", "Process" }, queue.Calls);
        }

        [Fact]
        public async Task Dispose_WithSharedConfiguration_StopsTheQueueWithTheLastClient() {
            // Arrange
            var configuration = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            Configure(configuration);
            UseShortQueueInterval(configuration);
            var plugin = new SubmitOnDisposePlugin();
            configuration.AddPlugin(plugin);
            var client = new ExceptionlessClient(configuration);
            var lastClient = new ExceptionlessClient(configuration);
            client.SubmitLog("Client");

            // Act
            Dispose(client);
            lastClient.SubmitLog("Last client");
            AssertPosted(2);
            int disposeCountWithLastClient = plugin.DisposeCount;

            Dispose(lastClient);
            int postedByDispose = _submissionClient.PostedEvents;
            lastClient.SubmitLog("After");
            await Task.Delay(500, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(0, disposeCountWithLastClient);
            Assert.Equal(1, plugin.DisposeCount);
            Assert.Equal(postedByDispose, _submissionClient.PostedEvents);
        }

        [Fact]
        public void Dispose_WhenANewClientUsesTheResolver_StartsTheQueueAgain() {
            // Arrange
            var client = CreateClient(UseShortQueueInterval);
            client.SubmitLog("Client");
            Dispose(client);

            // Act
            var configuration = new ExceptionlessConfiguration(client.Configuration.Resolver) { ApiKey = API_KEY };
            using var newClient = new ExceptionlessClient(configuration);
            newClient.SubmitLog("New client");

            // Assert
            AssertPosted(2);
        }

        [Fact]
        public void Dispose_WithDefaultClient_SendsQueuedEventsAndKeepsRunning() {
            // Arrange
            var client = ExceptionlessClient.Default;
            Configure(client.Configuration);
            UseShortQueueInterval(client.Configuration);
            client.SubmitLog("Before");

            // Act
            Dispose(client);
            int postedByDispose = _submissionClient.PostedEvents;
            client.SubmitLog("After");

            // Assert
            Assert.Equal(1, postedByDispose);
            AssertPosted(2);
        }

        [Fact]
        public async Task ProcessAsync_WhenPostFailsAfterQueueIsDisposed_SuspendsProcessing() {
            // Arrange
            _submissionClient.Response = () => Task.FromResult(new SubmissionResponse(503));
            using var client = CreateClient();
            var resolver = client.Configuration.Resolver;
            var queue = new DefaultEventQueue(client.Configuration, resolver.GetLog(), _submissionClient, resolver.GetFileStorage(), resolver.GetJsonSerializer());
            queue.Enqueue(new Event { Type = Event.KnownTypes.Log });
            queue.Dispose();

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.True(queue.IsQueueProcessingSuspended);
        }

        private ExceptionlessClient CreateClient(Action<ExceptionlessConfiguration> configure = null) {
            return new ExceptionlessClient(c => {
                Configure(c);
                configure?.Invoke(c);
            });
        }

        private void Configure(ExceptionlessConfiguration configuration) {
            configuration.ApiKey = API_KEY;
            configuration.Resolver.Register<ISubmissionClient>(_submissionClient);
        }

        private void UseShortQueueInterval(ExceptionlessConfiguration configuration) {
            var resolver = configuration.Resolver;
            resolver.Register(typeof(DefaultEventQueue), () => new DefaultEventQueue(configuration, resolver.GetLog(), _submissionClient, resolver.GetFileStorage(), resolver.GetJsonSerializer(), _queueInterval, _queueInterval));
        }

        private void AssertPosted(int count) {
            SpinWait.SpinUntil(() => _submissionClient.PostedEvents >= count, TimeSpan.FromSeconds(10));
            Assert.Equal(count, _submissionClient.PostedEvents);
        }

        private static void Dispose(IDisposable disposable) {
            disposable.Dispose();
        }

        private class SubmitOnDisposePlugin : IEventPlugin, IDisposable {
            private ExceptionlessClient _client;

            public int DisposeCount { get; private set; }

            public void Run(EventPluginContext context) {
                _client = context.Client;
            }

            public void Dispose() {
                DisposeCount++;
                _client.SubmitLog("Disposed");
            }
        }

        private class RecordingQueue : IEventQueue {
            public List<string> Calls { get; } = new List<string>();

            public void Enqueue(Event ev) {
                Calls.Add("Enqueue");
            }

            public Task ProcessAsync() {
                Calls.Add("Process");
                return Task.CompletedTask;
            }

            public void Dispose() {
                Calls.Add("Dispose");
            }

            public void SuspendProcessing(TimeSpan? duration = null, bool discardFutureQueuedItems = false, bool clearQueue = false) { }

            public event EventHandler<EventsPostedEventArgs> EventsPosted { add { } remove { } }
        }

        private class TestSubmissionClient : ISubmissionClient {
            private readonly List<Event> _events = new List<Event>();

            public Func<Task<SubmissionResponse>> Response { get; set; } = () => Task.FromResult(new SubmissionResponse(202));

            public int PostedEvents => Events.Count;

            public ICollection<Event> Events {
                get {
                    lock (_events)
                        return _events.ToList();
                }
            }

            public async Task<SubmissionResponse> PostEventsAsync(IEnumerable<Event> events, ExceptionlessConfiguration config, IJsonSerializer serializer) {
                var response = await Response();
                if (response.Success) {
                    lock (_events)
                        _events.AddRange(events);
                }

                return response;
            }

            public Task<SubmissionResponse> PostUserDescriptionAsync(string referenceId, UserDescription description, ExceptionlessConfiguration config, IJsonSerializer serializer) {
                return Task.FromResult(new SubmissionResponse(202));
            }

            public Task<SettingsResponse> GetSettingsAsync(ExceptionlessConfiguration config, int version, IJsonSerializer serializer) {
                return Task.FromResult(new SettingsResponse(false));
            }

            public Task SendHeartbeatAsync(string sessionIdOrUserId, bool closeSession, ExceptionlessConfiguration config) {
                return Task.CompletedTask;
            }
        }
    }
}
