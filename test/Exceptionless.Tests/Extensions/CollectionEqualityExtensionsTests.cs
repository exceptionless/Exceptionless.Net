using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Exceptionless.Json.Linq;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Xunit;

namespace Exceptionless.Tests.Extensions {
    public class CollectionEqualityExtensionsTests {
        [Fact]
        public void GetHashCode_EqualHeaders_ReturnsSameHash() {
            // Arrange
            var first = CreateRequestInfo("text/html", "application/json");
            var second = CreateRequestInfo("text/html", "application/json");

            // Act
            int firstHash = first.GetHashCode();
            int secondHash = second.GetHashCode();

            // Assert
            Assert.Equal(firstHash, secondHash);
        }

        [Fact]
        public void Equals_EqualHeaders_ReturnsTrue() {
            // Arrange
            var first = CreateRequestInfo("text/html", "application/json");
            var second = CreateRequestInfo("text/html", "application/json");

            // Act
            bool areEqual = first.Equals(second);

            // Assert
            Assert.True(areEqual);
        }

        // Each case pairs two equal requests with one that differs, so it fails when nothing is grouped and when everything is.
        [Theory]
        [InlineData(new[] { "text/html" }, new[] { "application/json" })]
        [InlineData(new[] { "text/html", "application/json" }, new[] { "application/json", "text/html" })]
        [InlineData(new[] { "text/html" }, new[] { "text/html", "application/json" })]
        [InlineData(new[] { "text/html" }, new[] { "text/html", null })]
        [InlineData(new[] { "text/html" }, new string[0])]
        [InlineData(new[] { "text/html" }, null)]
        public void GetHashCode_DifferentHeaderValues_OnlyGroupsEqualValues(string[] values, string[]? otherValues) {
            // Arrange
            var requests = new[] { CreateRequestInfo(values), CreateRequestInfo(values.ToArray()), CreateRequestInfo(otherValues) };

            // Act
            int distinctHashes = requests.Select(r => r.GetHashCode()).Distinct().Count();
            int distinctRequests = requests.Distinct().Count();

            // Assert
            Assert.Equal(2, distinctHashes);
            Assert.Equal(2, distinctRequests);
        }

        [Fact]
        public void GetHashCode_DifferentPostDataStrings_OnlyGroupsEqualValues() {
            // Arrange
            var requests = new[] { "{\"id\":1}", "{\"id\":1}", "{\"id\":2}" }.Select(body => new RequestInfo { HttpMethod = "POST", PostData = body }).ToArray();

            // Act
            int distinctHashes = requests.Select(r => r.GetHashCode()).Distinct().Count();
            int distinctRequests = requests.Distinct().Count();

            // Assert
            Assert.Equal(2, distinctHashes);
            Assert.Equal(2, distinctRequests);
        }

        [Fact]
        public void GetHashCode_DifferentPostDataForms_OnlyGroupsEqualValues() {
            // Arrange
            var requests = new[] { "1", "1", "2" }.Select(id => new RequestInfo { HttpMethod = "POST", PostData = new Dictionary<string, string> { { "id", id } } }).ToArray();

            // Act
            int distinctHashes = requests.Select(r => r.GetHashCode()).Distinct().Count();
            int distinctRequests = requests.Distinct().Count();

            // Assert
            Assert.Equal(2, distinctHashes);
            Assert.Equal(2, distinctRequests);
        }

        [Theory]
        [InlineData("array")]
        [InlineData("nested array")]
        [InlineData("list")]
        [InlineData("dictionary")]
        [InlineData("hashtable")]
        public void GetHashCode_DataWithCollection_OnlyGroupsEqualValues(string kind) {
            // Arrange
            var requests = new[] { "x", "x", "y" }.Select(v => CreateRequestInfoWithData(CreateCollection(kind, v))).ToArray();

            // Act
            int distinctHashes = requests.Select(r => r.GetHashCode()).Distinct().Count();
            int distinctRequests = requests.Distinct().Count();

            // Assert
            Assert.Equal(2, distinctHashes);
            Assert.Equal(2, distinctRequests);
        }

        [Fact]
        public void GetHashCode_DictionaryDataInDifferentOrder_ReturnsSameHash() {
            // Arrange
            var first = CreateRequestInfoWithData(new Dictionary<string, int> { { "a", 1 }, { "b", 2 } });
            var second = CreateRequestInfoWithData(new Dictionary<string, int> { { "b", 2 }, { "a", 1 } });

            // Act
            int firstHash = first.GetHashCode();
            int secondHash = second.GetHashCode();

            // Assert
            Assert.Equal(firstHash, secondHash);
            Assert.True(first.Equals(second));
        }

