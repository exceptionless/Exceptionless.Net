using System;
using System.Collections.Generic;
using System.IO;

namespace Exceptionless.Storage {
    public class InMemoryObjectStorage : IObjectStorage {
        private readonly Dictionary<string, StorageEntry> _storage = new Dictionary<string, StorageEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> _insertionOrder = new LinkedList<string>();
        private readonly object _lock = new object();

        public InMemoryObjectStorage() : this(1000) {}

        public InMemoryObjectStorage(int maxObjects) {
            MaxObjects = maxObjects;
        }

        public long MaxObjects { get; set; }

        public int Count {
            get {
                lock (_lock)
                    return _storage.Count;
            }
        }

        public T GetObject<T>(string path) where T : class {
            if (String.IsNullOrWhiteSpace(path))
                throw new ArgumentNullException(nameof(path));

            lock (_lock) {
                if (!_storage.TryGetValue(path, out var value))
                    throw new FileNotFoundException();

                return value.Value as T;
            }
        }

        public ObjectInfo GetObjectInfo(string path) {
            lock (_lock)
                return _storage.TryGetValue(path, out var value) ? value.Info : null;
        }

        public bool Exists(string path) {
            lock (_lock)
                return _storage.ContainsKey(path);
        }

        public bool SaveObject<T>(string path, T value) where T : class {
            if (String.IsNullOrWhiteSpace(path))
                throw new ArgumentNullException(nameof(path));

            lock (_lock) {
                DateTime now = DateTime.Now;
                if (_storage.TryGetValue(path, out var existing)) {
                    _insertionOrder.Remove(existing.OrderNode);
                    existing.OrderNode.Value = path;
                    _insertionOrder.AddLast(existing.OrderNode);
                    existing.Info = new ObjectInfo {
                        Created = now,
                        Modified = now,
                        Path = path
                    };
                    existing.Value = value;
                } else {
                    var node = _insertionOrder.AddLast(path);
                    _storage[path] = new StorageEntry(new ObjectInfo {
                        Created = now,
                        Modified = now,
                        Path = path
                    }, value, node);
                }

                while (_storage.Count > MaxObjects && _insertionOrder.First != null) {
                    string oldestKey = _insertionOrder.First.Value;
                    _insertionOrder.RemoveFirst();
                    _storage.Remove(oldestKey);
                }
            }

            return true;
        }

        public bool RenameObject(string oldpath, string newpath) {
            if (String.IsNullOrWhiteSpace(oldpath))
                throw new ArgumentNullException(nameof(oldpath));
            if (String.IsNullOrWhiteSpace(newpath))
                throw new ArgumentNullException(nameof(newpath));

            lock (_lock) {
                if (!_storage.TryGetValue(oldpath, out var entry))
                    return false;

                if (_storage.TryGetValue(newpath, out var overwritten) && !ReferenceEquals(overwritten, entry))
                    _insertionOrder.Remove(overwritten.OrderNode);

                _storage.Remove(oldpath);
                entry.Info.Path = newpath;
                entry.Info.Modified = DateTime.Now;
                entry.OrderNode.Value = newpath;
                _storage[newpath] = entry;
            }

            return true;
        }

        public bool DeleteObject(string path) {
            if (String.IsNullOrWhiteSpace(path))
                throw new ArgumentNullException(nameof(path));

            lock (_lock) {
                if (!_storage.TryGetValue(path, out var entry))
                    return false;

                _storage.Remove(path);
                _insertionOrder.Remove(entry.OrderNode);
            }

            return true;
        }

        public IEnumerable<ObjectInfo> GetObjectList(string searchPattern = null, int? limit = null, DateTime? maxCreatedDate = null) {
            if (searchPattern == null)
                searchPattern = "*";

            DateTime maxDate = maxCreatedDate ?? DateTime.MaxValue;
            int maxCount = limit ?? Int32.MaxValue;
            if (maxCount <= 0)
                return new List<ObjectInfo>();

            var result = new List<ObjectInfo>();
            lock (_lock) {
                foreach (var kvp in _storage) {
                    var info = kvp.Value.Info;
                    if (info.Created <= maxDate && IsWildcardMatch(kvp.Key, searchPattern)) {
                        result.Add(info);
                        if (result.Count == maxCount)
                            break;
                    }
                }
            }

            return result;
        }

        private static bool IsWildcardMatch(string input, string pattern) {
            if (String.Equals(pattern, "*"))
                return true;

            int inputIndex = 0;
            int patternIndex = 0;
            int starIndex = -1;
            int matchIndex = 0;

            while (inputIndex < input.Length) {
                if (patternIndex < pattern.Length && pattern[patternIndex] is '*') {
                    starIndex = patternIndex++;
                    matchIndex = inputIndex;
                } else if (patternIndex < pattern.Length && input[inputIndex] == pattern[patternIndex]) {
                    inputIndex++;
                    patternIndex++;
                } else if (starIndex is not -1) {
                    patternIndex = starIndex + 1;
                    inputIndex = ++matchIndex;
                } else {
                    return false;
                }
            }

            while (patternIndex < pattern.Length && pattern[patternIndex] is '*')
                patternIndex++;

            return patternIndex == pattern.Length;
        }

        public void Dispose() {
            lock (_lock) {
                _storage.Clear();
                _insertionOrder.Clear();
            }
        }

        private sealed class StorageEntry {
            public StorageEntry(ObjectInfo info, object value, LinkedListNode<string> orderNode) {
                Info = info;
                Value = value;
                OrderNode = orderNode;
            }

            public ObjectInfo Info { get; set; }
            public object Value { get; set; }
            public LinkedListNode<string> OrderNode { get; }
        }
    }
}