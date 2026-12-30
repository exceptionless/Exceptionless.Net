using System.Runtime.CompilerServices;
using Exceptionless.Queue;
using Exceptionless.Storage;

namespace Exceptionless.Dependency {
    /// <summary>
    /// Tracks the default services of a resolver that do background work. All clients that use the resolver share them,
    /// so they are stopped with the last client and started again if a new client uses the resolver.
    /// Services registered by the app are not tracked, because the app or the resolver owns them.
    /// </summary>
    internal sealed class DefaultServices {
        private static readonly ConditionalWeakTable<IDependencyResolver, DefaultServices> _services = new ConditionalWeakTable<IDependencyResolver, DefaultServices>();

        private readonly object _lock = new object();
        private DefaultEventQueue _queue;
        private PersistedDictionary _clientData;
        private int _clientCount;
        private bool _isStopped;
        private bool _isQueueUsed;

        public static DefaultServices For(IDependencyResolver resolver) {
            return _services.GetValue(resolver, _ => new DefaultServices());
        }

        /// <summary>
        /// True if anything resolved the queue, also one that was registered by the app. Plugins can use it without the client.
        /// </summary>
        public bool IsQueueUsed {
            get {
                lock (_lock)
                    return _isQueueUsed || _queue is not null;
            }
        }

        public void MarkQueueAsUsed() {
            lock (_lock)
                _isQueueUsed = true;
        }

        public DefaultEventQueue Track(DefaultEventQueue queue) {
            lock (_lock) {
                _queue = queue;

                // A disposed client can still create the queue by submitting an event.
                if (_isStopped)
                    _queue?.Dispose();
            }

            return queue;
        }

        public PersistedDictionary Track(PersistedDictionary clientData) {
            lock (_lock)
                _clientData = clientData;

            return clientData;
        }

        public void AddClient() {
            lock (_lock) {
                _clientCount++;
                if (!_isStopped)
                    return;

                _isStopped = false;
                _queue?.Start();
            }
        }

        /// <summary>
        /// Stops the queue timer if this was the last client.
        /// </summary>
        /// <returns>True if no client uses the resolver anymore.</returns>
        public bool RemoveClient() {
            lock (_lock) {
                if (--_clientCount > 0)
                    return false;

                _isStopped = true;
                _queue?.Dispose();
                return true;
            }
        }

        public void SavePendingChanges() {
            PersistedDictionary clientData;
            lock (_lock)
                clientData = _clientData;

            clientData?.SavePendingChanges();
        }
    }
}
