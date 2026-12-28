using Exceptionless.Storage;
using Xunit;

namespace Exceptionless.Tests.Storage {
    public class InMemoryFileStorageTests : FileStorageTestsBase {
        public InMemoryFileStorageTests(ITestOutputHelper output) : base(output) { }

        protected override IObjectStorage GetStorage() {
            return new InMemoryObjectStorage();
        }

        [Fact]
        public void SaveObject_AddObject_WillRespectMaxItems() {
            // Assign
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");

            // Act
            storage.SaveObject("3.json", "3");

            // Assert
            Assert.Equal(storage.MaxObjects, storage.Count);
            Assert.False(storage.Exists("1.json"));
            Assert.True(storage.Exists("2.json"));
            Assert.True(storage.Exists("3.json"));
        }

        [Fact]
        public void SaveObject_OverwriteAndRename_WillPreserveEvictionOrder() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");

            // Act
            // Overwriting 1.json refreshes its age so 2.json becomes oldest
            storage.SaveObject("1.json", "1-updated");
            storage.RenameObject("1.json", "1.json.x");
            storage.SaveObject("3.json", "3");

            // Assert
            Assert.Equal(2, storage.Count);
            Assert.False(storage.Exists("2.json"));
            Assert.True(storage.Exists("1.json.x"));
            Assert.Equal("1-updated", storage.GetObject<string>("1.json.x"));
            Assert.True(storage.Exists("3.json"));
        }

        [Fact]
        public void RenameObject_OldestObject_RemainsOldest() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");

            // Act
            storage.RenameObject("1.json", "1.json.x");

            // Assert
            Assert.Equal("1", storage.GetObject<string>("1.json.x"));

            // Act
            storage.SaveObject("3.json", "3");

            // Assert
            Assert.Equal(2, storage.Count);
            Assert.False(storage.Exists("1.json.x"));
            Assert.True(storage.Exists("2.json"));
            Assert.True(storage.Exists("3.json"));
        }

        [Fact]
        public void GetObjectList_WildcardPatterns_MatchesExpectedKeys() {
            // Arrange
            var storage = new InMemoryObjectStorage(10);
            storage.SaveObject("q/a.0.json", "a");
            storage.SaveObject("q/b.1.json.x", "b");
            storage.SaveObject("q/c[1].0.json", "c");
            storage.SaveObject("other/d.0.json", "d");

            // Act & Assert
            Assert.Equal(2, System.Linq.Enumerable.Count(storage.GetObjectList("q/*.json")));
            Assert.Single(storage.GetObjectList("q/*.x"));
            Assert.Single(storage.GetObjectList("q/c[1].*.json"));
            Assert.Empty(storage.GetObjectList("q/a?0.json"));
            Assert.Empty(storage.GetObjectList("Q/*.json"));
        }
    }
}
