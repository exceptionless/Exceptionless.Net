using System;
using System.IO;
using Exceptionless.Dependency;
using Exceptionless.Extensions;
using Exceptionless.Logging;
using Exceptionless.Models;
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
                bool saved = false;
                if (replaceExisting)
                    saved = storage.SaveObject(relative, new object());
                else
                    storage.Enqueue("q-test", new Event { Message = "incomplete" });

                // Assert
                Assert.False(saved);
                if (replaceExisting) {
                    Assert.Equal("previous", File.ReadAllText(path));
                    Assert.Single(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
                } else {
                    Assert.Empty(storage.GetQueueFiles("q-test"));
                    Assert.Empty(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
                }
            } finally {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public void SaveObject_WhenSerializationSucceeds_PreservesExistingFileMetadata() {
            // Arrange
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                string path = Path.Combine(folder, "event.0.json");
                File.WriteAllText(path, "previous");
#if !NET45
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
#endif
                var resolver = new DefaultDependencyResolver();
                resolver.Register<IExceptionlessLog, NullExceptionlessLog>();
                resolver.Register<IStorageSerializer, DefaultJsonSerializer>();
                using var storage = new FolderObjectStorage(resolver, folder);

                // Act
                bool saved = storage.SaveObject("event.0.json", new[] { 1, 2, 3 });

                // Assert
                Assert.True(saved);
                Assert.Equal(new[] { 1, 2, 3 }, storage.GetObject<int[]>("event.0.json"));
#if !NET45
                if (!OperatingSystem.IsWindows()) {
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
                    string link = Path.Combine(folder, "event-link.json");
                    File.CreateSymbolicLink(link, path);
                    Assert.True(storage.SaveObject("event-link.json", new[] { 4, 5 }));
                    Assert.NotNull(new FileInfo(link).LinkTarget);
                    Assert.Equal(new[] { 4, 5 }, storage.GetObject<int[]>("event.0.json"));
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
                    File.Delete(link);
                }
#endif
                Assert.Single(Directory.GetFiles(folder));
            } finally {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public void Enqueue_WhenSerializationSucceeds_PublishesOneCompleteQueueFile() {
            // Arrange
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try {
                var resolver = new DefaultDependencyResolver();
                resolver.Register<IExceptionlessLog, NullExceptionlessLog>();
                using var storage = new FolderObjectStorage(resolver, folder);
                int queuedDuringSerialization = -1;
                string[] filesDuringSerialization = null;
                resolver.Register<IStorageSerializer>(new ObservingSerializer(_ => {
                    queuedDuringSerialization = storage.GetQueueFiles("q-test").Count;
                    filesDuringSerialization = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
                }));

                // Act
                storage.Enqueue("q-test", new Event { Message = "ready" });

                // Assert
                Assert.Equal(0, queuedDuringSerialization);
                Assert.EndsWith(".tmp", Assert.Single(filesDuringSerialization));
                var published = Assert.Single(storage.GetQueueFiles("q-test"));
                Assert.Equal("ready", storage.GetObject<Event>(published.Path).Message);
                Assert.Single(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));
            } finally {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public void Enqueue_WhenPendingFileCannotBeMoved_StillQueuesEvent() {
            // Arrange
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            FileStream scanner = null;
            try {
                var resolver = new DefaultDependencyResolver();
                resolver.Register<IExceptionlessLog, NullExceptionlessLog>();
                using var storage = new FolderObjectStorage(resolver, folder);
                bool isFirstWrite = true;
                resolver.Register<IStorageSerializer>(new ObservingSerializer(output => {
                    if (!isFirstWrite)
                        return;

                    isFirstWrite = false;
                    output.Dispose();
                    string pendingPath = Assert.Single(Directory.GetFiles(folder, "*", SearchOption.AllDirectories));

                    // On Windows, a virus scanner that does not share delete access blocks the move. Other platforms ignore that, so remove the file.
                    if (Path.DirectorySeparatorChar == '\\')
                        scanner = new FileStream(pendingPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    else
                        File.Delete(pendingPath);
                }));

                // Act
                storage.Enqueue("q-test", new Event { Message = "ready" });

                // Assert
                var published = Assert.Single(storage.GetQueueFiles("q-test"));
                Assert.Equal("ready", storage.GetObject<Event>(published.Path).Message);
            } finally {
                scanner?.Dispose();
                Directory.Delete(folder, recursive: true);
            }
        }

        private sealed class ObservingSerializer : IStorageSerializer {
            private readonly DefaultJsonSerializer _serializer = new DefaultJsonSerializer();
            private readonly Action<Stream> _onSerialized;

            public ObservingSerializer(Action<Stream> onSerialized) {
                _onSerialized = onSerialized;
            }

            public void Serialize<T>(T data, Stream output) {
                _serializer.Serialize(data, output);
                _onSerialized(output);
            }

            public T Deserialize<T>(Stream input) => _serializer.Deserialize<T>(input);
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
