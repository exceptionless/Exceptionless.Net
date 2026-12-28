using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Extensions;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Queue;
using Exceptionless.Serializer;
using Exceptionless.Storage;
using Exceptionless.Submission;
using Exceptionless.Tests.Log;
using Exceptionless.Tests.Utility;
using Xunit;

namespace Exceptionless.Tests.Storage {
    public abstract class FileStorageTestsBase {
        private readonly TestOutputWriter _writer;
        public FileStorageTestsBase(ITestOutputHelper output) {
            _writer = new TestOutputWriter(output);
        }

        protected abstract IObjectStorage GetStorage();

        /// <summary>Opens the same files the way another process would.</summary>
        protected virtual IObjectStorage OpenAgain(IObjectStorage storage) {
            return GetStorage();
        }

        protected abstract void SetModified(IObjectStorage storage, string path, DateTime modified);

        [Fact]
        public async Task CanProcessQueueWithUninitializedStorage() {
            var client = new ExceptionlessClient(c => {
                c.UseLogger(new XunitExceptionlessLog(_writer) { MinimumLogLevel = LogLevel.Trace });
                c.ReadFromAttributes();
                c.Resolver.Register(typeof(IObjectStorage), GetStorage);
                c.UserAgent = "testclient/1.0.0.0";

                // Disable updating settings.
                c.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
            });
            
            client.Startup();
            await client.ProcessQueueAsync();
            var queue = client.Configuration.Resolver.GetEventQueue() as DefaultEventQueue;
            Assert.NotNull(queue);
            Assert.False(queue.IsQueueProcessingSuspended);
            Assert.False(queue.AreQueuedItemsDiscarded);
            await client.ShutdownAsync();
        }

        [Fact]
        public void CanManageFiles() {
            Reset();

            var storage = GetStorage();
            storage.SaveObject("test.txt", "test");
            Assert.Single(storage.GetObjectList("test.txt"));
            Assert.Single(storage.GetObjectList());
            var file = storage.GetObjectList().FirstOrDefault();
            Assert.NotNull(file);
            Assert.Equal("test.txt", file.Path);
            string content = storage.GetObject<string>("test.txt");
            Assert.Equal("test", content);
            storage.RenameObject("test.txt", "new.txt");
            Assert.Contains(storage.GetObjectList(), f => f.Path == "new.txt");
            storage.DeleteObject("new.txt");
            Assert.Empty(storage.GetObjectList());
            storage.SaveObject(Path.Combine("test", "q", Guid.NewGuid().ToString("N") + ".txt"), "test");
            Assert.Single(storage.GetObjectList(Path.Combine("test","q", "*.txt")));
            Assert.Single(storage.GetObjectList("*", null, DateTime.Now));
            var files = storage.GetObjectList("*", null, DateTime.Now.Subtract(TimeSpan.FromMinutes(5))).ToList();
            Debug.WriteLine(String.Join(",", files.Select(f => f.Path + " " + f.Created)));
            Assert.Empty(files);
        }

