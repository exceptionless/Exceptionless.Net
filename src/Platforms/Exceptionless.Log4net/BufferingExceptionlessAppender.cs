using System;
using log4net.Appender;
using log4net.Core;

namespace Exceptionless.Log4net {
    public class BufferingExceptionlessAppender : BufferingAppenderSkeleton {
        private ExceptionlessClient _client = ExceptionlessClient.Default;
        private bool _ownsClient;

        public string ApiKey { get; set; }
        public string ServerUrl { get; set; }

        protected override void SendBuffer(LoggingEvent[] events) {
            foreach (var e in events)
                _client.SubmitFromLogEvent(e);
        }

        public override void ActivateOptions() {
            base.ActivateOptions();

            if (String.IsNullOrEmpty(ApiKey) && String.IsNullOrEmpty(ServerUrl))
                return;

            _client = new ExceptionlessClient(config => {
                if (!String.IsNullOrEmpty(ApiKey) && ApiKey != "API_KEY_HERE")
                    config.ApiKey = ApiKey;
                if (!String.IsNullOrEmpty(ServerUrl))
                    config.ServerUrl = ServerUrl;

                config.UseInMemoryStorage();

                // Rely on Logging Rules
                config.SetDefaultMinLogLevel(Logging.LogLevel.Trace);
            });
            _ownsClient = true;
        }

        protected override void Append(LoggingEvent loggingEvent) {
            if (!_client.Configuration.IsValid)
                return;

            var minLogLevel = _client.Configuration.Settings.GetMinLogLevel(loggingEvent.LoggerName);
            if (loggingEvent.Level.ToLogLevel() < minLogLevel)
                return;

            base.Append(loggingEvent);
        }

        /// <summary>
        /// How long closing the appender waits for the queued events to be sent.
        /// </summary>
        internal TimeSpan CloseTimeout { get; set; } = TimeSpan.FromSeconds(30);

        public override bool Flush(int millisecondsTimeout) {
            bool flushed = base.Flush(millisecondsTimeout);
            return _client.TryProcessQueue(TimeSpan.FromMilliseconds(millisecondsTimeout), ErrorHandler) && flushed;
        }

        protected override void OnClose() {
            base.OnClose();

            // The appender is closing either way, so the result doesn't matter here.
            _client.TryProcessQueue(CloseTimeout, ErrorHandler);
            if (_ownsClient)
                ((IDisposable)_client).Dispose();
        }
    }
}
