using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Plugins;
using Exceptionless.Queue;
using Exceptionless.Storage;
using Exceptionless.Submission;
using Exceptionless.Tests.Log;
using Exceptionless.Tests.Utility;
using Xunit;

namespace Exceptionless.Tests {
    public class ExceptionlessClientTests {
        private readonly TestOutputWriter _writer;
        public ExceptionlessClientTests(ITestOutputHelper output) {
            _writer = new TestOutputWriter(output);
        }

        private ExceptionlessClient CreateClient() {
            return new ExceptionlessClient(c => {
                c.UseLogger(new XunitExceptionlessLog(_writer) { MinimumLogLevel = LogLevel.Trace });
                c.ReadFromAttributes();
                c.UserAgent = "test-client/1.0.0.0";

                // Disable updating settings.
                c.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
            });
        }

        [Fact]
        public void CanAddMultipleDataObjectsToEvent() {
            var client = CreateClient();
            var ev = client.CreateLog("Test");
            Assert.Equal(Event.KnownTypes.Log, ev.Target.Type);
            ev.AddObject(new Person { Name = "Blake" });
            ev.AddObject(new Person { Name = "Eric" });
            ev.AddObject(new Person { Name = "Ryan" });
            Assert.Equal(3, ev.Target.Data.Count);

            ev.Target.Data.Clear();
            Assert.Empty(ev.Target.Data);

            // The last one in wins.
            ev.AddObject(new Person { Name = "Eric" }, "Blake");
            ev.AddObject(new Person { Name = "Blake" }, "Blake");
            Assert.Single(ev.Target.Data);

            string person = ev.Target.Data["Blake"].ToString();
            Assert.Contains("Blake", person);
        }

        [Fact]
        public void CanFireOnSubmittingEvent() {
            var client = CreateClient();
            var ev = new Event { Message = "Unit Test" };
            var submittingEventArgs = new List<EventSubmittingEventArgs>();

            client.SubmittingEvent += (sender, e) => {
                submittingEventArgs.Add(e);
            }; 

            new EventBuilder(ev, client).Submit();
            Assert.Single(submittingEventArgs);

            new EventBuilder(ev, client, new ContextData()).Submit();
            Assert.Equal(2, submittingEventArgs.Count);  
        }

        [Fact]
        public Task CanCallStartupWithCustomSubmissionClient() {
            var client = CreateClient();
            Assert.True(client.Configuration.Resolver.HasRegistration<ISubmissionClient>());
            Assert.True(client.Configuration.Resolver.HasDefaultRegistration<ISubmissionClient, DefaultSubmissionClient>());
            
            client.Configuration.Resolver.Register<ISubmissionClient, MySubmissionClient>();
            Assert.False(client.Configuration.Resolver.HasDefaultRegistration<ISubmissionClient, DefaultSubmissionClient>());
            Assert.True(client.Configuration.Resolver.Resolve<ISubmissionClient>() is MySubmissionClient);

            client.Startup();
            Assert.True(client.Configuration.Resolver.Resolve<ISubmissionClient>() is MySubmissionClient);
            Assert.False(client.Configuration.Resolver.HasDefaultRegistration<ISubmissionClient, DefaultSubmissionClient>());
            return client.ShutdownAsync();
        }

        [Fact]
        public void WillNotThrowStackOverflowExceptionDuringOnSubmitting() {
            var client = CreateClient();
            var submittingEventArgs = new List<EventSubmittingEventArgs>();

            client.SubmittingEvent += (sender, e) => {
                submittingEventArgs.Add(e);
                if (e.IsUnhandledError) {
                    new EventBuilder(e.Event, e.Client, e.PluginContextData).AddTags("Unhandled").Submit();
                    e.Cancel = true;
                }
            };

            var contextData = new ContextData();
            contextData.MarkAsUnhandledError();
            new Exception("Test").ToExceptionless(contextData, client).Submit();
            Assert.Single(submittingEventArgs);  
        }

