using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
#if NET10_0
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
#endif
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Extensions;
using Exceptionless.Plugins;
using Exceptionless.Plugins.Default;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Serializer;
using Exceptionless.Utility;
using Xunit;

namespace Exceptionless.Tests.Plugins {
    public class ErrorPluginTests : PluginTestBase {
        public ErrorPluginTests(ITestOutputHelper output) : base(output) { }

#if NET10_0
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ToErrorModel_DuplicateAssembliesInLoadContexts_MapsFramesAndAllowsUnload(bool loadSameFile) {
            // Arrange
            var directory = Directory.CreateTempSubdirectory();

            try {
                // Rebuild at the same paths after unloading. Each generation has new file versions.
                for (int generation = 1; generation <= 2; generation++) {
                    WeakReference outerContext = null;
                    WeakReference innerContext = null;
                    Event capturedEvent;

                    try {
                        // Act
                        capturedEvent = VerifyModuleMappings(
                            directory.FullName, loadSameFile, generation, out outerContext, out innerContext);
                    }
                    finally {
                        for (int i = 0; i < 10 && (outerContext?.IsAlive is true || innerContext?.IsAlive is true); i++) {
                            GC.Collect();
                            GC.WaitForPendingFinalizers();
                        }
                    }

                    // Assert
                    Assert.False(outerContext.IsAlive);
                    Assert.False(innerContext.IsAlive);

                    GC.KeepAlive(capturedEvent);
                }
            }
            finally {
                directory.Delete(recursive: true);
            }
        }
#else
        [Fact]
        public void ToErrorModel_DuplicateAssembliesInAppDomain_MapsTargetMethodsToTheirModules() {
            // Arrange
            var serializer = new DefaultJsonSerializer();

            // Act
            string json = CaptureInAppDomain();
            var error = serializer.Deserialize<Event>(json).GetError(serializer);

            // Assert
            Assert.Equal(FixtureModuleId(error), error.TargetMethod.ModuleId);
            Assert.Equal(FixtureModuleId(error.Inner), error.Inner.TargetMethod.ModuleId);
        }
#endif

        [Fact]
        public void Read_ReusesTheWholeScanAndDropsFilesThatDisappear() {
            var sdk = typeof(ExceptionlessClient).Assembly;
            var tests = typeof(ErrorPluginTests).Assembly;

            var empty = new ModuleMetadataReader();
            var first = new ModuleMetadataReader(capacity: 1);
            var sdkMetadata = first.Read(sdk, sdk.Location, null, empty);
            var testsMetadata = first.Read(tests, tests.Location, null, empty);

            var next = new ModuleMetadataReader();
            var retained = next.Read(tests, tests.Location, null, first);

            var restored = new ModuleMetadataReader();

            Assert.NotNull(sdkMetadata);
            Assert.NotNull(testsMetadata);

            Assert.Same(testsMetadata, retained);
            Assert.Same(retained, restored.Read(tests, tests.Location, null, next));
            Assert.NotSame(sdkMetadata, restored.Read(sdk, sdk.Location, null, next));
        }

        [Fact]
        public void Read_ConcurrentScansKeepVersionsOfTheSamePathIsolated() {
            // Arrange
            string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.dll");
            var original = CreateVersionedAssembly("Synthetic.Cache", "1.0.0.0");
            var replacement = CreateVersionedAssembly("Synthetic.Cache", "2.0.0.0");

            var previous = new ModuleMetadataReader();
            var cached = previous.Read(original, path, null, new ModuleMetadataReader());

            // Act and assert
            Parallel.For(0, 32, i => {
                var scan = new ModuleMetadataReader();
                bool useOriginal = i % 2 == 0;
                var loaded = useOriginal ? original : replacement;

                var metadata = scan.Read(loaded, path, null, previous);

                Assert.Equal(useOriginal ? "1.0.0.0" : "2.0.0.0", metadata.CreateModule(isEntry: false).Version);
                Assert.Same(metadata, scan.Read(loaded, path, null, previous));
                Assert.Same(cached, scan.Read(original, path, null, previous));
            });
        }

