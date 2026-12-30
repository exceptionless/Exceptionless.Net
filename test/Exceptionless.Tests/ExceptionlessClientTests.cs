using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Plugins;
using Exceptionless.Storage;
using Exceptionless.Submission;
using Exceptionless.Tests.Log;
using Exceptionless.Tests.Utility;
using Moq;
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
        public void UpdateUserEmailAndDescriptionAsync_WhenCallerBlocksItsSynchronizationContext_DoesNotDeadlock() {
            // Arrange
            var response = new TaskCompletionSource<SubmissionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var submissionClient = new Mock<ISubmissionClient>();
            submissionClient
                .Setup(c => c.PostUserDescriptionAsync(It.IsAny<string>(), It.IsAny<UserDescription>(), It.IsAny<ExceptionlessConfiguration>(), It.IsAny<IJsonSerializer>()))
                .Returns(response.Task);

            using var client = new ExceptionlessClient(c => {
                c.ApiKey = "test-api-key";
                c.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
                c.Resolver.Register<ISubmissionClient>(submissionClient.Object);
            });

            bool completed = false;
            var uiThread = new Thread(() => {
                SynchronizationContext.SetSynchronizationContext(new BlockedSynchronizationContext());
                var task = client.UpdateUserEmailAndDescriptionAsync("reference-id", "test@example.com", "description");
                response.SetResult(new SubmissionResponse(200));
                completed = task.Wait(TimeSpan.FromSeconds(5));
            });
            uiThread.IsBackground = true;

            // Act
            uiThread.Start();
            uiThread.Join();

            // Assert
            Assert.True(completed);
        }

        /// <summary>
        /// Never runs posted work, like a UI thread that is blocked waiting for a task.
        /// </summary>
        private class BlockedSynchronizationContext : SynchronizationContext {
            public override void Post(SendOrPostCallback d, object state) { }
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
