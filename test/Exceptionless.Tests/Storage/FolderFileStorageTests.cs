using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Exceptionless.Dependency;
using Exceptionless.Logging;
using Exceptionless.Serializer;
using Exceptionless.Storage;

namespace Exceptionless.Tests.Storage {
    public class FolderFileStorageTests : FileStorageTestsBase {
        private const string DATA_DIRECTORY_QUEUE_FOLDER = @"|DataDirectory|\Queue";

        public FolderFileStorageTests(ITestOutputHelper output) : base(output) { }

        protected override IObjectStorage GetStorage() {
            var resolver = new DefaultDependencyResolver();
            resolver.Register<IJsonSerializer, DefaultJsonSerializer>();
            resolver.Register<IStorageSerializer, DefaultJsonSerializer>();
            resolver.Register<IExceptionlessLog, NullExceptionlessLog>();

            return new FolderObjectStorage(resolver, "temp");
        }

        protected override void SetModified(IObjectStorage storage, string path, DateTime modified) {
            File.SetLastWriteTime(Path.Combine(((FolderObjectStorage)storage).Folder, path), modified);
        }

        [Fact]
        public async Task ProcessAsync_WhenPassStartsDuringStaleLockLookup_SendsOldEventsOnce() {
            // Arrange
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try {
                var resolver = new DefaultDependencyResolver();
                resolver.Register<IStorageSerializer, DefaultJsonSerializer>();
                resolver.Register<IExceptionlessLog, NullExceptionlessLog>();
                var storage = new LockLookupFolderObjectStorage(resolver, folder);
                var client = new SlowSubmissionClient();
                using var queue = CreateQueue(storage, client);
                EnqueueOldEvents(storage, queue, 8);

                Task slowPass = null;
                storage.BeforeLockLookup = () => slowPass = queue.ProcessAsync();

                // Act
                var pass = queue.ProcessAsync();
                client.CompleteFirstRequest();
                await Task.WhenAll(pass, slowPass);

                // Assert
                Assert.Equal(Enumerable.Range(0, 8).Select(i => i.ToString()), client.SentMessages.OrderBy(m => m));
                Assert.Empty(storage.GetObjectList());
            } finally {
                Directory.Delete(folder, recursive: true);
            }
        }

        [Fact]
        public async Task ProcessAsync_WhenPassLocksExpireDuringStaleLockLookup_SendsEventsOnce() {
            // Arrange
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            try {
                var resolver = new DefaultDependencyResolver();
                resolver.Register<IStorageSerializer, DefaultJsonSerializer>();
                resolver.Register<IExceptionlessLog, NullExceptionlessLog>();
                var storage = new LockLookupFolderObjectStorage(resolver, folder);
                var client = new SlowSubmissionClient();
                using var queue = CreateQueue(storage, client);
                EnqueueOldEvents(storage, queue, 8);

                Task slowPass = null;
                storage.BeforeLockLookup = () => {
                    slowPass = queue.ProcessAsync();
                    SetLockTime(storage, DateTimeOffset.UtcNow.AddHours(-2));
                };

                // Act
                var pass = queue.ProcessAsync();
                client.CompleteFirstRequest();
                await Task.WhenAll(pass, slowPass);

                // Assert
                Assert.Equal(Enumerable.Range(0, 8).Select(i => i.ToString()), client.SentMessages.OrderBy(m => m));
            } finally {
                Directory.Delete(folder, recursive: true);
            }
        }

        private class LockLookupFolderObjectStorage : FolderObjectStorage, IObjectStorage {
            private Action _beforeLockLookup;

            public LockLookupFolderObjectStorage(IDependencyResolver resolver, string folder) : base(resolver, folder) { }

            public Action BeforeLockLookup { set { _beforeLockLookup = value; } }

            IEnumerable<ObjectInfo> IObjectStorage.GetObjectList(string searchPattern, int? limit, DateTime? maxCreatedDate) {
                if (searchPattern != null && searchPattern.Contains(".x"))
                    Interlocked.Exchange(ref _beforeLockLookup, null)?.Invoke();

                return GetObjectList(searchPattern, limit, maxCreatedDate);
            }
        }

        [Fact]
        public void CanUseDataDirectory() {
            var resolver = new DefaultDependencyResolver();
            resolver.Register<IJsonSerializer, DefaultJsonSerializer>();
           
            var storage = new FolderObjectStorage(resolver, DATA_DIRECTORY_QUEUE_FOLDER);
            Assert.NotNull(storage.Folder);
            Assert.NotEqual(DATA_DIRECTORY_QUEUE_FOLDER, storage.Folder);
            Assert.True(storage.Folder.EndsWith("Queue" + Path.DirectorySeparatorChar) || storage.Folder.EndsWith("Queue" + Path.AltDirectorySeparatorChar), storage.Folder);
        }


        [Fact]
        public void Get_Save_Object_Multiple_Test() {

            var storage = GetStorage();
            var list = new List<int>() { 1, 2, 3 };
            var path = "test.json";

            //
            storage.SaveObject(path, list);
            var list2 = storage.GetObject<List<int>>(path);
            Assert.Equal(list,list2);


            //Save after adding items to the list 
            list.Add(4);
            storage.SaveObject(path, list);
            list2 = storage.GetObject<List<int>>(path);
            Assert.Equal(list, list2);

            //Save the list after remove items 
            list.Remove(4);
            storage.SaveObject(path, list);
            list2 = storage.GetObject<List<int>>(path);
            Assert.Equal(list, list2);


        }
    }
}