        [Fact]
        public void Read_SystemFilterChangesWorkInBothDirections() {
            var assembly = typeof(Enumerable).Assembly;
            var unfiltered = new ModuleMetadataReader(includeSystem: true);
            var filtered = new ModuleMetadataReader();

            Assert.NotNull(unfiltered.Read(assembly, assembly.Location, null, new ModuleMetadataReader()));
            Assert.Null(filtered.Read(assembly, assembly.Location, null, unfiltered));

            var next = new ModuleMetadataReader();
            Assert.Null(next.Read(assembly, assembly.Location, null, filtered));

            var all = new ModuleMetadataReader(includeSystem: true);
            Assert.NotNull(all.Read(assembly, assembly.Location, null, next));
        }

        [Fact]
        public void ToModuleInfo_DuplicateVersionAttributes_UsesFirstOfEachKind() {
            // Arrange
            var assembly = CreateVersionedAssembly($"Synthetic.Version{Guid.NewGuid():N}", "1.2.3.4",
                VersionAttribute<AssemblyInformationalVersionAttribute>("preview"),
                VersionAttribute<AssemblyInformationalVersionAttribute>("release"),
                VersionAttribute<AssemblyFileVersionAttribute>("9.9.9.9"));

            var firstInfo = assembly.GetCustomAttributes<AssemblyInformationalVersionAttribute>().First();
            var firstFile = assembly.GetCustomAttributes<AssemblyFileVersionAttribute>().First();

            // Act
            var module = assembly.ToModuleInfo();

            // Assert
            Assert.Equal(firstInfo.InformationalVersion, module.Version);
            Assert.Equal(firstFile.Version, module.Data["FileVersion"]);
        }

        [Fact]
        public void GetLoadedModules_DynamicAndLocationlessAssemblies_HonorsFiltersAndSkipsUnreadableMetadata() {
            // Arrange
            var name = new AssemblyName($"Synthetic.Dynamic{Guid.NewGuid():N}") { Version = new Version(2, 3, 4, 5) };
            var dynamicAssembly = CreateDynamicAssembly(name);
            var dynamicModule = dynamicAssembly.DefineDynamicModule(name.Name);

            string memoryName = $"Synthetic.InMemory{Guid.NewGuid():N}";
            var memoryAssembly = LoadInMemory(memoryName);

            var log = new Logging.NullExceptionlessLog();
            string linqAssembly = typeof(Enumerable).Assembly.GetName().Name;

            var generated = typeof(System.CodeDom.Compiler.GeneratedCodeAttribute).GetConstructor(new[] { typeof(string), typeof(string) });
            var fileVersion = typeof(AssemblyFileVersionAttribute).GetConstructor(new[] { typeof(string) });

            // Act
            var regular = ToErrorModelExtensions.GetLoadedModules(log);
            var system = ToErrorModelExtensions.GetLoadedModules(log, includeSystem: true);
            var all = ToErrorModelExtensions.GetLoadedModules(log, includeDynamic: true);

            dynamicAssembly.SetCustomAttribute(new CustomAttributeBuilder(generated, new object[] { "Synthetic", "1" }));
            var afterGenerated = ToErrorModelExtensions.GetLoadedModules(log, includeDynamic: true);

            dynamicAssembly.SetCustomAttribute(fileVersion, new byte[] { 0, 0 });
            var unreadable = dynamicModule.ToModuleInfo();
            var remaining = ToErrorModelExtensions.GetLoadedModules(log, includeSystem: true, includeDynamic: true);

            // Assert
            Assert.Empty(memoryAssembly.Location);
            Assert.DoesNotContain(regular, m => String.Equals(m.Name, name.Name) || String.Equals(m.Name, memoryName));

            Assert.Contains(system, m => String.Equals(m.Name, typeof(object).Assembly.GetName().Name));
            Assert.Contains(system, m => String.Equals(m.Name, linqAssembly));

            Assert.DoesNotContain(all, m => String.Equals(m.Name, linqAssembly));
            Assert.Contains(all, m => String.Equals(m.Name, name.Name) && String.Equals(m.Version, "2.3.4.5"));
            Assert.Contains(all, m => String.Equals(m.Name, memoryName) && String.Equals(m.Version, "1.2.3.4"));

            Assert.DoesNotContain(afterGenerated, m => String.Equals(m.Name, name.Name));

            Assert.Null(unreadable);
            Assert.DoesNotContain(remaining, m => String.Equals(m.Name, name.Name));
            Assert.Contains(remaining, m => String.Equals(m.Name, memoryName) && String.Equals(m.Version, "1.2.3.4"));
        }

