using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Exceptionless.Tests.Plugins {
    public class DuplicateHashTests {
        [Fact]
        public void GetCollectionHashCode_WithAnyItemOrder_MatchesOriginalSortedFold() {
            // Arrange
            int?[] values = { null, 3, -42, 3, int.MaxValue, int.MinValue };
            var collections = Enumerable.Range(0, values.Length + 1).Select(count => values.Take(count).ToList()).ToList();
            var expected = collections.Select(items => OriginalHash<int?>(items.Where(i => i.HasValue).Select(i => i.GetHashCode()))).ToList();

            // Act
            var hashes = collections.Select(items => items.GetCollectionHashCode()).ToList();
            var reversedHashes = collections.Select(items => items.AsEnumerable().Reverse().GetCollectionHashCode()).ToList();

            // Assert
            Assert.Equal(expected, hashes);
            Assert.Equal(expected, reversedHashes);
        }

        [Fact]
        public void GetCollectionHashCode_WithExclusionsNullsAndMutations_MatchesOriginalSortedFold() {
            // Arrange
            var excluded = new HashSet<string> { "skip" };
            var data = new Dictionary<string, string> { ["skip"] = "ignored" };
            var expected = new List<int> { OriginalHash<string>(new int[0]) };

            // Act
            var actual = new List<int> { data.GetCollectionHashCode(excluded) };
            foreach (string key in new[] { "a", "b", "c", "a", "d", "e" }) {
                data[key] = string.Equals(key, "a") && data.ContainsKey(key) ? "changed" : null;
                var hashes = data.Where(p => !string.Equals(p.Key, "skip"))
                    .Select(p => unchecked(p.Key.GetHashCode() * 397 ^ (p.Value?.GetHashCode() ?? 0)));
                expected.Add(OriginalHash<string>(hashes));
                actual.Add(data.GetCollectionHashCode(excluded));
            }

            // Assert
            Assert.Equal(expected, actual);
        }

        private static int OriginalHash<T>(IEnumerable<int> hashes) {
            int seed = typeof(T).AssemblyQualifiedName.GetHashCode();
            return hashes.OrderBy(h => h).Aggregate(seed, (hash, item) => unchecked(hash * 397 ^ item));
        }
    }
}
