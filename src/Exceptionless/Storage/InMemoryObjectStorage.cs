using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Exceptionless.Storage {
    public class InMemoryObjectStorage : IObjectStorage {
        private readonly Dictionary<string, Tuple<ObjectInfo, object, LinkedListNode<string>>> _storage = new Dictionary<string, Tuple<ObjectInfo, object, LinkedListNode<string>>>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> _evictionOrder = new LinkedList<string>();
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

                return value.Item2 as T;
            }
        }

        public ObjectInfo GetObjectInfo(string path) {
            lock (_lock)
                return _storage.TryGetValue(path, out var value) ? value.Item1 : null;
        }

        public bool Exists(string path) {
            lock (_lock)
                return _storage.ContainsKey(path);
        }

        public bool SaveObject<T>(string path, T value) where T : class {
            if (String.IsNullOrWhiteSpace(path))
                throw new ArgumentNullException(nameof(path));

            lock (_lock) {
                if (_storage.TryGetValue(path, out var existing))
                    _evictionOrder.Remove(existing.Item3);

                _storage[path] = Tuple.Create(new ObjectInfo {
                    Created = DateTime.Now,
                    Modified = DateTime.Now,
                    Path = path
                }, (object)value, _evictionOrder.AddLast(path));

                if (_storage.Count > MaxObjects) {
                    _storage.Remove(_evictionOrder.First.Value);
                    _evictionOrder.RemoveFirst();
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
                if (!_storage.TryGetValue(oldpath, out var value))
                    return false;

                _storage.TryGetValue(newpath, out var replaced);
                if (replaced == value) {
                    // Same key, paths ignore case. Remove it first so the object is kept and the key gets the new casing.
                    _storage.Remove(oldpath);
                    _storage[newpath] = value;
                } else {
                    if (replaced != null)
                        _evictionOrder.Remove(replaced.Item3);

                    // Add before removing, the other way around changes the order GetObjectList returns.
                    _storage[newpath] = value;
                    _storage.Remove(oldpath);
                }

                value.Item1.Path = newpath;
                value.Item1.Modified = DateTime.Now;
                value.Item3.Value = newpath;
            }

            return true;
        }

        public bool DeleteObject(string path) {
            if (String.IsNullOrWhiteSpace(path))
                throw new ArgumentNullException(nameof(path));

            lock (_lock) {
                if (!_storage.TryGetValue(path, out var value))
                    return false;

                _storage.Remove(path);
                _evictionOrder.Remove(value.Item3);
            }

            return true;
        }

        public IEnumerable<ObjectInfo> GetObjectList(string searchPattern = null, int? limit = null, DateTime? maxCreatedDate = null) {
            if (searchPattern == null)
                searchPattern = "*";
            if (!maxCreatedDate.HasValue)
                maxCreatedDate = DateTime.MaxValue;

            var regex = new Regex("^" + Regex.Escape(searchPattern).Replace("\\*", ".*?") + "$");
            lock (_lock)
                return _storage.Keys.Where(k => regex.IsMatch(k)).Select(k => _storage[k].Item1).Where(f => f.Created <= maxCreatedDate).Take(limit ?? Int32.MaxValue).ToList();
        }

        public void Dispose() {
            lock (_lock) {
                _storage.Clear();
                _evictionOrder.Clear();
            }
        }
    }
}