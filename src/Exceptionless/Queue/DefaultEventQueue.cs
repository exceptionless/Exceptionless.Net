using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Extensions;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Storage;
using Exceptionless.Submission;

namespace Exceptionless.Queue {
    public class DefaultEventQueue : IEventQueue {
        private readonly IExceptionlessLog _log;
        private readonly ExceptionlessConfiguration _config;
        private readonly ISubmissionClient _client;
        private readonly IObjectStorage _storage;
        private readonly IJsonSerializer _serializer;
        private Timer _queueTimer;
        private readonly TimeSpan _processQueueInterval = TimeSpan.FromSeconds(10);
        private DateTime? _suspendProcessingUntil;
        private DateTime? _discardQueuedItemsUntil;

        public DefaultEventQueue(ExceptionlessConfiguration config, IExceptionlessLog log, ISubmissionClient client, IObjectStorage objectStorage, IJsonSerializer serializer): this(config, log, client, objectStorage, serializer, null, null) {}

        public DefaultEventQueue(ExceptionlessConfiguration config, IExceptionlessLog log, ISubmissionClient client, IObjectStorage objectStorage, IJsonSerializer serializer, TimeSpan? processQueueInterval, TimeSpan? queueStartDelay) {
            _log = log;
            _config = config;
            _client = client;
            _storage = objectStorage;
            _serializer = serializer;
            if (processQueueInterval.HasValue)
                _processQueueInterval = processQueueInterval.Value;

            _queueTimer = new Timer(OnProcessQueueAsync, null, queueStartDelay ?? TimeSpan.FromSeconds(2), _processQueueInterval);
        }

        public void Enqueue(Event ev) {
            if (AreQueuedItemsDiscarded) {
                _log.Info(typeof(ExceptionlessClient), "Queue items are currently being discarded. The event will not be queued.");
                return;
            }

            _storage.Enqueue(_config.GetQueueName(), ev);
        }

        public async Task ProcessAsync() {
            if (!_config.Enabled) {
                _log.Info(typeof(DefaultEventQueue), "Configuration is disabled. The queue will not be processed.");
                return;
            }

            Stack<IList<Tuple<ObjectInfo, Event>>> pendingBatches = null;
            try {
                _log.Trace(typeof(DefaultEventQueue), "Processing queue...");
                string queueName = _config.GetQueueName();
                _storage.CleanupQueueFiles(queueName, _config.QueueMaxAge, _config.QueueMaxAttempts);
                _storage.ReleaseStaleLocks(queueName);

                DateTime maxCreatedDate = DateTime.Now;
                DateTime? suspendedUntil = _suspendProcessingUntil;
                int batchSize = _config.SubmissionBatchSize;
                int largestAcceptedSplit = 0;
                bool discardedOversizedEvent = false;
                var batch = _storage.GetEventBatch(queueName, batchSize, maxCreatedDate);
                while (batch.Count > 0) {
                    var action = BatchAction.Delete;

                    try {
                        var events = batch.Select(b => b.Item2).ToList();
                        var response = await _client.PostEventsAsync(events, _config, _serializer).ConfigureAwait(false);
                        if (response.Success) {
                            if (pendingBatches != null)
                                largestAcceptedSplit = Math.Max(largestAcceptedSplit, batch.Count);

                            _log.FormattedInfo(typeof(DefaultEventQueue), "Sent {0} events to \"{1}\".", batch.Count, _config.ServerUrl);
                        } else if (response.ServiceUnavailable) {
                            // You are currently over your rate limit or the servers are under stress.
                            _log.Error(typeof(DefaultEventQueue), "Server returned service unavailable.");
                            SuspendProcessing();
                            action = BatchAction.Release;
                        } else if (response.PaymentRequired) {
                            _log.Warn(typeof(DefaultEventQueue), "Too many events have been submitted, please upgrade your plan.");
                            SuspendProcessing(discardFutureQueuedItems: true, clearQueue: true);
                            while (pendingBatches?.Count > 0)
                                _storage.DeleteBatch(pendingBatches.Pop());
                        } else if (response.UnableToAuthenticate) {
                            // The api key was suspended or could not be authorized.
                            _log.Error(typeof(DefaultEventQueue), "Unable to authenticate, please check your configuration. The event will not be submitted.");
                            SuspendProcessing(TimeSpan.FromMinutes(15));
                        } else if (response.NotFound || response.BadRequest) {
                            // The service end point could not be found.
                            _log.FormattedError(typeof(DefaultEventQueue), "Error while trying to submit data: {0}", response.Message);
                            SuspendProcessing(TimeSpan.FromHours(4));
                        } else if (response.RequestEntityTooLarge) {
                            if (batch.Count > 1) {
                                _log.Warn(typeof(DefaultEventQueue), "Event batch is too large. Retrying in smaller batches.");
                                action = BatchAction.Split;
                            } else {
                                _log.Error(typeof(DefaultEventQueue), "Discarding an event that is too large to submit on its own.");
                                discardedOversizedEvent = true;
                            }
                        } else {
                            _log.Error(typeof(DefaultEventQueue), response.Exception,
                                String.IsNullOrEmpty(response.Message) ? "An error occurred while submitting events." :
                                String.Concat("An error occurred while submitting events: ", response.Message));
                            SuspendProcessing();
                            action = BatchAction.Release;
                        }

                        OnEventsPosted(new EventsPostedEventArgs { Events = events, Response = response });
                    } catch (AggregateException ex) {
                        _log.Error(typeof(DefaultEventQueue), ex, String.Concat("An error occurred while submitting events: ", ex.Flatten().Message));
                        SuspendProcessing();
                        action = BatchAction.Release;
                    } catch (Exception ex) {
                        _log.Error(typeof(DefaultEventQueue), ex, String.Concat("An error occurred while submitting events: ", ex.Message));
                        SuspendProcessing();
                        action = BatchAction.Release;
                    }

                    // An event handler or an overlapping pass can also suspend the queue. A batch that still needs splitting is then released.
                    bool suspendedDuringPass = _suspendProcessingUntil != suspendedUntil;
                    if (action is BatchAction.Split && !suspendedDuringPass) {
                        // Keep the original locks so splitting doesn't consume another queue attempt.
                        int midpoint = batch.Count / 2;
                        pendingBatches ??= new();
                        pendingBatches.Push(batch.Skip(midpoint).ToList());
                        batch = batch.Take(midpoint).ToList();
                        continue;
                    }

                    if (action is BatchAction.Delete)
                        _storage.DeleteBatch(batch);
                    else
                        _storage.ReleaseBatch(batch);

                    // An explicit flush while suspended still finishes the batch it started.
                    bool hasPendingBatches = pendingBatches?.Count > 0;
                    if (action is not BatchAction.Delete || suspendedDuringPass || (IsQueueProcessingSuspended && !hasPendingBatches))
                        break;

                    if (hasPendingBatches) {
                        batch = pendingBatches.Pop();
                        continue;
                    }

                    // Don't rediscover the server's limit for every batch in a backlog. Splits around a single oversized event don't show that limit.
                    if (largestAcceptedSplit > 0 && !discardedOversizedEvent)
                        batchSize = Math.Min(batchSize, largestAcceptedSplit);

                    batch = _storage.GetEventBatch(queueName, batchSize, maxCreatedDate);
                }
            } catch (Exception ex) {
                _log.Error(typeof(DefaultEventQueue), ex, String.Concat("An error occurred processing the queue: ", ex.Message));
                SuspendProcessing();
            } finally {
                ReleasePendingBatches(pendingBatches);
            }
        }

