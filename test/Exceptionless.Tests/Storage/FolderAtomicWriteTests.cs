using System;
using System.IO;
using Exceptionless.Dependency;
using Exceptionless.Logging;
using Exceptionless.Serializer;
using Exceptionless.Storage;
using Xunit;

namespace Exceptionless.Tests.Storage {
    public class FolderAtomicWriteTests {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SaveObject_WhenSerializationFails_DoesNotPublishPartialFile(bool replaceExisting) {
            // Arrange
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                const string relative = "q/event.0.json";
                string path = Path.Combine(folder, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (replaceExisting)
                    File.WriteAllText(path, "previous");
                var resolver = new DefaultDependencyResolver();
                resolver.Register<IExceptionlessLog, NullExceptionlessLog>();
                resolver.Register<IStorageSerializer>(new PrefixThenThrowSerializer());
                using var storage = new FolderObjectStorage(resolver, folder);

                // Act
                bool saved = storage.SaveObject(relative, new object());

                // Assert
                Assert.False(saved);
                if (replaceExisting)
                    Assert.Equal("previous", File.ReadAllText(path));
                else
                    Assert.False(File.Exists(path));
                Assert.Equal(replaceExisting ? 1 : 0, Directory.GetFiles(Path.GetDirectoryName(path)).Length);
            } finally {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public void SaveObject_WhenSerializationSucceeds_ReplacesExistingFile() {
            // Arrange
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                string path = Path.Combine(folder, "event.0.json");
                File.WriteAllText(path, "previous");
                var resolver = new DefaultDependencyResolver();
                resolver.Register<IExceptionlessLog, NullExceptionlessLog>();
                resolver.Register<IStorageSerializer, DefaultJsonSerializer>();
                using var storage = new FolderObjectStorage(resolver, folder);

                // Act
                bool saved = storage.SaveObject("event.0.json", new[] { 1, 2, 3 });

                // Assert
                Assert.True(saved);
                Assert.Equal(new[] { 1, 2, 3 }, storage.GetObject<int[]>("event.0.json"));
                Assert.Single(Directory.GetFiles(folder));
            } finally {
                Directory.Delete(folder, recursive: true);
            }
        }

        private sealed class PrefixThenThrowSerializer : IStorageSerializer {
            public void Serialize<T>(T data, Stream output) {
                output.WriteByte((byte)'{');
                throw new IOException("Injected partial serialization failure.");
            }

            public T Deserialize<T>(Stream input) => throw new NotSupportedException();
        }
    }
}