        [Fact]
        public void CanManageQueue() {
            Reset();

            var storage = GetStorage();
            const string queueName = "test";

            IJsonSerializer serializer = new DefaultJsonSerializer();
            var ev = new Event { Type = Event.KnownTypes.Log, Message = "test", ReferenceId = "queued-event" };
            storage.Enqueue(queueName, ev);
            storage.SaveObject("test.txt", "test");
            Assert.Contains(storage.GetObjectList(), f => f.Path.StartsWith(Path.Combine(queueName, "q")) && f.Path.EndsWith("0.json"));
            Assert.Equal(2, storage.GetObjectList().Count());

            Assert.True(storage.GetQueueFiles(queueName).All(f => f.Path.EndsWith("0.json")));
            Assert.Single(storage.GetQueueFiles(queueName));

            storage.DeleteObject("test.txt");
            Assert.Single(storage.GetObjectList());

            Assert.True(storage.LockFile(storage.GetObjectList().FirstOrDefault()));
            Assert.True(storage.GetQueueFiles(queueName).All(f => f.Path.EndsWith("0.json.x")));
            Assert.True(storage.ReleaseFile(storage.GetObjectList().FirstOrDefault()));

            var batch = storage.GetEventBatch(queueName);
            Assert.Single(batch);

            Assert.True(storage.GetObjectList().All(f => f.Path.StartsWith(Path.Combine(queueName, "q")) && f.Path.Contains("1.json.x")));
            Assert.Single(storage.GetObjectList());

            Assert.Empty(storage.GetQueueFiles(queueName));
            Assert.Empty(storage.GetEventBatch(queueName));

            Assert.False(storage.LockFile(storage.GetObjectList().FirstOrDefault()));

            storage.ReleaseBatch(batch);
            Assert.True(storage.GetObjectList().All(f => f.Path.StartsWith(Path.Combine(queueName, "q")) && f.Path.EndsWith("1.json")));
            Assert.Single(storage.GetObjectList());
            Assert.Single(storage.GetQueueFiles(queueName));

            var file = storage.GetObjectList().FirstOrDefault();
            storage.IncrementAttempts(file);
            Assert.True(storage.GetObjectList().All(f => f.Path.StartsWith(Path.Combine(queueName, "q")) && f.Path.EndsWith("2.json")));
            storage.IncrementAttempts(file);
            Assert.True(storage.GetObjectList().All(f => f.Path.StartsWith(Path.Combine(queueName, "q")) && f.Path.EndsWith("3.json")));

            Assert.True(storage.LockFile(file));
            Assert.NotNull(file);
            Assert.True(storage.GetObjectList().All(f => f.Path.StartsWith(Path.Combine(queueName, "q")) && f.Path.Contains("3.json.x")));
            Thread.Sleep(TimeSpan.FromMilliseconds(1));
            storage.ReleaseStaleLocks(queueName, TimeSpan.Zero);
            Assert.True(storage.GetObjectList().All(f => f.Path.StartsWith(Path.Combine(queueName, "q")) && f.Path.EndsWith("3.json")));

            batch = storage.GetEventBatch(queueName);
            var recovered = Assert.Single(batch).Item2;
            Assert.Equal(ev.ReferenceId, recovered.ReferenceId);
            Assert.Equal(ev.Message, recovered.Message);
            Assert.True(storage.GetObjectList().All(f => f.Path.StartsWith(Path.Combine(queueName, "q")) && f.Path.Contains("4.json.x")));
            storage.DeleteBatch(batch);
            Assert.Empty(storage.GetQueueFiles(queueName));

            ev = new Event { Type = Event.KnownTypes.Log, Message = "test" };
            storage.Enqueue(queueName, ev);
            file = storage.GetObjectList().FirstOrDefault();
            Assert.NotNull(file);
            Thread.Sleep(TimeSpan.FromMilliseconds(1));
            storage.CleanupQueueFiles(queueName, TimeSpan.Zero);
            Assert.Empty(storage.GetQueueFiles(queueName));
        }

        private void Reset() {
            var storage = GetStorage();
            var files = storage.GetObjectList();
            if (files.Any())
                Debug.WriteLine("Got files");
            else
                Debug.WriteLine("No files");
            storage.DeleteFiles(storage.GetObjectList());
            Assert.Empty(storage.GetObjectList());
        }

        [Fact]
        public void CanConcurrentlyManageFiles() {
            Reset();

            var storage = GetStorage();
            const string queueName = "test";

            Parallel.For(0, 25, i => {
                var ev = new Event {
                    Type = Event.KnownTypes.Log,
                    Message = "test" + i
                };
                storage.Enqueue(queueName, ev);
            });
            Assert.Equal(25, storage.GetObjectList().Count());
            var working = new ConcurrentDictionary<string, object>();

            Parallel.For(0, 50, i => {
                var fileBatch = storage.GetEventBatch(queueName, 2);
                foreach (var f in fileBatch) {
                    if (working.ContainsKey(f.Item1.Path))
                        Debug.WriteLine(f.Item1.Path);
                    Assert.False(working.ContainsKey(f.Item1.Path));
                    working.TryAdd(f.Item1.Path, null);
                }

                if (RandomData.GetBool()) {
                    foreach (var f in fileBatch)
                        working.TryRemove(f.Item1.Path, out _);
                    storage.ReleaseBatch(fileBatch);
                } else {
                    storage.DeleteBatch(fileBatch);
                }
            });
            Assert.Equal(25, working.Count + storage.GetQueueFiles(queueName).Count);
        }

        [Fact]
        public async Task ProcessAsync_WhenPassesOverlap_SendsOldEventsOnce() {
            // Arrange
            Reset();
            var storage = GetStorage();
            var client = new SlowSubmissionClient();
            using var queue = CreateQueue(storage, client);
            EnqueueOldEvents(storage, queue, 8);

            // Act
            var slowPass = queue.ProcessAsync();
            await queue.ProcessAsync();
            client.CompleteFirstRequest();
            await slowPass;

            // Assert
            Assert.Equal(Enumerable.Range(0, 8).Select(i => i.ToString()), client.SentMessages.OrderBy(m => m));
            Assert.Empty(storage.GetObjectList());
        }

