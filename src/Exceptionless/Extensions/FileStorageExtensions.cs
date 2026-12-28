using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Exceptionless.Models;
using Exceptionless.Storage;

namespace Exceptionless.Extensions {
    public static class FileStorageExtensions {
        private static readonly object _lockObject = new object();

        // A locked file ends with this and the time it was locked: "{id}.{attempts}.json.x{unix time in ms}".
        // The time can't be the file's modified time: renaming keeps it, and updating it also changes the created time on Linux.
        // Older clients lock with only ".x" and release any "*.x" file with an old modified time, so they must not find these locks.
        private const string LockExtension = ".x";

        public static void Enqueue(this IObjectStorage storage, string queueName, Event ev) {
            storage.SaveObject(Path.Combine(queueName, "q", Guid.NewGuid().ToString("N") + ".0.json"), ev);
        }

        public static void CleanupQueueFiles(this IObjectStorage storage, string queueName, TimeSpan? maxAge = null, int? maxAttempts = null) {
            maxAge = maxAge ?? TimeSpan.FromDays(7);
            maxAttempts = maxAttempts ?? 3;

            foreach (var file in storage.GetObjectList(Path.Combine(queueName, "q", "*"), 500).ToList()) {
                if (DateTime.Now.Subtract(file.Created) > maxAge.Value)
                    storage.DeleteObject(file.Path);
                if (GetAttempts(file) >= maxAttempts.Value)
                    storage.DeleteObject(file.Path);
            }
        }

        public static ICollection<ObjectInfo> GetQueueFiles(this IObjectStorage storage, string queueName, int? limit = null, DateTime? maxCreatedDate = null) {
            return storage.GetObjectList(Path.Combine(queueName, "q", "*.json"), limit, maxCreatedDate).OrderByDescending(f => f.Created).ToList();
        }

        public static bool IncrementAttempts(this IObjectStorage storage, ObjectInfo info) {
            string[] parts = info.Path.Split('.');
            if (parts.Length < 3)
                throw new ArgumentException($"Path \"{info.Path}\" must contain the number of attempts.");

            if (!Int32.TryParse(parts[1], out int version))
                throw new ArgumentException($"Path \"{info.Path}\" must contain the number of attempts.");

            version++;
            string newPath = String.Join(".", parts[0], version, parts[2]);
            if (parts.Length == 4)
                newPath += "." + parts[3];

            string originalPath = info.Path;
            info.Path = newPath;

            return storage.RenameObject(originalPath, newPath);
        }

        public static int GetAttempts(this ObjectInfo info) {
            string[] parts = info.Path.Split('.');
            if (parts.Length != 3)
                return 0;

            return !Int32.TryParse(parts[1], out int attempts) ? 0 : attempts;
        }

        public static bool LockFile(this IObjectStorage storage, ObjectInfo info) {
            if (IsLocked(info))
                return false;

            string lockedPath = String.Concat(info.Path, LockExtension, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));

            bool success = storage.RenameObject(info.Path, lockedPath);
            if (!success)
                return false;

            info.Path = lockedPath;
            return true;
        }

        public static bool ReleaseFile(this IObjectStorage storage, ObjectInfo info) {
            if (!IsLocked(info))
                return false;

            string path = info.Path.Substring(0, info.Path.LastIndexOf('.'));

            bool success = storage.RenameObject(info.Path, path);
            if (!success)
                return false;

            info.Path = path;
            return true;
        }

        public static void ReleaseStaleLocks(this IObjectStorage storage, string queueName, TimeSpan? maxLockAge = null) {
            foreach (var file in storage.GetStaleLocks(queueName, maxLockAge))
                storage.ReleaseFile(file);
        }

        internal static ICollection<ObjectInfo> GetStaleLocks(this IObjectStorage storage, string queueName, TimeSpan? maxLockAge = null) {
            var maxAge = maxLockAge ?? TimeSpan.FromHours(1);
            return storage.GetObjectList(Path.Combine(queueName, "q", "*" + LockExtension + "*"), 500).Where(f => IsStaleLock(f, maxAge)).ToList();
        }

        private static bool IsLocked(ObjectInfo info) {
            return Path.GetExtension(info.Path).StartsWith(LockExtension, StringComparison.Ordinal);
        }

        private static bool IsStaleLock(ObjectInfo info, TimeSpan maxLockAge) {
            string lockTime = Path.GetExtension(info.Path).Substring(LockExtension.Length);
            if (Int64.TryParse(lockTime, NumberStyles.None, CultureInfo.InvariantCulture, out long lockedAt))
                return lockedAt <= DateTimeOffset.UtcNow.Subtract(maxLockAge).ToUnixTimeMilliseconds();

            // Locked by an older client. This is usually when the event was queued, but there is nothing better to go by.
            return info.Modified < DateTime.Now.Subtract(maxLockAge);
        }

        public static IList<Tuple<ObjectInfo, Event>> GetEventBatch(this IObjectStorage storage, string queueName, int batchSize = 50, DateTime? maxCreatedDate = null) {
            var events = new List<Tuple<ObjectInfo, Event>>();

            lock (_lockObject) {
                foreach (var file in storage.GetQueueFiles(queueName, batchSize * 5, maxCreatedDate)) {
                    if (!storage.LockFile(file))
                        continue;

                    try {
                        storage.IncrementAttempts(file);
                    } catch {}

                    try {
                        var ev = storage.GetObject<Event>(file.Path);
                        events.Add(Tuple.Create(file, ev));
                        if (events.Count == batchSize)
                            break;

                    } catch {}
                }

                return events;
            }
        }

        public static void DeleteFiles(this IObjectStorage storage, IEnumerable<ObjectInfo> files) {
            foreach (var file in files)
                storage.DeleteObject(file.Path);
        }

        public static void DeleteBatch(this IObjectStorage storage, IList<Tuple<ObjectInfo, Event>> batch) {
            foreach (var item in batch)
                storage.DeleteObject(item.Item1.Path);
        }

        public static void ReleaseBatch(this IObjectStorage storage, IList<Tuple<ObjectInfo, Event>> batch) {
            foreach (var item in batch)
                storage.ReleaseFile(item.Item1);
        }
    }
}
