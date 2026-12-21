using System;
using System.Collections.Generic;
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

        [Fact]
        public async Task ProcessAsync_RetriesOversizedBatchInTwoHalvesInOnePass() {
            using var queue = CreateQueue(50, batch => batch.Length > 25 ? 413 : 200);

            await queue.ProcessAsync();

            Assert.Equal(new[] { 50, 25, 25 }, _requests.Select(batch => batch.Length));
            Assert.Equal(new[] { 413, 200, 200 }, _posted.Select(post => post.Response.StatusCode));
            Assert.Equal(_requests[0], _requests.Skip(1).SelectMany(batch => batch));
            Assert.Empty(_storage.GetObjectList());
            Assert.False(queue.IsQueueProcessingSuspended);
        }

        [Fact]
        public async Task ProcessAsync_DiscardsOnlyTheOversizedEventInAPartialBatch() {
            using var queue = CreateQueue(5, batch => batch.Contains("3") ? 413 : 200);

            await queue.ProcessAsync();

            Assert.Single(_requests, batch => batch.Length == 1 && batch[0] == "3");
            var accepted = _posted.Where(post => post.Response.Success).SelectMany(post => post.Events);
            Assert.Equal(new[] { "1", "2", "4", "5" }, accepted.Select(ev => ev.Message).OrderBy(id => id));
            Assert.Empty(_storage.GetObjectList());
            Assert.False(queue.IsQueueProcessingSuspended);
        }

        [Fact]
        public async Task ProcessAsync_ReleasesOnlyUnsentEventsAfterTransientFailure() {
            var responses = new Queue<int>(new[] { 413, 413, 200, 503 });
            using var queue = CreateQueue(4, _ => responses.Dequeue());

            await queue.ProcessAsync();

            Assert.Equal(new[] { 4, 2, 1, 1 }, _requests.Select(batch => batch.Length));
            Assert.True(queue.IsQueueProcessingSuspended);
            AssertReleased(_requests[0].Except(_requests[2]));
        }

        [Fact]
        public async Task ProcessAsync_ReleasesFailedAndPendingHalvesWhenSubmissionThrows() {
            using var queue = CreateQueue(4, batch => batch.Length == 4 ? 413 : throw new TimeoutException());

            await queue.ProcessAsync();

            Assert.Equal(new[] { 4, 2 }, _requests.Select(batch => batch.Length));
            Assert.True(queue.IsQueueProcessingSuspended);
            AssertReleased(_requests[0]);
        }

        [Fact]
        public async Task ProcessAsync_DiscardsPendingHalvesWhenOverQuota() {
            using var queue = CreateQueue(4, batch => batch.Length == 4 ? 413 : 402);

            await queue.ProcessAsync();

            Assert.Equal(new[] { 4, 2 }, _requests.Select(batch => batch.Length));
            Assert.True(queue.AreQueuedItemsDiscarded);
            Assert.Empty(_storage.GetObjectList());
        }

        private void AssertReleased(IEnumerable<string> expected) {
            var files = _storage.GetObjectList();
            Assert.All(files, file => Assert.EndsWith(".1.json", file.Path));
            Assert.Equal(expected.OrderBy(id => id), files.Select(file => _storage.GetObject<Event>(file.Path).Message).OrderBy(id => id));
        }

        private DefaultEventQueue CreateQueue(int count, Func<string[], int> getStatusCode) {
            var config = new ExceptionlessConfiguration(Mock.Of<IDependencyResolver>()) { ApiKey = "test-api-key" };
            var client = new Mock<ISubmissionClient>();
            client.Setup(c => c.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), config, It.IsAny<IJsonSerializer>()))
                .Returns((IEnumerable<Event> events, ExceptionlessConfiguration _, IJsonSerializer _) => {
                    string[] batch = events.Select(ev => ev.Message).ToArray();
                    _requests.Add(batch);
                    return Task.FromResult(new SubmissionResponse(getStatusCode(batch)));
                });

            var queue = new DefaultEventQueue(config, new NullExceptionlessLog(), client.Object, _storage,
                Mock.Of<IJsonSerializer>(), Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            queue.EventsPosted += (_, args) => _posted.Add(args);
            for (int i = 1; i <= count; i++)
                queue.Enqueue(new Event { Message = i.ToString() });

            return queue;
        }
    }
}
