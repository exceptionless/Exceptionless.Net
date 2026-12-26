using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Exceptionless.Models;

namespace Exceptionless {
    internal static class CollectionEqualityExtensions {
        // Collections nested deeper than this fall back to their own Equals/GetHashCode, which keeps self-referencing collections from overflowing the stack.
        private const int MAX_NESTED_DEPTH = 5;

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

                if (!ValueEquals(sourceEnumerator.Current, otherEnumerator.Current))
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

                if (!ValueEquals(sourceValue, otherValue))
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

                itemHashes.Add(GetValueHashCode(item));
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
            string assemblyQualifiedName = typeof(TValue).AssemblyQualifiedName;
            int hashCode = assemblyQualifiedName == null ? 0 : assemblyQualifiedName.GetHashCode();

            var keyValuePairHashes = new List<int>(source.Keys.Count);

            foreach (string key in source.Keys) {
                if (exclusions != null && exclusions.Contains(key))
                    continue;

                var item = source[key];
                unchecked {
                    var kvpHash = key.GetHashCode();
                    kvpHash = (kvpHash * 397) ^ GetValueHashCode(item);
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
        /// Compares arrays, lists and dictionaries by content and everything else with <see cref="object.Equals(object)" />.
        /// </summary>
        internal static bool ValueEquals(object source, object other, int depth = 0) {
            if (ReferenceEquals(source, other))
                return true;

            if (source == null || other == null || IsNestedModel(source, depth))
                return false;

            if (depth < MAX_NESTED_DEPTH) {
                if (source is IDictionary sourceDictionary && other is IDictionary otherDictionary) {
                    if (sourceDictionary.Count != otherDictionary.Count)
                        return false;

                    foreach (DictionaryEntry entry in sourceDictionary) {
                        if (!otherDictionary.Contains(entry.Key) || !ValueEquals(entry.Value, otherDictionary[entry.Key], depth + 1))
                            return false;
                    }

                    return true;
                }

                if (IsList(source) && IsList(other)) {
                    var sourceList = (IList)source;
                    var otherList = (IList)other;
                    if (sourceList.Count != otherList.Count)
                        return false;

                    var otherEnumerator = otherList.GetEnumerator();
                    foreach (object item in sourceList) {
                        if (!otherEnumerator.MoveNext() || !ValueEquals(item, otherEnumerator.Current, depth + 1))
                            return false;
                    }

                    return true;
                }
            }

            return source.Equals(other);
        }

        /// <summary>
        /// Hashes arrays and lists by content in order, dictionaries by content regardless of order and everything else with <see cref="object.GetHashCode" />.
        /// </summary>
        internal static int GetValueHashCode(object value, int depth = 0) {
            if (value == null)
                return 0;

            if (IsNestedModel(value, depth))
                return RuntimeHelpers.GetHashCode(value);

            if (depth < MAX_NESTED_DEPTH) {
                unchecked {
                    if (value is IDictionary dictionary) {
                        var entryHashes = new List<int>(dictionary.Count);
                        foreach (DictionaryEntry entry in dictionary)
                            entryHashes.Add((GetValueHashCode(entry.Key, depth + 1) * 397) ^ GetValueHashCode(entry.Value, depth + 1));

                        entryHashes.Sort();
                        int hashCode = 23;
                        foreach (int entryHash in entryHashes)
                            hashCode = (hashCode * 397) ^ entryHash;

                        return hashCode;
                    }

                    if (IsList(value)) {
                        int hashCode = 17;
                        foreach (object item in (IList)value)
                            hashCode = (hashCode * 397) ^ GetValueHashCode(item, depth + 1);

                        return hashCode;
                    }
                }
            }

            return value.GetHashCode();
        }

        // Models hash and compare their own collections, which starts again at depth 0. An event in one of its own collections
        // would never end, so models inside a nested collection are only equal to themselves.
        private static bool IsNestedModel(object value, int depth) => depth > 0 && value is IData;

        // Lists that describe their own schema can't be identified by their items alone. For example, enumerating a
        // Json.NET JObject loses the property names, so { "a": 1 } and { "b": 1 } would look the same.
        private static bool IsList(object value) => value is IList && !(value is ITypedList);
    }
}
