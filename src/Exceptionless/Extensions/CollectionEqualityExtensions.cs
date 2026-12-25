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

        // The seed depends only on the element type, even when the collection is empty.
        private static class HashSeed<T> {
            internal static readonly int Value = typeof(T).AssemblyQualifiedName?.GetHashCode() ?? 0;
        }

        // Avoid allocating a list for zero, one or two hashes. Larger collections
        // still sort signed hashes before combining them so existing event hashes are stable.
        private struct SortedHashes {
            private int _count;
            private int _first;
            private int _second;
            private List<int> _items;

            public void Add(int hash, int capacity) {
                if (_count == 0)
                    _first = hash;
                else if (_count == 1)
                    _second = hash;
                else {
                    _items ??= new List<int>(System.Math.Max(4, capacity)) { _first, _second };
                    _items.Add(hash);
                }

                _count++;
            }

            public int Combine(int seed) {
                if (_count == 0)
                    return seed;
                if (_count == 1)
                    return Append(seed, _first);
                if (_count == 2)
                    return _first <= _second ? Append(Append(seed, _first), _second) : Append(Append(seed, _second), _first);

                _items.Sort();
                foreach (int hash in _items)
                    seed = Append(seed, hash);
                return seed;
            }
        }

        private static int Append(int hash, int value) => unchecked((hash * 397) ^ value);

        /// <summary>
        /// The hashcode is calculated based on hash of each item regardless of order.
        /// </summary>
        public static int GetCollectionHashCode<T>(this IEnumerable<T> source) {
            int seed = HashSeed<T>.Value;
            int count = (source as ICollection<T>)?.Count ?? -1;
            if (count == 0)
                return seed;

            var hashes = new SortedHashes();
            foreach (var item in source) {
                if (item != null)
                    hashes.Add(item.GetHashCode(), count);
            }

            return hashes.Combine(seed);
        }

        /// <summary>
        /// The hashcode is calculated based on hash of each item regardless of order.
        /// </summary>
        public static int GetCollectionHashCode<TValue>(this IDictionary<string, TValue> source, ISet<string> exclusions = null) {
            int seed = HashSeed<TValue>.Value;
            int count = source.Count;
            if (count == 0)
                return seed;

            var hashes = new SortedHashes();
            foreach (var pair in source) {
                if (exclusions == null || !exclusions.Contains(pair.Key))
                    hashes.Add(Append(pair.Key.GetHashCode(), pair.Value == null ? 0 : pair.Value.GetHashCode()), count);
            }

            return hashes.Combine(seed);
        }
    }
}