        private void ReleasePendingBatches(Stack<IList<Tuple<ObjectInfo, Event>>> pendingBatches) {
            while (pendingBatches?.Count > 0) {
                try {
                    _storage.ReleaseBatch(pendingBatches.Pop());
                } catch (Exception ex) {
                    _log.Error(typeof(DefaultEventQueue), ex, String.Concat("An error occurred releasing unsent events: ", ex.Message));
                }
            }
        }

        private enum BatchAction {
            Delete,
            Release,
            Split
        }

        private async void OnProcessQueueAsync(object state) {
            if (IsQueueProcessingSuspended)
                return;

            try {
                await ProcessAsync().ConfigureAwait(false);
            } catch (Exception ex) {
                _log.Error(typeof(DefaultEventQueue), ex, String.Concat("An error occurred processing the queue: ", ex.Message));
            }
        }

        public void SuspendProcessing(TimeSpan? duration = null, bool discardFutureQueuedItems = false, bool clearQueue = false) {
            if (!duration.HasValue)
                duration = TimeSpan.FromMinutes(5);

            _log.Info(typeof(DefaultEventQueue), $"Suspending processing for: {duration.Value}.");
            _suspendProcessingUntil = DateTime.Now.Add(duration.Value);
            _queueTimer.Change(duration.Value, _processQueueInterval);

            if (discardFutureQueuedItems)
                _discardQueuedItemsUntil = DateTime.Now.Add(duration.Value);

            if (!clearQueue)
                return;

            // Account is over the limit and we want to ensure that the sample size being sent in will contain newer errors.
            try {
#pragma warning disable 4014
                _storage.CleanupQueueFiles(_config.GetQueueName(), TimeSpan.Zero);
#pragma warning restore 4014
            } catch (Exception) { }
        }

        public event EventHandler<EventsPostedEventArgs> EventsPosted;

        protected virtual void OnEventsPosted(EventsPostedEventArgs e) {
            try {
                if (EventsPosted != null)
                    EventsPosted.Invoke(this, e);
            } catch (Exception ex) {
                _log.Error(typeof(DefaultEventQueue), ex, "Error while calling OnEventsPosted event handlers.");
            }
        }

        internal bool IsQueueProcessingSuspended {
            get { return _suspendProcessingUntil.HasValue && _suspendProcessingUntil.Value > DateTime.Now; }
        }

        internal bool AreQueuedItemsDiscarded {
            get { return _discardQueuedItemsUntil.HasValue && _discardQueuedItemsUntil.Value > DateTime.Now; }
        }

        public void Dispose() {
            if (_queueTimer == null)
                return;

            _queueTimer.Dispose();
            _queueTimer = null;
        }
    }
}