        [Fact]
        public void WillPreserveLineBreaks() {
            const string message = "Test\r\nLine\r\n\tBreaks";

            var errorPlugins = new List<IEventPlugin> {
                new ErrorPlugin(),
                new SimpleErrorPlugin()
            };

            var client = CreateClient();
            foreach (var plugin in errorPlugins) {
                var context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(new NotSupportedException(message));
                plugin.Run(context);
                Assert.False(context.Cancel);

                Assert.Equal(Event.KnownTypes.Error, context.Event.Type);
                var error = context.Event.GetError();
                if (error != null)
                    Assert.Equal(message, error.Message);
                else
                    Assert.Equal(message, context.Event.GetSimpleError().Message);
            }
        }


        [Fact]
        public void WillPreserveEventType() {
            const string message = "Testing";

            var errorPlugins = new List<IEventPlugin> {
                new ErrorPlugin(),
                new SimpleErrorPlugin()
            };

            var client = CreateClient();
            foreach (var plugin in errorPlugins) {
                var context = new EventPluginContext(client, new Event { Type = Event.KnownTypes.Log });
                context.ContextData.SetException(new NotSupportedException(message));
                plugin.Run(context);
                Assert.False(context.Cancel);

                Assert.Equal(Event.KnownTypes.Log, context.Event.Type);
                var error = context.Event.GetError();
                if (error != null)
                    Assert.Equal(message, error.Message);
                else
                    Assert.Equal(message, context.Event.GetSimpleError().Message);
            }
        }

        [Fact(Skip = "There is a bug in the .NET Framework where non thrown exceptions with non custom stack traces cannot be computed #116")]
        public void CanHandleExceptionWithOverriddenStackTrace() {
            var client = CreateClient();
            var plugin = new ErrorPlugin();

            var context = new EventPluginContext(client, new Event());
            context.ContextData.SetException(GetExceptionWithOverriddenStackTrace());
            plugin.Run(context);
            Assert.False(context.Cancel);

            var error = context.Event.GetError();
            Assert.True(error.StackTrace.Count > 0);

            context.ContextData.SetException(new ExceptionWithOverriddenStackTrace("test"));
            plugin.Run(context);
            Assert.False(context.Cancel);

            error = context.Event.GetError();
            Assert.True(error.StackTrace.Count > 0);
        }

        [Fact]
        public void DiscardDuplicates() {
            var errorPlugins = new List<IEventPlugin> {
                new ErrorPlugin(),
                new SimpleErrorPlugin()
            };

            foreach (var plugin in errorPlugins) {
                var exception = new Exception("Nested", new MyApplicationException("Test") {
                    IgnoredProperty = "Test",
                    RandomValue = "Test"
                });

                var client = CreateClient();
                var context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(exception);
                plugin.Run(context);
                Assert.False(context.Cancel);

                var error = context.Event.GetError() as IData ?? context.Event.GetSimpleError();
                Assert.NotNull(error);

                context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(exception);
                plugin.Run(context);
                Assert.True(context.Cancel);

                error = context.Event.GetError() as IData ?? context.Event.GetSimpleError();
                Assert.Null(error);
            }
        }

        public static IEnumerable<object[]> DifferentExceptionDataDictionaryTypes {
            get {
                return new[] {
                    new object[] { null, false, 0 },
                    new object[] { new Dictionary<object, object> { { (object)1, (object)1 } }, true, 1 },
                    new object[] { new Dictionary<PriorityAttribute, PriorityAttribute>() { { new PriorityAttribute(1), new PriorityAttribute(1) } }, false, 1 },
                    new object[] { new Dictionary<int, int> { { 1, 1 } }, false, 1 },
                    new object[] { new Dictionary<bool, bool> { { false, false } }, false, 1 },
                    new object[] { new Dictionary<Guid, Guid> { { Guid.Empty, Guid.Empty } }, false, 1 },
                    new object[] { new Dictionary<IData, IData> { { new SimpleError(), new SimpleError() } }, false, 1 },
                    new object[] { new Dictionary<TestEnum, TestEnum> { { TestEnum.None, TestEnum.None } }, false, 1 },
                    new object[] { new Dictionary<TestStruct, TestStruct> { { new TestStruct(), new TestStruct() } }, false, 1 },
                    new object[] { new Dictionary<string, string> { { "test", "string" } }, true, 1 },
                    new object[] { new Dictionary<string, object> { { "test", "object" } }, true, 1 },
                    new object[] { new Dictionary<string, PriorityAttribute> { { "test", new PriorityAttribute(1) } }, true, 1 },
                    new object[] { new Dictionary<string, Guid> { { "test", Guid.Empty } }, true, 1 },
                    new object[] { new Dictionary<string, IData> { { "test", new SimpleError() } }, true, 1 },
                    new object[] { new Dictionary<string, TestEnum> { { "test", TestEnum.None } }, true, 1 },
                    new object[] { new Dictionary<string, TestStruct> { { "test", new TestStruct() } }, true, 1 },
                    new object[] { new Dictionary<string, int> { { "test", 1 } }, true, 1 },
                    new object[] { new Dictionary<string, bool> { { "test", false } }, true, 1 }
                };
            }
        }

