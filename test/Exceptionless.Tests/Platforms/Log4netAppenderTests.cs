#if NET10_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Log4net;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Submission;
using Exceptionless.Tests.Utility;
using log4net.Appender;
using log4net.Core;
using Xunit;

namespace Exceptionless.Tests.Platforms {
    public class Log4netAppenderTests {
        private const string ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest";

        [Fact]
        public void ExceptionlessAppender_Flush_SendsQueuedEvents() {
            var appender = new ExceptionlessAppender { ApiKey = ApiKey };
            appender.ActivateOptions();
            var submissionClient = UseInMemorySubmissionClient(appender);

            appender.DoAppend(CreateLoggingEvent());

            Assert.True(appender.Flush(5000));
            Assert.Single(submissionClient.Events);
            appender.Close();
        }

        [Fact]
        public void ExceptionlessAppender_Close_SendsQueuedEvents() {
            var appender = new ExceptionlessAppender { ApiKey = ApiKey };
            appender.ActivateOptions();
            var submissionClient = UseInMemorySubmissionClient(appender);

            appender.DoAppend(CreateLoggingEvent());
            appender.Close();

            Assert.Single(submissionClient.Events);
        }

        [Fact]
        public void BufferingExceptionlessAppender_Close_SendsBufferedEvents() {
            var appender = new BufferingExceptionlessAppender { ApiKey = ApiKey, BufferSize = 10 };
            appender.ActivateOptions();
            var submissionClient = UseInMemorySubmissionClient(appender);

            appender.DoAppend(CreateLoggingEvent("first"));
            appender.DoAppend(CreateLoggingEvent("second"));
            Assert.Empty(submissionClient.Events);

            appender.Close();

            Assert.Equal(2, submissionClient.Events.Count);
        }

        [Theory]
        [InlineData(typeof(ExceptionlessAppender))]
        [InlineData(typeof(BufferingExceptionlessAppender))]
        public async Task Close_WhenServerDoesNotRespond_ReturnsAfterTimeout(Type appenderType) {
            // Arrange
            var appender = CreateAppender(appenderType);
            var submissionClient = new UnresponsiveSubmissionClient();
            GetClient(appender).Configuration.Resolver.Register<ISubmissionClient>(submissionClient);
            var closeTimeout = appenderType.GetProperty("CloseTimeout", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(closeTimeout);
            closeTimeout.SetValue(appender, TimeSpan.FromMilliseconds(50));
            appender.DoAppend(CreateLoggingEvent());

            // Act
            var close = Task.Run(appender.Close, TestContext.Current.CancellationToken);
            var completed = await Task.WhenAny(close, Task.Delay(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
            submissionClient.Respond();
            await close;

            // Assert
            Assert.Same(close, completed);
        }

        [Theory]
        [InlineData(typeof(ExceptionlessAppender))]
        [InlineData(typeof(BufferingExceptionlessAppender))]
        public void FlushAndClose_WhenQueueCannotBeProcessed_DoNotThrow(Type appenderType) {
            // Arrange
            var appender = CreateAppender(appenderType);
            GetClient(appender).Configuration.Resolver.Register(typeof(ISubmissionClient), () => throw new InvalidOperationException("Test"));

            // Act
            bool flushed = appender.Flush(5000);
            var closeException = Record.Exception(appender.Close);

            // Assert
            Assert.False(flushed);
            Assert.Null(closeException);
        }

        private static AppenderSkeleton CreateAppender(Type appenderType) {
            var appender = (AppenderSkeleton)Activator.CreateInstance(appenderType)!;
            appenderType.GetProperty(nameof(ExceptionlessAppender.ApiKey))!.SetValue(appender, ApiKey);
            appender.ActivateOptions();
            return appender;
        }

        private static ExceptionlessClient GetClient(IAppender appender) {
            var field = appender.GetType().GetField("_client", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            var client = (ExceptionlessClient)field.GetValue(appender)!;
            Assert.NotSame(ExceptionlessClient.Default, client);
            return client;
        }

        private static InMemorySubmissionClient UseInMemorySubmissionClient(IAppender appender) {
            var client = GetClient(appender);
            var submissionClient = new InMemorySubmissionClient();
            client.Configuration.Resolver.Register<ISubmissionClient>(submissionClient);
            client.Configuration.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
            return submissionClient;
        }

        private static LoggingEvent CreateLoggingEvent(string message = "test message") {
            return new LoggingEvent(typeof(Log4netAppenderTests), null, "Test", Level.Error, message, null);
        }

        private class UnresponsiveSubmissionClient : ISubmissionClient {
            private readonly TaskCompletionSource<SubmissionResponse> _response = new TaskCompletionSource<SubmissionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

            public void Respond() {
                _response.TrySetResult(new SubmissionResponse(202, "Accepted"));
            }

            public Task<SubmissionResponse> PostEventsAsync(IEnumerable<Event> events, ExceptionlessConfiguration config, IJsonSerializer serializer) {
                return _response.Task;
            }

            public Task<SubmissionResponse> PostUserDescriptionAsync(string referenceId, UserDescription description, ExceptionlessConfiguration config, IJsonSerializer serializer) {
                return Task.FromResult(new SubmissionResponse(200, "OK"));
            }

            public Task<SettingsResponse> GetSettingsAsync(ExceptionlessConfiguration config, int version, IJsonSerializer serializer) {
                return Task.FromResult(new SettingsResponse(true));
            }

            public Task SendHeartbeatAsync(string sessionIdOrUserId, bool closeSession, ExceptionlessConfiguration config) {
                return Task.CompletedTask;
            }
        }
    }
}
#endif
