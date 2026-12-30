using System;
using System.Collections.Generic;
using System.Linq;

namespace Exceptionless {
    internal static class CollectionEqualityExtensions {
        // Models that all refer to each other can be reached by a huge number of paths, so no more dictionaries and errors than
        // this are hashed when there is a circular reference.
        private const int MAX_HASHED_WITH_CIRCULAR_REFERENCE = 10000;

        // The dictionaries and errors this thread is currently hashing or comparing, outermost first. Models hash their own Data and
        // inner error, so a model that refers back to itself always reaches a dictionary or error that is already in here.
        [ThreadStatic] private static List<object> _hashing;
        [ThreadStatic] private static int _circularReferences;
        [ThreadStatic] private static int _hashed;
        [ThreadStatic] private static bool _sortKeys;
        [ThreadStatic] private static List<object> _comparingSource;
        [ThreadStatic] private static List<object> _comparingOther;

        public static bool CollectionEquals<T>(this IEnumerable<T> source, IEnumerable<T> other) {
            if (source == null && other == null)
                return true;
            
            if (source == null || other == null)
                return false;
            
            var sourceEnumerator = source.GetEnumerator();
            var otherEnumerator = other.GetEnumerator();

            while (sourceEnumerator.MoveNext()) {
                if (!otherEnumerator.MoveNext()) {
                    // counts differ
                    return false;
                }

                var sourceValue = sourceEnumerator.Current;
                var otherValue = otherEnumerator.Current;
                if (sourceValue == null && otherValue == null)
                    continue;
                
                if (source == null || other == null || !sourceValue.Equals(otherValue))
                    return false;
            }

            if (otherEnumerator.MoveNext()) {
                // counts differ
                return false;
            }
            
            return true;
        }

        public static bool CollectionEquals<TValue>(this IDictionary<string, TValue> source, IDictionary<string, TValue> other) {
            if (source == null && other == null)
                return true;
            
            if (source == null || other == null || source.Count != other.Count)
                return false;

            var comparingSource = _comparingSource ??= new List<object>();
            var comparingOther = _comparingOther ??= new List<object>();

            // Circular references are equal when both sides refer back to the same level.
            int sourceIndex = IndexOfReference(comparingSource, source);
            int otherIndex = IndexOfReference(comparingOther, other);
            if (sourceIndex >= 0 || otherIndex >= 0)
                return sourceIndex == otherIndex;

            comparingSource.Add(source);
            comparingOther.Add(other);
            try {
                return EntriesEqual(source, other);
            } finally {
                comparingSource.RemoveAt(comparingSource.Count - 1);
                comparingOther.RemoveAt(comparingOther.Count - 1);
            }
        }

        private static bool EntriesEqual<TValue>(IDictionary<string, TValue> source, IDictionary<string, TValue> other) {
            foreach (var key in source.Keys) {
                var sourceValue = source[key];

                if (!other.TryGetValue(key, out var otherValue)) {
                    return false;
                }

                if (sourceValue == null && otherValue == null)
                    continue;
                
                if (source == null || other == null || !sourceValue.Equals(otherValue))
                    return false;
            }
            
            return true;
        }
        
        
        public static bool CollectionEquals<TValue>(this ISet<TValue> source, ISet<TValue> other) {
            if (source == null && other == null)
                return true;
            
            if (source == null || other == null || source.Count != other.Count)
                return false;

            return source.SetEquals(other);
        }

        /// <summary>
        /// The hashcode is calculated based on hash of each item regardless of order.
        /// </summary>
        public static int GetCollectionHashCode<T>(this IEnumerable<T> source) {
            string assemblyQualifiedName = typeof(T).AssemblyQualifiedName;
            int hashCode = assemblyQualifiedName == null ? 0 : assemblyQualifiedName.GetHashCode();
            
            var itemHashes = new List<int>();
            foreach (var item in source) {
                if (item == null)
                    continue;

                itemHashes.Add(item.GetHashCode());
            }

            // Sort the hashes
            itemHashes.Sort();
            foreach (int itemHash in itemHashes) {
                unchecked {
                    hashCode = (hashCode * 397) ^ itemHash;
                }
            }

            return hashCode;
        }

        /// <summary>
        /// The hashcode is calculated based on hash of each item regardless of order.
        /// </summary>
        public static int GetCollectionHashCode<TValue>(this IDictionary<string, TValue> source, ISet<string> exclusions = null) {
            var hashing = _hashing ??= new List<object>();
            if (!TryStartHashing(hashing, source))
                return 0;

            int circularReferences = _circularReferences;
            try {
                int hashCode = GetEntriesHashCode(source, exclusions);
                if (TryRestartWithSortedKeys(hashing))
                    hashCode = GetEntriesHashCode(source, exclusions);

                // Hashes are combined with XOR, so the fields of a model that contains itself would cancel out and
                // events with different messages would look the same. Only hashes with a circular reference may change here.
                return circularReferences == _circularReferences ? hashCode : Scramble(hashCode);
            } finally {
                hashing.RemoveAt(hashing.Count - 1);
            }
        }