        [Theory]
        [MemberData(nameof(DifferentExceptionDataDictionaryTypes))]
        public void CanProcessDifferentExceptionDataDictionaryTypes(IDictionary data, bool canMarkAsProcessed, int processedDataItemCount) {
            var errorPlugins = new List<IEventPlugin> {
                new ErrorPlugin(),
                new SimpleErrorPlugin()
            };

            foreach (var plugin in errorPlugins) {
                if (data != null && data.Contains("@exceptionless"))
                    data.Remove("@exceptionless");

                var exception = new MyApplicationException("Test") { SetsDataProperty = data };
                var client = CreateClient();
                client.Configuration.AddDataExclusions("SetsDataProperty");
                var context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(exception);
                plugin.Run(context);
                Assert.False(context.Cancel);

                Assert.Equal(canMarkAsProcessed, exception.Data != null && exception.Data.Contains("@exceptionless"));

                var error = context.Event.GetError() as IData ?? context.Event.GetSimpleError();
                Assert.NotNull(error);
                Assert.Equal(processedDataItemCount, error.Data.Count);
            }
        }

        [Fact]
        public void CopyExceptionDataToRootErrorData() {
            var errorPlugins = new List<IEventPlugin> {
                new ErrorPlugin(),
                new SimpleErrorPlugin()
            };

            foreach (var plugin in errorPlugins) {
                var exception = new MyApplicationException("Test") {
                    RandomValue = "Test",
                    SetsDataProperty = new Dictionary<object, string> {
                        { 1, 1.GetType().Name },
                        { "test", "test".GetType().Name },
                        { Guid.NewGuid(), typeof(Guid).Name },
                        { false, typeof(bool).Name }
                    }
                };

                var client = CreateClient();
                var context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(exception);
                plugin.Run(context);
                Assert.False(context.Cancel);

                var error = context.Event.GetError() as IData ?? context.Event.GetSimpleError();
                Assert.NotNull(error);
                Assert.Equal(5, error.Data.Count);
            }
        }

        [Fact]
        public void CopyExceptionData() {
            var errorPlugins = new List<IEventPlugin> {
                new ErrorPlugin(),
                new SimpleErrorPlugin()
            };

            foreach (var plugin in errorPlugins) {
                var exception = new Exception("Test") {
                    Data = { { "Test", "Test" } }
                };

                var client = CreateClient();
                var context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(exception);
                plugin.Run(context);
                Assert.False(context.Cancel);

                var error = context.Event.GetError() as IData ?? context.Event.GetSimpleError();
                Assert.NotNull(error);
                Assert.Single(error.Data);
                Assert.Equal("Test", error.Data.GetString("Test"));
            }
        }

        [Fact]
        public void IgnoredProperties() {
            var exception = new MyApplicationException("Test") {
                IgnoredProperty = "Test",
                RandomValue = "Test"
            };

            var errorPlugins = new List<IEventPlugin> {
                new ErrorPlugin(),
                new SimpleErrorPlugin()
            };

            foreach (var plugin in errorPlugins) {
                var client = CreateClient();
                var context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(exception);

                plugin.Run(context);
                var error = context.Event.GetError() as IData ?? context.Event.GetSimpleError();
                Assert.NotNull(error);
                Assert.True(error.Data.ContainsKey(Error.KnownDataKeys.ExtraProperties));
                string json = error.Data[Error.KnownDataKeys.ExtraProperties] as string;
                Assert.Equal("{\"IgnoredProperty\":\"Test\",\"RandomValue\":\"Test\"}", json);

                client.Configuration.AddDataExclusions("Ignore*");
                context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(exception);

                plugin.Run(context);
                error = context.Event.GetError() as IData ?? context.Event.GetSimpleError();
                Assert.NotNull(error);
                Assert.True(error.Data.ContainsKey(Error.KnownDataKeys.ExtraProperties));
                json = error.Data[Error.KnownDataKeys.ExtraProperties] as string;
                Assert.Equal("{\"RandomValue\":\"Test\"}", json);
            }
        }

