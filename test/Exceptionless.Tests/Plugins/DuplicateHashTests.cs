using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Exceptionless.Tests.Plugins {
    public class DuplicateHashTests {
        [Fact]
        public void GetCollectionHashCode_WithAnyItemOrder_MatchesOriginalSortedFold() {
            // Arrange
            int?[] values = { null, 3, -42, 3, int.MaxValue, int.MinValue };

            // Act & Assert
            for (int count = 0; count <= values.Length; count++) {
                var items = values.Take(count).ToList();
                int expected = OriginalHash<int?>(items.Where(i => i.HasValue).Select(i => i.GetHashCode()));
                Assert.Equal(expected, items.GetCollectionHashCode());
                Assert.Equal(expected, items.AsEnumerable().Reverse().GetCollectionHashCode());
            }
        }

        [Fact]
        public void GetCollectionHashCode_WithExclusionsNullsAndMutations_MatchesOriginalSortedFold() {
            // Arrange
            var excluded = new HashSet<string> { "skip" };
            var data = new Dictionary<string, string> { ["skip"] = "ignored" };

            // Act & Assert
            Assert.Equal(OriginalHash<string>(new int[0]), data.GetCollectionHashCode(excluded));
            foreach (string key in new[] { "a", "b", "c", "a", "d", "e" }) {
                data[key] = key == "a" && data.ContainsKey(key) ? "changed" : null;
                var hashes = data.Where(p => p.Key != "skip")
                    .Select(p => unchecked(p.Key.GetHashCode() * 397 ^ (p.Value?.GetHashCode() ?? 0)));
                Assert.Equal(OriginalHash<string>(hashes), data.GetCollectionHashCode(excluded));
            }
        }

        private static int OriginalHash<T>(IEnumerable<int> hashes) {
            int seed = typeof(T).AssemblyQualifiedName.GetHashCode();
            return hashes.OrderBy(h => h).Aggregate(seed, (hash, item) => unchecked(hash * 397 ^ item));
        }
    }
}
