using System.Collections.Generic;

namespace Exceptionless {
    internal static class CollectionEqualityExtensions {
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

        private static class TypeHash<T> {
            public static readonly int Value = typeof(T).AssemblyQualifiedName?.GetHashCode() ?? 0;
        }

        /// <summary>
        /// The hashcode is calculated based on hash of each item regardless of order.
        /// </summary>
        public static int GetCollectionHashCode<T>(this IEnumerable<T> source) {
            int hashCode = TypeHash<T>.Value;

            if (source is ICollection<T> collection) {
                int count = collection.Count;
                if (count == 0)
                    return hashCode;

                if (count == 1) {
                    foreach (var item in collection) {
                        if (item != null) {
                            unchecked {
                                hashCode = (hashCode * 397) ^ item.GetHashCode();
                            }
                        }
                    }

                    return hashCode;
                }

                var hashes = new List<int>(count);
                foreach (var item in collection) {
                    if (item == null)
                        continue;

                    hashes.Add(item.GetHashCode());
                }

                if (hashes.Count > 1)
                    hashes.Sort();

                for (int i = 0; i < hashes.Count; i++) {
                    unchecked {
                        hashCode = (hashCode * 397) ^ hashes[i];
                    }
                }

                return hashCode;
            }

            var itemHashes = new List<int>();
            foreach (var item in source) {
                if (item == null)
                    continue;

                itemHashes.Add(item.GetHashCode());
            }

            // Sort the hashes
            if (itemHashes.Count > 1)
                itemHashes.Sort();

            for (int i = 0; i < itemHashes.Count; i++) {
                unchecked {
                    hashCode = (hashCode * 397) ^ itemHashes[i];
                }
            }

            return hashCode;
        }

        /// <summary>
        /// The hashcode is calculated based on hash of each item regardless of order.
        /// </summary>
        public static int GetCollectionHashCode<TValue>(this IDictionary<string, TValue> source, ISet<string> exclusions = null) {
            int hashCode = TypeHash<TValue>.Value;
            int count = source.Count;
            if (count == 0)
                return hashCode;

            if (count == 1) {
                foreach (var kvp in source) {
                    if (exclusions != null && exclusions.Contains(kvp.Key))
                        return hashCode;

                    unchecked {
                        int kvpHash = kvp.Key.GetHashCode();
                        kvpHash = (kvpHash * 397) ^ (kvp.Value == null ? 0 : kvp.Value.GetHashCode());
                        hashCode = (hashCode * 397) ^ kvpHash;
                    }
                }

                return hashCode;
            }

            var keyValuePairHashes = new List<int>(count);
            foreach (var kvp in source) {
                if (exclusions != null && exclusions.Contains(kvp.Key))
                    continue;

                unchecked {
                    int kvpHash = kvp.Key.GetHashCode();
                    kvpHash = (kvpHash * 397) ^ (kvp.Value == null ? 0 : kvp.Value.GetHashCode());
                    keyValuePairHashes.Add(kvpHash);
                }
            }

            if (keyValuePairHashes.Count > 1)
                keyValuePairHashes.Sort();

            for (int i = 0; i < keyValuePairHashes.Count; i++) {
                unchecked {
                    hashCode = (hashCode * 397) ^ keyValuePairHashes[i];
                }
            }

            return hashCode;
        }
    }
}