        [Fact]
        public void WillUnwrapExceptionTypeName() {
            const string type = "Exceptionless.Tests.Plugins.PluginTestBase+GenericException<Exceptionless.Tests.Plugins.PluginTestBase+ErrorCategory>";

            var errorPlugins = new List<IEventPlugin> {
                new ErrorPlugin(),
                new SimpleErrorPlugin()
            };

            var client = CreateClient();
            foreach (var plugin in errorPlugins) {
                var context = new EventPluginContext(client, new Event());
                var exception = new GenericException<ErrorCategory>(ErrorCategory.FirstErrorBucket);
                var nestedException = new GenericException<ErrorCategory>(ErrorCategory.SecondErrorBucket, exception);
                context.ContextData.SetException(nestedException);
                plugin.Run(context);
                Assert.False(context.Cancel);
                Assert.Equal(Event.KnownTypes.Error, context.Event.Type);
                var error = context.Event.GetError();
                if (error != null)
                    Assert.Equal(type, error.Type);
                else
                    Assert.Equal(type, context.Event.GetSimpleError().Type);
            }
        }

        [Fact]
        public void VerifyExceptionHResultIsMappedToErrorCode() {
            var plugin = new ErrorPlugin();
            var client = CreateClient();
            var context = new EventPluginContext(client, new Event());
            var exception = new OutOfMemoryException("Test");
            context.ContextData.SetException(exception);

            plugin.Run(context);

            Assert.False(context.Cancel);
            Assert.Equal(Event.KnownTypes.Error, context.Event.Type);

            var error = context.Event.GetError();
            Assert.NotNull(error);

            // <see href="https://docs.microsoft.com/en-us/windows/win32/seccrypto/common-hresult-values"/>
            Assert.Equal(unchecked((int)0x8007000E).ToString(), error.Code);
        }

        #region Module test helpers

        private const string FixtureAssemblyName = "Exceptionless.ModuleIdRegressionFixture";
        private const string ModuleFixtureType = "ModuleIdFixture";
        private const string ModuleFixtureMethod = "Throw";

#if NET10_0
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Event VerifyModuleMappings(string directory, bool loadSameFile, int generation,
            out WeakReference outerReference, out WeakReference innerReference) {
            var outerContext = new AssemblyLoadContext("Outer module fixture", isCollectible: true);
            var innerContext = new AssemblyLoadContext("Inner module fixture", isCollectible: true);

            outerReference = new WeakReference(outerContext, trackResurrection: true);
            innerReference = new WeakReference(innerContext, trackResurrection: true);

            try {
                string outerVersion = $"{generation}.0.1.0";
                string innerVersion = loadSameFile ? outerVersion : $"{generation}.0.2.0";

                string outerPath = Path.Combine(directory, "outer.dll");
                string innerPath = loadSameFile ? outerPath : Path.Combine(directory, "inner.dll");

                WriteThrowingAssembly(outerPath, FixtureAssemblyName, outerVersion);

                if (!loadSameFile)
                    WriteThrowingAssembly(innerPath, FixtureAssemblyName, innerVersion);

                var outer = outerContext.LoadFromAssemblyPath(outerPath);
                var inner = innerContext.LoadFromAssemblyPath(innerPath);

                return VerifyCapturedModules(outer, inner, outerVersion, innerVersion);
            }
            finally {
                innerContext.Unload();
                outerContext.Unload();
            }
        }
#else
        private static string CaptureInAppDomain() {
            var fixtureType = typeof(ModuleDomainFixture);
            var setup = new AppDomainSetup {
                ApplicationBase = Path.GetDirectoryName(fixtureType.Assembly.Location),
                ConfigurationFile = AppDomain.CurrentDomain.SetupInformation.ConfigurationFile
            };

            var directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

            try {
                var domain = AppDomain.CreateDomain("Module ID fixture", null, setup);

                try {
                    var fixture = (ModuleDomainFixture)domain.CreateInstanceAndUnwrap(
                        fixtureType.Assembly.FullName, fixtureType.FullName);

                    return fixture.Capture(directory.FullName);
                }
                finally {
                    AppDomain.Unload(domain);
                }
            }
            finally {
                directory.Delete(recursive: true);
            }
        }

