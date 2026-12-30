#if NET45
using System;
using System.IO;
using System.IO.IsolatedStorage;
using System.Reflection;
using Exceptionless.Dependency;
using Exceptionless.Serializer;
using Exceptionless.Storage;
using Xunit;

namespace Exceptionless.Tests.Storage {
    public class IsolatedStorageFileStorageTests : FileStorageTestsBase {
        public IsolatedStorageFileStorageTests(ITestOutputHelper output) : base(output) { }

        protected override IObjectStorage GetStorage() {
            var resolver = new DefaultDependencyResolver();
            resolver.Register<IJsonSerializer, DefaultJsonSerializer>();
            resolver.Register<IStorageSerializer, DefaultJsonSerializer>();
            return new IsolatedStorageObjectStorage(resolver);
        }

        protected override void SetModified(IObjectStorage storage, string path, DateTime modified) {
            // The store belongs to the assembly that opens it, so it has to be opened by the storage itself.
            var getStore = typeof(IsolatedStorageObjectStorage).GetMethod("GetIsolatedStorage", BindingFlags.Instance | BindingFlags.NonPublic);
            using var store = (IsolatedStorageFile)getStore.Invoke(storage, null);
            File.SetLastWriteTime(store.GetFullPath(path), modified);
        }
    }
}
#endif
