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
        public void SaveObject_ExistingPath_MovesObjectToEndOfEvictionOrder() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");
            storage.SaveObject("1.json", "1-updated");

            // Act
            storage.SaveObject("3.json", "3");

            // Assert
            Assert.Equal(2, storage.Count);
            Assert.Equal("1-updated", storage.GetObject<string>("1.json"));
            Assert.False(storage.Exists("2.json"));
            Assert.True(storage.Exists("3.json"));
        }

        [Fact]
        public void SaveObject_MaxObjectsLowered_EvictsOneObjectPerSave() {
            // Arrange
            var storage = new InMemoryObjectStorage(4);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");
            storage.SaveObject("3.json", "3");
            storage.SaveObject("4.json", "4");
            storage.MaxObjects = 2;

            // Act
            storage.SaveObject("5.json", "5");

            // Assert
            Assert.Equal(4, storage.Count);
            Assert.False(storage.Exists("1.json"));
            Assert.True(storage.Exists("2.json"));
            Assert.True(storage.Exists("5.json"));
        }

        [Fact]
        public void SaveObject_OldestObjectWasDeleted_EvictsOldestRemainingObject() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");
            storage.DeleteObject("1.json");
            storage.SaveObject("3.json", "3");

            // Act
            storage.SaveObject("4.json", "4");

            // Assert
            Assert.Equal(2, storage.Count);
            Assert.False(storage.Exists("2.json"));
            Assert.True(storage.Exists("3.json"));
            Assert.True(storage.Exists("4.json"));
        }

        [Fact]
        public void RenameObject_OldestObject_KeepsEvictionOrder() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");
            storage.RenameObject("1.json", "1.json.x");

            // Act
            storage.SaveObject("3.json", "3");

            // Assert
            Assert.Equal(2, storage.Count);
            Assert.False(storage.Exists("1.json.x"));
            Assert.True(storage.Exists("2.json"));
            Assert.True(storage.Exists("3.json"));
        }

        [Fact]
        public void RenameObject_NewestObject_KeepsEvictionOrder() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");
            storage.RenameObject("2.json", "2.json.x");

            // Act
            storage.SaveObject("3.json", "3");

            // Assert
            Assert.Equal(2, storage.Count);
            Assert.False(storage.Exists("1.json"));
            Assert.Equal("2", storage.GetObject<string>("2.json.x"));
            Assert.True(storage.Exists("3.json"));
        }

        [Fact]
        public void RenameObject_ExistingTargetPath_ReplacesTarget() {
            // Arrange
            var storage = new InMemoryObjectStorage(3);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");

            // Act
            bool renamed = storage.RenameObject("2.json", "1.json");

            // Assert
            Assert.True(renamed);
            Assert.Equal(1, storage.Count);
            Assert.False(storage.Exists("2.json"));
            Assert.Equal("2", storage.GetObject<string>("1.json"));
        }

        [Fact]
        public void SaveObject_ObjectWasRenamedOverOldestObject_EvictsOldestRemainingObject() {
            // Arrange
            var storage = new InMemoryObjectStorage(3);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");
            storage.SaveObject("3.json", "3");
            storage.RenameObject("3.json", "1.json");
            storage.SaveObject("4.json", "4");

            // Act
            storage.SaveObject("5.json", "5");

            // Assert
            Assert.Equal(3, storage.Count);
            Assert.False(storage.Exists("2.json"));
            Assert.Equal("3", storage.GetObject<string>("1.json"));
            Assert.True(storage.Exists("4.json"));
            Assert.True(storage.Exists("5.json"));
        }

        [Theory]
        [InlineData("1.json")]
        [InlineData("1.JSON")]
        public void RenameObject_SamePath_KeepsObject(string newPath) {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");

            // Act
            bool renamed = storage.RenameObject("1.json", newPath);

            // Assert
            Assert.True(renamed);
            Assert.Equal(1, storage.Count);
            Assert.Equal("1", storage.GetObject<string>(newPath));
            Assert.Equal(newPath, Assert.Single(storage.GetObjectList()).Path);
        }

        [Fact]
        public void RenameObject_MissingPath_ReturnsFalse() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");

            // Act
            bool renamed = storage.RenameObject("missing.json", "1.json");

            // Assert
            Assert.False(renamed);
            Assert.Equal("1", storage.GetObject<string>("1.json"));
        }

        [Theory]
        [InlineData("1.json", true, 0)]
        [InlineData("missing.json", false, 1)]
        public void DeleteObject_ExistingOrMissingPath_ReturnsWhetherObjectWasDeleted(string path, bool expectedResult, int expectedCount) {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");

            // Act
            bool deleted = storage.DeleteObject(path);

            // Assert
            Assert.Equal(expectedResult, deleted);
            Assert.Equal(expectedCount, storage.Count);
        }

        [Fact]
        public void GetObjectInfo_RenamedObject_ReturnsInfoForNewPathOnly() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            var created = storage.GetObjectInfo("1.json").Created;
            storage.RenameObject("1.json", "2.json");

            // Act
            var oldInfo = storage.GetObjectInfo("1.json");
            var newInfo = storage.GetObjectInfo("2.json");

            // Assert
            Assert.Null(oldInfo);
            Assert.Equal("2.json", newInfo.Path);
            Assert.Equal(created, newInfo.Created);
        }

        [Fact]
        public void SaveObject_AfterDispose_RespectsMaxObjects() {
            // Arrange
            var storage = new InMemoryObjectStorage(2);
            storage.SaveObject("1.json", "1");
            storage.SaveObject("2.json", "2");
            storage.Dispose();
            storage.SaveObject("3.json", "3");
            storage.SaveObject("4.json", "4");

            // Act
            storage.SaveObject("5.json", "5");

            // Assert
            Assert.Equal(2, storage.Count);
            Assert.False(storage.Exists("3.json"));
            Assert.True(storage.Exists("4.json"));
            Assert.True(storage.Exists("5.json"));
        }
    }
}