        public sealed class ModuleDomainFixture : MarshalByRefObject {
            public string Capture(string directory) {
                const string outerVersion = "1.0.1.0";
                const string innerVersion = "1.0.2.0";

                string outerPath = Path.Combine(directory, "outer.dll");
                string innerPath = Path.Combine(directory, "inner.dll");

                WriteThrowingAssembly(outerPath, FixtureAssemblyName, outerVersion);
                WriteThrowingAssembly(innerPath, FixtureAssemblyName, innerVersion);

                var outer = Assembly.LoadFile(outerPath);
                var inner = Assembly.LoadFile(innerPath);
                var captured = VerifyCapturedModules(outer, inner, outerVersion, innerVersion);

                return new DefaultJsonSerializer().Serialize(captured);
            }
        }
#endif

        private static Event VerifyCapturedModules(Assembly outerAssembly, Assembly innerAssembly,
            string outerVersion, string innerVersion) {
            // Arrange
            var throwOuter = GetThrower(outerAssembly);
            var throwInner = GetThrower(innerAssembly);

            using var client = new ExceptionlessClient(c => {
                c.IncludeModules = true;
                c.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
            });

            var serializer = client.Configuration.Resolver.GetJsonSerializer();
            var events = new Event[4];

            // Act
            Parallel.For(0, events.Length, i => {
                var inner = Record.Exception(() => throwInner(null));
                var outer = Record.Exception(() => throwOuter(inner));

                var context = new EventPluginContext(client, new Event());
                context.ContextData.SetException(outer);
                new ErrorPlugin().Run(context);

                foreach (var module in context.Event.GetError().Modules.Where(m => String.Equals(m.Name, FixtureAssemblyName)))
                    module.Data["Version"] = $"capture {i}";

                events[i] = context.Event;
            });

            var errors = events
                .Select(e => serializer.Deserialize<Event>(serializer.Serialize(e)).GetError(serializer))
                .ToArray();

            var nextInner = Record.Exception(() => throwInner(null));
            var nextOuter = Record.Exception(() => throwOuter(nextInner));
            var nextError = nextOuter.ToErrorModel(client);

            var filtered = Record.Exception(() => Enumerable.Empty<int>().First()).ToErrorModel(client);
            var simple = nextOuter.ToSimpleErrorModel(client);

            client.Configuration.IncludeModules = false;
            var withoutModules = nextOuter.ToErrorModel(client);

            // Assert
            Assert.Equal(outerAssembly.FullName, innerAssembly.FullName);
            Assert.NotSame(outerAssembly, innerAssembly);

            for (int i = 0; i < errors.Length; i++) {
                var error = errors[i];
                Assert.Equal(Enumerable.Range(1, error.Modules.Count), error.Modules.Select(m => m.ModuleId));

                var modules = error.Modules.Where(m => String.Equals(m.Name, FixtureAssemblyName)).ToList();
                Assert.Equal(2, modules.Count);

                int outerId = FixtureModuleId(error);
                int innerId = FixtureModuleId(error.Inner);
                Assert.NotEqual(outerId, innerId);

                var outerModule = Assert.Single(modules, m => m.ModuleId == outerId);
                var innerModule = Assert.Single(modules, m => m.ModuleId == innerId);

                Assert.Equal(outerVersion, outerModule.Version);
                Assert.Equal(innerVersion, innerModule.Version);

                Assert.Equal(File.GetCreationTimeUtc(outerAssembly.Location), outerModule.CreatedDate);
                Assert.Equal(File.GetLastWriteTimeUtc(outerAssembly.Location), outerModule.ModifiedDate);
                Assert.Equal($"capture {i}", outerModule.Data["Version"]);
            }

            int nextId = FixtureModuleId(nextError);
            var nextModule = Assert.Single(nextError.Modules, m => m.ModuleId == nextId);
            Assert.Equal("1.0.0.0", nextModule.Data["Version"]);

            var frameworkFrames = filtered.StackTrace.Where(f => String.Equals(f.DeclaringNamespace, typeof(Enumerable).Namespace)).ToList();
            Assert.NotEmpty(frameworkFrames);
            Assert.All(frameworkFrames, frame => Assert.Equal(-1, frame.ModuleId));

            var simpleIds = simple.Modules
                .Where(m => String.Equals(m.Name, FixtureAssemblyName))
                .Select(m => m.ModuleId);

            Assert.Equal(2, simpleIds.Distinct().Count());

            Assert.Empty(withoutModules.Modules);
            Assert.Equal(-1, FixtureModuleId(withoutModules.Inner));

            return events[0];
        }

