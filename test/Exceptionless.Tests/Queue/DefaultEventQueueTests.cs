using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Queue;
using Exceptionless.Storage;
using Exceptionless.Submission;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Queue {
    public class DefaultEventQueueTests {
        private readonly InMemoryObjectStorage _storage = new InMemoryObjectStorage();
        private readonly List<string[]> _requests = new List<string[]>();
        private readonly List<EventsPostedEventArgs> _posted = new List<EventsPostedEventArgs>();

        [Theory]
        [InlineData(400, 0, 10)]
        [InlineData(401, 0, 10)]
        [InlineData(402, 0, 0)]
        [InlineData(404, 0, 10)]
        [InlineData(500, 50, 10)]
        [InlineData(503, 50, 10)]
        public async Task ProcessAsync_WhenServerRejectsBatch_StopsAndKeepsRetryableEvents(int statusCode, int expectedReleased, int expectedUntouched) {
            // Arrange
            using var queue = CreateQueue(60, _ => statusCode);

            // The clock on .NET Framework is coarse, so events queued just now can still have no age, and 402 only clears older events.
            foreach (var file in _storage.GetObjectList())
                file.Created = file.Created.AddMinutes(-1);

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(50, Assert.Single(_requests).Length);
            Assert.True(queue.IsQueueProcessingSuspended);
            Assert.Equal(expectedReleased, _storage.GetObjectList("*.1.json").Count());
            Assert.Equal(expectedUntouched, _storage.GetObjectList("*.0.json").Count());
            Assert.Equal(expectedReleased + expectedUntouched, _storage.Count);
        }

        [Fact]
        public async Task ProcessAsync_WhenHandlerSuspendsQueueAfterTooLargeBatch_ReleasesTheBatch() {
            // Arrange
            using var queue = CreateQueue(4, batch => batch.Length is 4 ? 413 : 200);
            queue.EventsPosted += (_, _) => queue.SuspendProcessing();

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Single(_requests);
            AssertReleased(_requests[0]);
        }

        [Fact]
        public async Task ProcessAsync_WhenBatchIsTooLarge_RetriesHalvesInOnePass() {
            // Arrange
            using var queue = CreateQueue(50, batch => batch.Length > 25 ? 413 : 200);

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { 50, 25, 25 }, _requests.Select(batch => batch.Length));
            Assert.Equal(new[] { 413, 200, 200 }, _posted.Select(post => post.Response.StatusCode));
            Assert.Equal(_requests[0], _requests.Skip(1).SelectMany(batch => batch));
            Assert.Empty(_storage.GetObjectList());
            Assert.False(queue.IsQueueProcessingSuspended);
        }

        [Fact]
        public async Task ProcessAsync_WhenOneEventIsTooLarge_DiscardsOnlyThatEvent() {
            // Arrange
            using var queue = CreateQueue(5, batch => batch.Contains("3") ? 413 : 200);

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Single(_requests, batch => batch.Length is 1 && String.Equals(batch[0], "3"));
            var accepted = _posted.Where(post => post.Response.Success).SelectMany(post => post.Events);
            Assert.Equal(new[] { "1", "2", "4", "5" }, accepted.Select(ev => ev.Message).OrderBy(id => id));
            Assert.Empty(_storage.GetObjectList());
            Assert.False(queue.IsQueueProcessingSuspended);
        }

        [Fact]
        public async Task ProcessAsync_WhenHalfFailsTransiently_ReleasesOnlyUnsentEvents() {
            // Arrange
            var responses = new Queue<int>(new[] { 413, 413, 200, 503 });
            using var queue = CreateQueue(4, _ => responses.Dequeue());

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { 4, 2, 1, 1 }, _requests.Select(batch => batch.Length));
            Assert.True(queue.IsQueueProcessingSuspended);
            AssertReleased(_requests[0].Except(_requests[2]));
        }

        [Fact]
        public async Task ProcessAsync_WhenSubmissionThrows_ReleasesFailedAndPendingHalves() {
            // Arrange
            using var queue = CreateQueue(4, batch => batch.Length is 4 ? 413 : throw new TimeoutException());

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { 4, 2 }, _requests.Select(batch => batch.Length));
            Assert.True(queue.IsQueueProcessingSuspended);
            AssertReleased(_requests[0]);
        }

        [Fact]
        public async Task ProcessAsync_WhenOverQuota_DiscardsPendingHalves() {
            // Arrange
            using var queue = CreateQueue(4, batch => batch.Length is 4 ? 413 : 402);

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { 4, 2 }, _requests.Select(batch => batch.Length));
            Assert.True(queue.AreQueuedItemsDiscarded);
            Assert.Empty(_storage.GetObjectList());
        }

        [Fact]
        public async Task ProcessAsync_WhenFlushedWhileSuspended_FinishesTheSplitBatch() {
            // Arrange
            using var queue = CreateQueue(4, batch => batch.Length > 1 ? 413 : 200);
            queue.SuspendProcessing();

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(4, _posted.Count(post => post.Response.Success));
            Assert.Empty(_storage.GetObjectList());
        }

        [Fact]
        public async Task ProcessAsync_WithBacklogOverTheLimit_RemembersTheAcceptedBatchSize() {
            // Arrange
            using var queue = CreateQueue(200, batch => batch.Length > 25 ? 413 : 200);

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Single(_posted, post => post.Response.RequestEntityTooLarge);
            Assert.Empty(_storage.GetObjectList());
        }

        [Fact]
        public async Task ProcessAsync_WithOversizedEventsInFirstBatch_KeepsBatchSizeForBacklog() {
            // Arrange
            using var queue = CreateQueue(200, batch => batch.Intersect(_requests[0].Where((_, index) => index % 5 == 0)).Any() ? 413 : 200);

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { 50, 50, 50 }, _requests.Where(batch => !batch.Intersect(_requests[0]).Any()).Select(batch => batch.Length));
            Assert.Equal(190, _posted.Where(post => post.Response.Success).Sum(post => post.Events.Count));
            Assert.Empty(_storage.GetObjectList());
        }

        [Fact]
        public async Task ProcessAsync_WhenOverQuotaAndStorageThrows_DiscardsNewEvents() {
            // Arrange
            using var queue = CreateQueue(4, batch => batch.Length is 4 ? 413 : 402, CreateStorageWithFailingDeletes());

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { 4, 2 }, _requests.Select(batch => batch.Length));
            Assert.True(queue.AreQueuedItemsDiscarded);
        }

        [Fact]
        public async Task ProcessAsync_WhenStorageThrowsAfterASplit_ReleasesThePendingHalf() {
            // Arrange
            using var queue = CreateQueue(4, batch => batch.Length is 4 ? 413 : 200, CreateStorageWithFailingDeletes());

            // Act
            await queue.ProcessAsync();

            // Assert
            Assert.Equal(new[] { 4, 2 }, _requests.Select(batch => batch.Length));
            Assert.Equal(2, _storage.GetObjectList("*.json").Count());
        }

        private void AssertReleased(IEnumerable<string> expected) {
            var files = _storage.GetObjectList();
            Assert.All(files, file => Assert.EndsWith(".1.json", file.Path));
            Assert.Equal(expected.OrderBy(id => id), files.Select(file => _storage.GetObject<Event>(file.Path).Message).OrderBy(id => id));
        }

        private IObjectStorage CreateStorageWithFailingDeletes() {
            var storage = new Mock<IObjectStorage>();
            storage.Setup(s => s.SaveObject(It.IsAny<string>(), It.IsAny<Event>())).Returns((string path, Event ev) => _storage.SaveObject(path, ev));
            storage.Setup(s => s.GetObject<Event>(It.IsAny<string>())).Returns((string path) => _storage.GetObject<Event>(path));
            storage.Setup(s => s.RenameObject(It.IsAny<string>(), It.IsAny<string>())).Returns((string from, string to) => _storage.RenameObject(from, to));
            storage.Setup(s => s.GetObjectList(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<DateTime?>())).Returns((string pattern, int? limit, DateTime? max) => _storage.GetObjectList(pattern, limit, max));
            storage.Setup(s => s.DeleteObject(It.IsAny<string>())).Throws<IOException>();
            return storage.Object;
        }

        private DefaultEventQueue CreateQueue(int count, Func<string[], int> getStatusCode, IObjectStorage storage = null) {
            var config = new ExceptionlessConfiguration(Mock.Of<IDependencyResolver>()) { ApiKey = "test-api-key" };
            var client = new Mock<ISubmissionClient>();
            client.Setup(c => c.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), config, It.IsAny<IJsonSerializer>()))
                .Returns((IEnumerable<Event> events, ExceptionlessConfiguration _, IJsonSerializer _) => {
                    string[] batch = events.Select(ev => ev.Message).ToArray();
                    _requests.Add(batch);
                    return Task.FromResult(new SubmissionResponse(getStatusCode(batch)));
                });

            var queue = new DefaultEventQueue(config, new NullExceptionlessLog(), client.Object, storage ?? _storage,
                Mock.Of<IJsonSerializer>(), Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            queue.EventsPosted += (_, args) => _posted.Add(args);
            for (int i = 1; i <= count; i++)
                queue.Enqueue(new Event { Message = i.ToString() });

            return queue;
        }
    }
}
