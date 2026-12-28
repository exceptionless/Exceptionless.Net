using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;

namespace Exceptionless.Extensions.Hosting {
    public sealed class ExceptionlessLifetimeService : IHostedLifecycleService {
        private readonly ExceptionlessClient _exceptionlessClient;
        private readonly IHostEnvironment _hostEnvironment;
        private int _started;

        public ExceptionlessLifetimeService(ExceptionlessClient client) : this(client, null) { }

        /// <summary>
        /// Creates the lifetime service. The host's environment name becomes the client's deployment environment
        /// when none was configured.
        /// </summary>
        public ExceptionlessLifetimeService(ExceptionlessClient client, IHostEnvironment hostEnvironment) {
            _exceptionlessClient = client ?? throw new ArgumentNullException(nameof(client));
            _hostEnvironment = hostEnvironment;
        }

        public Task StartingAsync(CancellationToken cancellationToken) {
            if (Interlocked.Exchange(ref _started, 1) == 1)
                return Task.CompletedTask;

            _exceptionlessClient.Configuration.SetDefaultEnvironment(_hostEnvironment?.EnvironmentName);
            _exceptionlessClient.RegisterAppDomainUnhandledExceptionHandler();
            _exceptionlessClient.RegisterTaskSchedulerUnobservedTaskExceptionHandler();
            return Task.CompletedTask;
        }

        public Task StartAsync(CancellationToken cancellationToken) {
            return Task.CompletedTask;
        }

        public Task StartedAsync(CancellationToken cancellationToken) {
            return Task.CompletedTask;
        }

        public Task StoppingAsync(CancellationToken cancellationToken) {
            if (Volatile.Read(ref _started) == 0)
                return Task.CompletedTask;

            return _exceptionlessClient.ProcessQueueAsync();
        }

        public Task StopAsync(CancellationToken cancellationToken) {
            if (Interlocked.Exchange(ref _started, 0) == 0)
                return Task.CompletedTask;

            return _exceptionlessClient.ShutdownAsync();
        }

        public Task StoppedAsync(CancellationToken cancellationToken) {
            return Task.CompletedTask;
        }
    }
}