        [Fact]
        public async Task ProcessAsync_WhenAnotherPassIsRunning_SendsNewEvents() {
            // Arrange
            Reset();
            var storage = GetStorage();
            var client = new SlowSubmissionClient();
            using var queue = CreateQueue(storage, client);
            queue.Enqueue(new Event { Message = "first" });
            var slowPass = queue.ProcessAsync();
            queue.Enqueue(new Event { Message = "second" });

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.False(slowPass.IsCompleted);
            Assert.Equal(new[] { "first", "second" }, client.SentMessages);

            client.CompleteFirstRequest();
            await slowPass;
        }

        [Fact]
        public async Task ProcessAsync_AfterOverlappingPassesFinish_RecoversStaleLocks() {
            // Arrange
            Reset();
            var storage = GetStorage();
            var client = new SlowSubmissionClient();
            using var queue = CreateQueue(storage, client);
            queue.Enqueue(new Event { Message = "first" });
            var slowPass = queue.ProcessAsync();
            await queue.ProcessAsync();
            client.CompleteFirstRequest();
            await slowPass;

            queue.Enqueue(new Event { Message = "abandoned" });
            Assert.True(storage.LockFile(Assert.Single(storage.GetObjectList())));
            SetLockTime(storage, DateTimeOffset.UtcNow.AddHours(-2));

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { "first", "abandoned" }, client.SentMessages);
            Assert.Empty(storage.GetObjectList());
        }

        [Fact]
        public async Task ProcessAsync_WhenOverlappingPassHoldsExpiredLock_SendsEventOnce() {
            // Arrange
            Reset();
            var storage = GetStorage();
            var client = new SlowSubmissionClient();
            using var queue = CreateQueue(storage, client);
            queue.Enqueue(new Event { Message = "first" });
            var slowPass = queue.ProcessAsync();
            SetLockTime(storage, DateTimeOffset.UtcNow.AddHours(-2));

            // Act
            await queue.ProcessAsync();
            client.CompleteFirstRequest();
            await slowPass;

            // Assert
            Assert.Equal(new[] { "first" }, client.SentMessages);
        }

        [Fact]
        public async Task ProcessAsync_WhenTwoQueuesShareStorage_SendsOldEventsOnce() {
            // Arrange
            Reset();
            var storage = GetStorage();
            var client = new SlowSubmissionClient();
            using var queue = CreateQueue(storage, client);
            using var otherQueue = CreateQueue(OpenAgain(storage), client);
            EnqueueOldEvents(storage, queue, 8);

            // Act
            var slowPass = queue.ProcessAsync();
            await otherQueue.ProcessAsync();
            client.CompleteFirstRequest();
            await slowPass;

            // Assert
            Assert.Equal(Enumerable.Range(0, 8).Select(i => i.ToString()), client.SentMessages.OrderBy(m => m));
            Assert.Empty(storage.GetObjectList());
        }

        [Fact]
        public async Task ProcessAsync_WhenOtherProcessCrashedWhileSending_RecoversEventsAfterLockExpires() {
            // Arrange
            Reset();
            var storage = GetStorage();
            var client = new SlowSubmissionClient();
            client.CompleteFirstRequest();
            using var queue = CreateQueue(storage, client);
            EnqueueOldEvents(storage, queue, 2);
            Assert.Equal(2, OpenAgain(storage).GetEventBatch(QueueName).Count);

            // Act
            await queue.ProcessAsync();
            var sentBeforeExpiry = client.SentMessages.ToList();
            SetLockTime(storage, DateTimeOffset.UtcNow.AddHours(-2));
            await queue.ProcessAsync();

            // Assert
            Assert.Empty(sentBeforeExpiry);
            Assert.Equal(new[] { "0", "1" }, client.SentMessages.OrderBy(m => m));
            Assert.Empty(storage.GetObjectList());
        }