        private static int GetEntriesHashCode<TValue>(IDictionary<string, TValue> source, ISet<string> exclusions) {
            string assemblyQualifiedName = typeof(TValue).AssemblyQualifiedName;
            int hashCode = assemblyQualifiedName == null ? 0 : assemblyQualifiedName.GetHashCode();

            var keyValuePairHashes = new List<int>(source.Keys.Count);

            foreach (string key in _sortKeys ? source.Keys.OrderBy(k => k, StringComparer.Ordinal) : (IEnumerable<string>)source.Keys) {
                if (exclusions != null && exclusions.Contains(key))
                    continue;

                var item = source[key];
                unchecked {
                    var kvpHash = key.GetHashCode();
                    kvpHash = (kvpHash * 397) ^ (item == null ? 0 : item.GetHashCode());
                    keyValuePairHashes.Add(kvpHash);
                }
            }

            keyValuePairHashes.Sort();
            foreach (int kvpHash in keyValuePairHashes) {
                unchecked {
                    hashCode = (hashCode * 397) ^ kvpHash;
                }
            }

            return hashCode;
        }

        /// <summary>
        /// Hashes the inner error of <paramref name="source" />, which may refer back to it.
        /// </summary>
        internal static int GetInnerHashCode(object source, object inner) {
            if (inner is null)
                return 0;

            var hashing = _hashing ??= new List<object>();
            if (!TryStartHashing(hashing, source))
                return 0;

            int circularReferences = _circularReferences;
            try {
                int hashCode = inner.GetHashCode();
                if (TryRestartWithSortedKeys(hashing))
                    hashCode = inner.GetHashCode();

                return circularReferences == _circularReferences ? hashCode : Scramble(hashCode);
            } finally {
                hashing.RemoveAt(hashing.Count - 1);
            }
        }

        /// <summary>
        /// Compares the inner errors of <paramref name="source" /> and <paramref name="other" />, which may refer back to them.
        /// </summary>
        internal static bool InnerEquals(object source, object sourceInner, object other, object otherInner) {
            if (ReferenceEquals(sourceInner, otherInner))
                return true;

            if (sourceInner is null || otherInner is null)
                return false;

            var comparingSource = _comparingSource ??= new List<object>();
            var comparingOther = _comparingOther ??= new List<object>();
            int sourceIndex = IndexOfReference(comparingSource, source);
            int otherIndex = IndexOfReference(comparingOther, other);
            if (sourceIndex >= 0 || otherIndex >= 0)
                return sourceIndex == otherIndex;

            comparingSource.Add(source);
            comparingOther.Add(other);
            try {
                return sourceInner.Equals(otherInner);
            } finally {
                comparingSource.RemoveAt(comparingSource.Count - 1);
                comparingOther.RemoveAt(comparingOther.Count - 1);
            }
        }

        private static bool IsOverLimit() => _circularReferences > 0 && _hashed > MAX_HASHED_WITH_CIRCULAR_REFERENCE;

        private static bool TryStartHashing(List<object> hashing, object item) {
            if (hashing.Count is 0) {
                _circularReferences = 0;
                _hashed = 0;
                _sortKeys = false;
            }

            _hashed++;
            if (IsOverLimit() || IndexOfReference(hashing, item) >= 0) {
                _circularReferences++;
                return false;
            }

            hashing.Add(item);
            return true;
        }

        /// <summary>
        /// The limit skips whatever is reached last, so the outermost item has to be hashed again in an order that doesn't depend on
        /// when keys were added. Otherwise equal events could get different hashes.
        /// </summary>
        private static bool TryRestartWithSortedKeys(List<object> hashing) {
            if (hashing.Count > 1 || !IsOverLimit())
                return false;

            // The circular references still count, so the limit applies from the start and the hash is scrambled.
            _hashed = 0;
            _sortKeys = true;
            return true;
        }

        private static int Scramble(int hashCode) {
            unchecked {
                uint hash = (uint)hashCode;
                hash = (hash ^ (hash >> 16)) * 0x85ebca6b;
                hash = (hash ^ (hash >> 13)) * 0xc2b2ae35;
                return (int)(hash ^ (hash >> 16));
            }
        }

        private static int IndexOfReference(List<object> items, object item) {
            for (int index = 0; index < items.Count; index++) {
                if (ReferenceEquals(items[index], item))
                    return index;
            }

            return -1;
        }
    }
}