        [Fact]
        public async Task CanSubmitManyMessages() {
            var client = CreateClient();
            client.Configuration.Resolver.Register<ISubmissionClient, MySubmissionClient>();
            client.Startup();

            var submissionClient = client.Configuration.Resolver.Resolve<ISubmissionClient>() as MySubmissionClient;
            Assert.NotNull(submissionClient);
            Assert.Equal(0, submissionClient.SubmittedEvents);

            using var storage = client.Configuration.Resolver.Resolve<IObjectStorage>() as InMemoryObjectStorage;
            Assert.NotNull(storage);
            Assert.Equal(0, storage.Count);

            const int iterations = 200;
            for (int i = 1; i <= iterations; i++) {
                _writer.WriteLine($"---- {i} ----");
                client.CreateLog(typeof(ExceptionlessClientTests).FullName, i.ToString(), LogLevel.Warn)
                    .AddTags("Test")
                    .SetUserIdentity(new UserInfo { Identity = "00001", Name = "test" })
                    .Submit();

                Assert.InRange(storage.Count, i, i + 1);
            }

            // Count could be higher due to persisted dictionaries via settings manager / other plugins
            Assert.InRange(storage.Count, iterations, iterations + 1);

            await client.ProcessQueueAsync();
            Assert.Equal(iterations, submissionClient.SubmittedEvents);

            await client.ShutdownAsync();
        }

        [Fact]
        public async Task Submit_WhenServicesCannotBeCreated_LogsInsteadOfThrowing() {
            // Arrange
            var log = new InMemoryExceptionlessLog { MinimumLogLevel = LogLevel.Error };
            using var client = CreateClient();
            client.Configuration.UseLogger(log);
            client.Configuration.Resolver.Register(typeof(IEventQueue), () => throw new InvalidOperationException("queue"));
            client.Configuration.Resolver.Register(typeof(ISubmissionClient), () => throw new InvalidOperationException("submission client"));
            client.Configuration.Resolver.Register(typeof(ILastReferenceIdManager), () => throw new InvalidOperationException("last reference id"));

            // Act
            client.SubmitEvent(new Event { Message = "Test" });
            await client.ProcessQueueAsync();
            await client.SubmitSessionHeartbeatAsync("id");
            await client.SubmitSessionEndAsync("id");
            string referenceId = client.GetLastReferenceId();

            // Assert
            Assert.Null(referenceId);
            Assert.Equal(5, log.GetLogEntries().Count);
        }

        [Fact]
        public async Task ProcessQueueAsync_WhenQueueFaults_LogsInsteadOfThrowing() {
            // Arrange
            var log = new InMemoryExceptionlessLog { MinimumLogLevel = LogLevel.Error };
            using var client = CreateClient();
            client.Configuration.UseLogger(log);
            client.Configuration.Resolver.Register<IEventQueue>(new FaultedEventQueue());

            // Act
            await client.ProcessQueueAsync();

            // Assert
            Assert.Single(log.GetLogEntries());
        }

        [Fact]
        public void Submit_WhenLogCannotBeCreated_DoesNotThrow() {
            // Arrange
            using var client = CreateClient();
            client.Configuration.Resolver.Register(typeof(IExceptionlessLog), () => throw new InvalidOperationException());

            // Act
            client.SubmitEvent(new Event { Message = "Test", ReferenceId = "reference" });

            // Assert
            Assert.Equal("reference", client.GetLastReferenceId());
        }

        private class FaultedEventQueue : IEventQueue {
            public event EventHandler<EventsPostedEventArgs> EventsPosted { add { } remove { } }
            public void Enqueue(Event ev) { }
            public Task ProcessAsync() => Task.FromException(new InvalidOperationException("queue"));
            public void SuspendProcessing(TimeSpan? duration = null, bool discardFutureQueuedItems = false, bool clearQueue = false) { }
            public void Dispose() { }
        }

        private class Person {
            public string Name { get; set; }
        }

        public class MySubmissionClient : ISubmissionClient {
            public int SubmittedEvents { get; private set; }

            public Task<SubmissionResponse> PostEventsAsync(IEnumerable<Event> events, ExceptionlessConfiguration config, IJsonSerializer serializer) {
                SubmittedEvents += events.Count();
                return Task.FromResult(new SubmissionResponse(202));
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
