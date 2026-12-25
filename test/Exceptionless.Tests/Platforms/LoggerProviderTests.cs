#if NET10_0_OR_GREATER
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Extensions.Logging;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Queue;
using Exceptionless.Storage;
using Exceptionless.Submission;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Exceptionless.Tests.Platforms {
    public class LoggerProviderTests {
        [Fact]
        public void Constructor_WithConfigureAction_DoesNotUseTheSharedDefaultClient() {
            // Arrange
            ExceptionlessConfiguration configured = null;

            // Act
            using var provider = new ExceptionlessLoggerProvider(c => configured = c);

            // Assert
            Assert.NotNull(configured);
            Assert.NotSame(ExceptionlessClient.Default.Configuration, configured);
        }

        [Fact]
        public void AddExceptionless_WhenServiceProviderIsDisposed_SendsQueuedEvents() {
            // Arrange
            int sent = 0;
            var submissionClient = new Mock<ISubmissionClient>();
            submissionClient
                .Setup(c => c.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), It.IsAny<ExceptionlessConfiguration>(), It.IsAny<IJsonSerializer>()))
                .Returns((IEnumerable<Event> events, ExceptionlessConfiguration _, IJsonSerializer _) => {
                    sent += events.Count();
                    return Task.FromResult(new SubmissionResponse(200));
                });

            var services = new ServiceCollection().AddLogging(b => b.AddExceptionless(c => {
                c.ApiKey = "test-api-key";
                c.Resolver.Register<ISubmissionClient>(submissionClient.Object);
            }));

            // Act
            using (var provider = services.BuildServiceProvider())
                provider.GetRequiredService<ILogger<LoggerProviderTests>>().LogError("Failed");

            // Assert
            Assert.Equal(1, sent);
        }

        [Fact]
        public void AddExceptionless_WithClient_SendsQueuedEventsWhenServiceProviderIsDisposed() {
            // Arrange
            int sent = 0;
            var submissionClient = new Mock<ISubmissionClient>();
            submissionClient
                .Setup(c => c.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), It.IsAny<ExceptionlessConfiguration>(), It.IsAny<IJsonSerializer>()))
                .Returns((IEnumerable<Event> events, ExceptionlessConfiguration _, IJsonSerializer _) => {
                    sent += events.Count();
                    return Task.FromResult(new SubmissionResponse(200));
                });

            using var client = new ExceptionlessClient(c => {
                c.ApiKey = "test-api-key";
                c.UseInMemoryStorage();
                c.Resolver.Register<ISubmissionClient>(submissionClient.Object);
            });
            var services = new ServiceCollection().AddLogging(b => b.AddExceptionless(client));

            // Act
            using (var provider = services.BuildServiceProvider())
                provider.GetRequiredService<ILogger<LoggerProviderTests>>().LogError("Failed");

            // Assert
            Assert.Equal(1, sent);
        }

        [Fact]
        public void Dispose_WhenCalledTwice_SendsQueuedEventsOnce() {
            // Arrange
            int sent = 0;
            var submissionClient = new Mock<ISubmissionClient>();
            submissionClient
                .Setup(c => c.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), It.IsAny<ExceptionlessConfiguration>(), It.IsAny<IJsonSerializer>()))
                .Returns((IEnumerable<Event> events, ExceptionlessConfiguration _, IJsonSerializer _) => {
                    sent += events.Count();
                    return Task.FromResult(new SubmissionResponse(200));
                });

            var provider = new ExceptionlessLoggerProvider(c => {
                c.ApiKey = "test-api-key";
                c.UseInMemoryStorage();
                c.Resolver.Register<ISubmissionClient>(submissionClient.Object);
            });
            provider.CreateLogger(nameof(LoggerProviderTests)).LogError("Failed");

            // Act
            provider.Dispose();
            provider.Dispose();

            // Assert
            Assert.Equal(1, sent);
        }

        [Fact]
        public void AddExceptionless_WithConfigureAction_ConfiguresWhenLoggingIsFirstResolved() {
            // Arrange
            int configured = 0;
            var services = new ServiceCollection().AddLogging(b => b.AddExceptionless(c => configured++));
            Assert.Equal(0, configured);

            // Act
            using var provider = services.BuildServiceProvider();
            provider.GetRequiredService<ILoggerFactory>();

            // Assert
            Assert.Equal(1, configured);
        }

        [Fact]
        public void AddExceptionless_WithAnyArguments_LetsTheContainerOwnTheProvider() {
            // Arrange
            using var client = new ExceptionlessClient();

            // Act
            var services = new ServiceCollection().AddLogging(b => b
                .AddExceptionless()
                .AddExceptionless(client)
                .AddExceptionless("test-api-key")
                .AddExceptionless(c => c.ApiKey = "test-api-key"));

            // Assert
            var providers = services.Where(d => d.ServiceType == typeof(ILoggerProvider)).ToList();
            Assert.Equal(4, providers.Count);
            Assert.All(providers, d => Assert.NotNull(d.ImplementationFactory));
        }

        [Fact]
        public void Dispose_WithConfigureAction_StopsTheQueueOfItsOwnClient() {
            // Arrange
            var queue = new Mock<IEventQueue>();
            queue.Setup(q => q.ProcessAsync()).Returns(Task.CompletedTask);
            var provider = new ExceptionlessLoggerProvider(c => {
                c.ApiKey = "test-api-key";
                c.Resolver.Register(typeof(IEventQueue), () => queue.Object);
            });

            // Act
            provider.Dispose();

            // Assert
            queue.Verify(q => q.ProcessAsync(), Times.Once);
            queue.Verify(q => q.Dispose(), Times.Once);
        }

        [Fact]
        public void Dispose_WithSuppliedClient_LeavesTheQueueRunning() {
            // Arrange
            var queue = new Mock<IEventQueue>();
            queue.Setup(q => q.ProcessAsync()).Returns(Task.CompletedTask);
            using var client = new ExceptionlessClient(c => {
                c.ApiKey = "test-api-key";
                c.Resolver.Register(typeof(IEventQueue), () => queue.Object);
            });
            var provider = new ExceptionlessLoggerProvider(client);

            // Act
            provider.Dispose();

            // Assert
            queue.Verify(q => q.ProcessAsync(), Times.Once);
            queue.Verify(q => q.Dispose(), Times.Never);
        }

        [Fact]
        public async Task ProcessAsync_WhenDisposedWhileSending_ReleasesTheUnsentBatch() {
            // Arrange
            using var storage = new InMemoryObjectStorage();
            var response = new TaskCompletionSource<SubmissionResponse>();
            var submissionClient = new Mock<ISubmissionClient>();
            submissionClient.Setup(c => c.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), It.IsAny<ExceptionlessConfiguration>(), It.IsAny<IJsonSerializer>())).Returns(response.Task);
            var config = new ExceptionlessConfiguration(Mock.Of<IDependencyResolver>()) { ApiKey = "test-api-key" };
            var queue = new DefaultEventQueue(config, new NullExceptionlessLog(), submissionClient.Object, storage, Mock.Of<IJsonSerializer>());
            queue.Enqueue(new Event());
            var sending = queue.ProcessAsync();

            // Act
            queue.Dispose();
            response.SetResult(new SubmissionResponse(503));
            await sending;

            // Assert
            var file = Assert.Single(storage.GetObjectList());
            Assert.EndsWith(".1.json", file.Path);
        }
    }
}
#endif