        [Fact]
        public void GetHashCode_JsonObjectsWithDifferentPropertyNames_OnlyGroupsEqualValues() {
            // Arrange
            var a = JObject.Parse("{ \"a\": 1 }");
            var b = JObject.Parse("{ \"b\": 1 }");
            var requests = new[] { a, a, b }.Select(o => CreateRequestInfoWithData(new object[] { o })).ToArray();

            // Act
            int distinctHashes = requests.Select(r => r.GetHashCode()).Distinct().Count();
            int distinctRequests = requests.Distinct().Count();

            // Assert
            Assert.Equal(2, distinctHashes);
            Assert.Equal(2, distinctRequests);
        }

        [Theory]
        [InlineData("array")]
        [InlineData("nested array")]
        [InlineData("list")]
        [InlineData("dictionary")]
        [InlineData("hashtable")]
        public void GetHashCode_ModelInsideItsOwnCollection_DoesNotOverflow(string kind) {
            // Arrange
            var first = new RequestInfo();
            first.Data["loop"] = CreateCollection(kind, first);
            var second = new RequestInfo();
            second.Data["loop"] = CreateCollection(kind, second);

            // Act
            int firstHash = first.GetHashCode();
            bool areEqual = first.Equals(second);

            // Assert
            Assert.Equal(firstHash, first.GetHashCode());
            Assert.False(areEqual);
        }

        [Fact]
        public void GetHashCode_SelfReferencingList_DoesNotOverflow() {
            // Arrange
            var list = new List<object>();
            list.Add(list);
            var first = CreateRequestInfoWithData(new object[] { list });
            var second = CreateRequestInfoWithData(new object[] { list });

            // Act
            int firstHash = first.GetHashCode();
            int secondHash = second.GetHashCode();

            // Assert
            Assert.Equal(firstHash, secondHash);
        }

        [Fact]
        public void GetHashCode_MultidimensionalArraysWithDifferentShapes_OnlyGroupsEqualValues() {
            // Arrange
            var row = new[,] { { 1, 2 } };
            var column = new[,] { { 1 }, { 2 } };
            var requests = new[] { row, row, column }.Select(CreateRequestInfoWithData).ToArray();

            // Act
            int distinctHashes = requests.Select(r => r.GetHashCode()).Distinct().Count();
            int distinctRequests = requests.Distinct().Count();

            // Assert
            Assert.Equal(2, distinctHashes);
            Assert.Equal(2, distinctRequests);
        }

        [Theory]
        [InlineData(1000, 1)]
        [InlineData(1001, 2)]
        public void GetHashCode_CollectionSize_OnlyGroupsUpToItemLimit(int count, int expectedDistinct) {
            // Arrange
            var requests = new[] { new byte[count], new byte[count] }.Select(CreateRequestInfoWithData).ToArray();

            // Act
            int distinctHashes = requests.Select(r => r.GetHashCode()).Distinct().Count();
            int distinctRequests = requests.Distinct().Count();

            // Assert
            Assert.Equal(expectedDistinct, distinctHashes);
            Assert.Equal(expectedDistinct, distinctRequests);
        }

        // Counting nested items also stops a list that refers to itself many times from being walked over and over.
        [Theory]
        [InlineData(24, 1)]
        [InlineData(25, 2)]
        public void GetHashCode_NestedCollectionSize_OnlyGroupsUpToItemLimit(int count, int expectedDistinct) {
            // Arrange
            var requests = Enumerable.Range(0, 2).Select(_ => CreateRequestInfoWithData(Enumerable.Repeat(new int[40], count).ToList())).ToArray();

            // Act
            int distinctHashes = requests.Select(r => r.GetHashCode()).Distinct().Count();
            int distinctRequests = requests.Distinct().Count();

            // Assert
            Assert.Equal(expectedDistinct, distinctHashes);
            Assert.Equal(expectedDistinct, distinctRequests);
        }

        [Fact]
        public void Equals_DictionaryKeysWithDifferentCase_MatchesHashCode() {
            // Arrange
            var first = CreateRequestInfoWithData(new DataDictionary { { "ID", 1 } });
            var second = CreateRequestInfoWithData(new DataDictionary { { "id", 1 } });

            // Act
            bool areEqual = first.Equals(second);

            // Assert
            Assert.Equal(first.GetHashCode() == second.GetHashCode(), areEqual);
        }

        private static object CreateCollection<T>(string kind, T value) {
            return kind switch {
                "array" => new object[] { 1, value },
                "nested array" => new[] { new T[0], new[] { value } },
                "list" => new List<T> { value },
                "dictionary" => new Dictionary<string, object> { { "a", 1 }, { "b", new[] { value } } },
                "hashtable" => new Hashtable { { value, 1 } },
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
        }

        private static RequestInfo CreateRequestInfo(params string[]? acceptValues) {
            return new RequestInfo {
                HttpMethod = "GET",
                Path = "/test",
                Headers = new Dictionary<string, string[]> { { "Accept", acceptValues } }
            };
        }

        private static RequestInfo CreateRequestInfoWithData(object value) {
            var request = new RequestInfo { HttpMethod = "GET", Path = "/test" };
            request.Data["value"] = value;
            return request;
        }
    }
}
