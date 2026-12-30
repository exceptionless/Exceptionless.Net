#if NET10_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Extensions;
using Exceptionless.Extensions.Logging;
using Exceptionless.Models;
using Exceptionless.Queue;
using Exceptionless.Submission;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Platforms {
    public class ExceptionlessLoggerProviderTests {
        private readonly Mock<ISubmissionClient> _submissionClient = new Mock<ISubmissionClient>();

        [Fact]
        public void Dispose_WithEventsFromAnEarlierRun_SendsThem() {
            // Arrange
            SetupPost(Task.FromResult(new SubmissionResponse(202)));
            var client = CreateClient();
            var storage = client.Configuration.Resolver.GetFileStorage();
            storage.Enqueue(client.Configuration.GetQueueName(), new Event { Type = Event.KnownTypes.Log, Message = "Test" });
            var provider = CreateProviderThatDisposes(client);

            // Act
            provider.Dispose();

            // Assert
            VerifyPosts(Times.Once());
            Assert.Empty(storage.GetObjectList());
        }

        [Fact]
        public void Dispose_WithQueueFromApp_ProcessesIt() {
            // Arrange
            var queue = new Mock<IEventQueue>();
            queue.Setup(q => q.ProcessAsync()).Returns(Task.CompletedTask);
            var client = CreateClient();
            client.Configuration.Resolver.Register(queue.Object);
            var provider = CreateProviderThatDisposes(client);

            // Act
            provider.Dispose();

            // Assert
            queue.Verify(q => q.ProcessAsync(), Times.Once());
        }

        [Fact]
        public async Task Dispose_WhenUploadHangs_ReturnsAfterTheDisposeTimeout() {
            // Arrange
            SetupPost(new TaskCompletionSource<SubmissionResponse>().Task);
            var client = CreateClient();
            client.DisposeTimeout = TimeSpan.FromMilliseconds(200);
            client.SubmitLog("Test");
            var provider = CreateProviderThatDisposes(client);

            // Act
            var dispose = Task.Run(provider.Dispose, TestContext.Current.CancellationToken);
            var firstCompleted = await Task.WhenAny(dispose, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));

            // Assert
            Assert.Same(dispose, firstCompleted);
            VerifyPosts(Times.Once());
        }

        private ExceptionlessClient CreateClient() {
            return new ExceptionlessClient(c => {
                c.ApiKey = "test-api-key";
                c.Resolver.Register(_submissionClient.Object);
            });
        }

        /// <summary>
        /// The provider only disposes <see cref="ExceptionlessClient.Default" />, which other tests share. This makes it dispose its own client instead.
        /// </summary>
        private static ExceptionlessLoggerProvider CreateProviderThatDisposes(ExceptionlessClient client) {
            var provider = new ExceptionlessLoggerProvider(client);
            typeof(ExceptionlessLoggerProvider).GetField("_shouldDispose", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(provider, true);
            return provider;
        }

        private void SetupPost(Task<SubmissionResponse> response) {
            _submissionClient.Setup(c => c.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), It.IsAny<ExceptionlessConfiguration>(), It.IsAny<IJsonSerializer>())).Returns(response);
        }

        private void VerifyPosts(Times times) {
            _submissionClient.Verify(c => c.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), It.IsAny<ExceptionlessConfiguration>(), It.IsAny<IJsonSerializer>()), times);
        }
    }
}
#endif