        private static int FixtureModuleId(InnerError error) {
            return Assert.Single(error.StackTrace, f => String.Equals(f.DeclaringType, ModuleFixtureType)).ModuleId;
        }

        private static Action<Exception> GetThrower(Assembly assembly) {
            var method = assembly.GetType(ModuleFixtureType, throwOnError: true).GetMethod(ModuleFixtureMethod);

            return (Action<Exception>)method.CreateDelegate(typeof(Action<Exception>));
        }

        /// <summary>
        /// Emits a real throwing method so the runtime supplies both the stack frame and TargetSite.
        /// </summary>
        private static void WriteThrowingAssembly(string path, string name, string fileVersion) {
            var identity = new AssemblyName(name) { Version = new Version(1, 0, 0, 0) };
#if NET10_0
            var assembly = new PersistedAssemblyBuilder(identity, typeof(object).Assembly);
            var module = assembly.DefineDynamicModule(name);
#else
            var assembly = AppDomain.CurrentDomain.DefineDynamicAssembly(identity, AssemblyBuilderAccess.Save, Path.GetDirectoryName(path));
            var module = assembly.DefineDynamicModule(name, Path.GetFileName(path));
#endif

            assembly.SetCustomAttribute(VersionAttribute<AssemblyFileVersionAttribute>(fileVersion));

            var type = module.DefineType(ModuleFixtureType, TypeAttributes.Public);
            var method = type.DefineMethod(ModuleFixtureMethod, MethodAttributes.Public | MethodAttributes.Static,
                typeof(void), new[] { typeof(Exception) });
            method.SetImplementationFlags(MethodImplAttributes.NoInlining);

            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldstr, "Synthetic module exception");
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Newobj, typeof(InvalidOperationException).GetConstructor(new[] { typeof(string), typeof(Exception) }));
            il.Emit(OpCodes.Throw);

            type.CreateType();

#if NET10_0
            assembly.Save(path);
#else
            assembly.Save(Path.GetFileName(path));
#endif
        }

        private static CustomAttributeBuilder VersionAttribute<T>(string value) where T : Attribute {
            return new CustomAttributeBuilder(typeof(T).GetConstructor(new[] { typeof(string) }), new object[] { value });
        }

        private static Assembly LoadInMemory(string name) {
            string path = Path.Combine(Path.GetTempPath(), $"{name}.dll");

            try {
                WriteThrowingAssembly(path, name, "1.2.3.4");
                return Assembly.Load(File.ReadAllBytes(path));
            }
            finally {
                File.Delete(path);
            }
        }

        private static AssemblyBuilder CreateDynamicAssembly(AssemblyName name) {
#if NET10_0
            return AssemblyBuilder.DefineDynamicAssembly(name, AssemblyBuilderAccess.RunAndCollect);
#else
            return AppDomain.CurrentDomain.DefineDynamicAssembly(name, AssemblyBuilderAccess.RunAndCollect);
#endif
        }

        private static Assembly CreateVersionedAssembly(string name, string fileVersion, params CustomAttributeBuilder[] extraVersions) {
            var identity = new AssemblyName(name) { Version = new Version(1, 0, 0, 0) };
            var assembly = CreateDynamicAssembly(identity);
            assembly.DefineDynamicModule(name);

            assembly.SetCustomAttribute(VersionAttribute<AssemblyFileVersionAttribute>(fileVersion));

            foreach (var attribute in extraVersions)
                assembly.SetCustomAttribute(attribute);

            return assembly;
        }

        #endregion
    }
}