        [Fact]
        public async Task ProcessAsync_WhenOlderClientLeftLock_RecoversEvent() {
            // Arrange
            Reset();
            var storage = GetStorage();
            var client = new SlowSubmissionClient();
            client.CompleteFirstRequest();
            using var queue = CreateQueue(storage, client);
            queue.Enqueue(new Event { Message = "abandoned" });
            string path = Assert.Single(storage.GetObjectList()).Path;
            Assert.True(storage.RenameObject(path, path + ".x"));
            SetModified(storage, path + ".x", DateTime.Now.AddHours(-2));

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { "abandoned" }, client.SentMessages);
            Assert.Empty(storage.GetObjectList());
        }

        [Fact]
        public void GetEventBatch_WithOldEvents_HidesLocksFromOlderClients() {
            // Arrange
            Reset();
            var storage = GetStorage();
            using var queue = CreateQueue(storage, new SlowSubmissionClient());
            EnqueueOldEvents(storage, queue, 1);

            // Act
            var batch = storage.GetEventBatch(QueueName);

            // Assert
            Assert.Single(batch);
            Assert.Single(storage.GetObjectList());
            Assert.Empty(storage.GetObjectList(Path.Combine(QueueName, "q", "*.x")));
            Assert.Empty(storage.GetObjectList(Path.Combine(QueueName, "q", "*.json")));
        }

        [Fact]
        public void ReleaseBatch_WithOldEvent_KeepsCreatedDateAndAttempts() {
            // Arrange
            Reset();
            var storage = GetStorage();
            using var queue = CreateQueue(storage, new SlowSubmissionClient());
            EnqueueOldEvents(storage, queue, 1);
            var created = Assert.Single(storage.GetObjectList()).Created;

            // Act
            storage.ReleaseBatch(storage.GetEventBatch(QueueName));

            // Assert
            var file = Assert.Single(storage.GetQueueFiles(QueueName));
            Assert.Equal(created, file.Created);
            Assert.Equal(1, file.GetAttempts());
        }

        private const string QueueName = "test-api";

        /// <summary>Changes when the locked events were locked, which is stored in the lock's extension.</summary>
        protected static void SetLockTime(IObjectStorage storage, DateTimeOffset lockTime) {
            foreach (string path in storage.GetObjectList().Select(f => f.Path).ToList())
                Assert.True(storage.RenameObject(path, path.Substring(0, path.LastIndexOf(".x")) + ".x" + lockTime.ToUnixTimeMilliseconds()));
        }

        protected static DefaultEventQueue CreateQueue(IObjectStorage storage, ISubmissionClient client) {
            var config = new ExceptionlessConfiguration(new DefaultDependencyResolver()) { ApiKey = "test-api-key" };
            return new DefaultEventQueue(config, new NullExceptionlessLog(), client, storage, new DefaultJsonSerializer(), Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        protected void EnqueueOldEvents(IObjectStorage storage, DefaultEventQueue queue, int count) {
            for (int i = 0; i < count; i++)
                queue.Enqueue(new Event { Message = i.ToString() });

            foreach (var file in storage.GetObjectList().ToList())
                SetModified(storage, file.Path, DateTime.Now.AddHours(-2));
        }

        /// <summary>Records every event it receives and holds the first request open until told to complete it.</summary>
        protected class SlowSubmissionClient : ISubmissionClient {
            private readonly TaskCompletionSource<SubmissionResponse> _firstResponse = new TaskCompletionSource<SubmissionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            private int _requests;

            public ConcurrentQueue<string> SentMessages { get; } = new ConcurrentQueue<string>();

            public void CompleteFirstRequest() {
                _firstResponse.SetResult(new SubmissionResponse(200));
            }

            public Task<SubmissionResponse> PostEventsAsync(IEnumerable<Event> events, ExceptionlessConfiguration config, IJsonSerializer serializer) {
                foreach (var ev in events)
                    SentMessages.Enqueue(ev.Message);

                return Interlocked.Increment(ref _requests) == 1 ? _firstResponse.Task : Task.FromResult(new SubmissionResponse(200));
            }

            public Task<SubmissionResponse> PostUserDescriptionAsync(string referenceId, UserDescription description, ExceptionlessConfiguration config, IJsonSerializer serializer) {
                throw new NotSupportedException();
            }

            public Task<SettingsResponse> GetSettingsAsync(ExceptionlessConfiguration config, int version, IJsonSerializer serializer) {
                throw new NotSupportedException();
            }

            public Task SendHeartbeatAsync(string sessionIdOrUserId, bool closeSession, ExceptionlessConfiguration config) {
                throw new NotSupportedException();
            }
        }

        [Fact]
        public void CanRoundTripSettingsWithUpdates() {
            var settings = new SettingsDictionary {
                ["MySetting"] = "1111111111111111111111111111111111111111111111111111111111111111111111111111111111"
            };

            var storage = GetStorage();
            storage.SaveObject("test.json", settings);

            settings["MySetting"] = "22222";
            storage.SaveObject("test.json", settings);

            var savedSettings = storage.GetObject<SettingsDictionary>("test.json");
            Assert.Single(savedSettings);
        }
    }
}
