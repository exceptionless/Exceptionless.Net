using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
#if NET10_0_OR_GREATER
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
#endif
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Extensions;
using Exceptionless.Logging;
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

#if NET10_0_OR_GREATER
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
                    } finally {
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
            } finally {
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
                bool useOriginal = i % 2 is 0;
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
            Assert.DoesNotContain(regular, m => String.Equals(m.Name, name.Name, StringComparison.Ordinal) || String.Equals(m.Name, memoryName, StringComparison.Ordinal));

            Assert.Contains(system, m => String.Equals(m.Name, typeof(object).Assembly.GetName().Name, StringComparison.Ordinal));
            Assert.Contains(system, m => String.Equals(m.Name, linqAssembly, StringComparison.Ordinal));

            Assert.DoesNotContain(all, m => String.Equals(m.Name, linqAssembly, StringComparison.Ordinal));
            Assert.Contains(all, m => String.Equals(m.Name, name.Name, StringComparison.Ordinal) && String.Equals(m.Version, "2.3.4.5", StringComparison.Ordinal));
            Assert.Contains(all, m => String.Equals(m.Name, memoryName, StringComparison.Ordinal) && String.Equals(m.Version, "1.2.3.4", StringComparison.Ordinal));

            Assert.DoesNotContain(afterGenerated, m => String.Equals(m.Name, name.Name, StringComparison.Ordinal));

            Assert.Null(unreadable);
            Assert.DoesNotContain(remaining, m => String.Equals(m.Name, name.Name, StringComparison.Ordinal));
            Assert.Contains(remaining, m => String.Equals(m.Name, memoryName, StringComparison.Ordinal) && String.Equals(m.Version, "1.2.3.4", StringComparison.Ordinal));
        }

        [Fact]
        public void ToModuleInfo_WhenGetNameThrows_FallsBackToFullNameAndAllowsMissingVersionAndToken() {
            // Arrange
            var assembly = new StubAssembly {
                FullNameValue = "Synthetic.Fallback",
                GetNameException = new SecurityException("Partial trust"),
                IsDynamicValue = true
            };

            // Act
            var module = assembly.ToModuleInfo();

            // Assert
            Assert.Null(((Assembly)null).ToModuleInfo());
            Assert.Null(((System.Reflection.Module)null).ToModuleInfo());
            Assert.NotNull(module);
            Assert.Equal("Synthetic.Fallback", module.Name);
            Assert.Null(module.Version);
            Assert.False(module.Data.ContainsKey("PublicKeyToken"));
            Assert.False(module.Data.ContainsKey("Version"));
        }

        [Fact]
        public void TryGetModuleInfo_WhenLocationThrowsSecurityException_LogsIncludesUncachedAndSkipsTimestampFallback() {
            // Arrange
            var log = new InMemoryExceptionlessLog();
            var assembly = new StubAssembly {
                AssemblyNameValue = new AssemblyName("Synthetic.PartialTrust") { Version = new Version(1, 2, 0, 0) },
                LocationException = new SecurityException("No FileIOPermission")
            };
            var current = new ModuleMetadataReader();
            var previous = new ModuleMetadataReader();

            // Act
            var module = ToErrorModelExtensions.TryGetModuleInfo(assembly, entryAssembly: null, log, includeDynamic: false, current, previous);

            // Assert
            Assert.NotNull(module);
            Assert.Equal("Synthetic.PartialTrust", module.Name);
            Assert.Equal("1.2.0.0", module.Version);
            Assert.Equal(default, module.CreatedDate);
            Assert.Equal(default, module.ModifiedDate);
            Assert.Equal(0, current.FileCount);
            Assert.Equal(1, assembly.LocationAccessCount);

            var entry = Assert.Single(log.GetLogEntries());
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.IsType<SecurityException>(entry.Exception);
        }

        [Fact]
        public void TryGetModuleInfo_WhenLocationThrowsNonSecurityException_RespectsIncludeDynamic() {
            // Arrange
            var skippedLog = new InMemoryExceptionlessLog();
            var includedLog = new InMemoryExceptionlessLog();
            var assembly = new StubAssembly {
                AssemblyNameValue = new AssemblyName("Synthetic.NoLocation") { Version = new Version(3, 0, 0, 0) },
                LocationException = new NotSupportedException("Dynamic location unavailable")
            };
            var skippedReader = new ModuleMetadataReader();
            var includedReader = new ModuleMetadataReader(includeSystem: true);

            // Act
            var skipped = ToErrorModelExtensions.TryGetModuleInfo(assembly, entryAssembly: null, skippedLog, includeDynamic: false, skippedReader, new ModuleMetadataReader());
            var included = ToErrorModelExtensions.TryGetModuleInfo(assembly, entryAssembly: null, includedLog, includeDynamic: true, includedReader, new ModuleMetadataReader());

            // Assert
            Assert.Null(skipped);
            Assert.Equal(0, skippedReader.FileCount);
            Assert.IsType<NotSupportedException>(Assert.Single(skippedLog.GetLogEntries()).Exception);

            Assert.NotNull(included);
            Assert.Equal("Synthetic.NoLocation", included.Name);
            Assert.Equal("3.0.0.0", included.Version);
            Assert.Equal(0, includedReader.FileCount);
            Assert.IsType<NotSupportedException>(Assert.Single(includedLog.GetLogEntries()).Exception);
        }

        [Fact]
        public void Read_WhenManifestModuleVersionIdThrows_BypassesCacheAndReturnsMetadata() {
            // Arrange
            var log = new InMemoryExceptionlessLog();
            var assembly = new StubAssembly {
                AssemblyNameValue = new AssemblyName("Synthetic.RestrictedMvid") { Version = new Version(1, 0, 0, 0) },
                LocationValue = typeof(ErrorPluginTests).Assembly.Location,
                ManifestModuleException = new NotSupportedException("ManifestModule unavailable")
            };
            var reader = new ModuleMetadataReader();

            // Act
            var metadata = reader.Read(assembly, assembly.LocationValue, log, new ModuleMetadataReader());

            // Assert
            Assert.NotNull(metadata);
            Assert.Equal("Synthetic.RestrictedMvid", metadata.CreateModule(isEntry: false).Name);
            Assert.Equal(0, reader.FileCount);
            Assert.Empty(log.GetLogEntries());
        }

        [Fact]
        public void Read_WhenGeneratedCodeCheckThrows_LogsIncludesModuleAndNeverCachesFailure() {
            // Arrange
            var log = new InMemoryExceptionlessLog();
            string path = typeof(ErrorPluginTests).Assembly.Location;
            var versionId = Guid.NewGuid();
            var assembly = new StubAssembly {
                AssemblyNameValue = new AssemblyName("Synthetic.FilterFailure") { Version = new Version(1, 0, 0, 0) },
                LocationValue = path,
                ModuleVersionIdValue = versionId,
                IsDefinedException = new InvalidOperationException("Attribute load failed")
            };

            // Act 1: Filter throws -> log error, still include module, do NOT cache.
            var first = new ModuleMetadataReader();
            var firstMetadata = first.Read(assembly, path, log, new ModuleMetadataReader());

            // Act 2: Filter succeeds as excluded -> returns null and caches exclusion.
            assembly.IsDefinedException = null;
            assembly.IsGeneratedCode = true;
            var second = new ModuleMetadataReader();
            var secondMetadata = second.Read(assembly, path, log, first);

            // Act 3: Warm hit reuses cached exclusion without re-invoking IsDefined.
            assembly.IsDefinedException = new InvalidOperationException("Should not be called on cache hit");
            var third = new ModuleMetadataReader();
            var thirdMetadata = third.Read(assembly, path, log, second);

            // Assert
            Assert.NotNull(firstMetadata);
            Assert.Equal("Synthetic.FilterFailure", firstMetadata.CreateModule(isEntry: false).Name);
            Assert.Equal(0, first.FileCount);
            var loggedError = Assert.Single(log.GetLogEntries());
            Assert.Equal(LogLevel.Error, loggedError.Level);
            Assert.Contains("Synthetic.FilterFailure", loggedError.Message);

            Assert.Null(secondMetadata);
            Assert.Equal(1, second.FileCount);

            Assert.Null(thirdMetadata);
            Assert.Equal(1, third.FileCount);
        }

        [Fact]
        public void ModuleMetadata_WhenFileInfoThrows_FallsBackWithoutThrowing() {
            // Arrange
            var assembly = new StubAssembly {
                AssemblyNameValue = new AssemblyName("Synthetic.InvalidPath") { Version = new Version(1, 0, 0, 0) },
                LocationValue = "invalid\0path.dll"
            };

            // Act
            var module = assembly.ToModuleInfo();

            // Assert
            Assert.NotNull(module);
            Assert.Equal("Synthetic.InvalidPath", module.Name);
            Assert.Equal(default, module.CreatedDate);
            Assert.Equal(default, module.ModifiedDate);
            Assert.True(assembly.LocationAccessCount >= 2);
        }

        [Fact]
        public void CreateModule_CachedMetadata_PreservesPerAssemblyIsEntry() {
            // Arrange
            var assembly = typeof(ErrorPluginTests).Assembly;
            var reader = new ModuleMetadataReader();
            var metadata = reader.Read(assembly, assembly.Location, null, new ModuleMetadataReader());

            // Act
            var entryModule = metadata.CreateModule(isEntry: true);
            var secondaryModule = metadata.CreateModule(isEntry: false);
            entryModule.Data["Custom"] = "entry-only";

            // Assert
            Assert.True(entryModule.IsEntry);
            Assert.False(secondaryModule.IsEntry);
            Assert.False(secondaryModule.Data.ContainsKey("Custom"));
        }

#if NET10_0_OR_GREATER
        [Fact]
        public void ToErrorModel_PrefixCollidingAssemblyNames_MapsExactAssembly() {
            // Arrange
            var directory = Directory.CreateTempSubdirectory();

            try {
                WeakReference contextRef = null;
                Event capturedEvent;

                try {
                    capturedEvent = CapturePrefixCollidingAssemblies(directory.FullName, out contextRef);
                } finally {
                    for (int i = 0; i < 10 && contextRef?.IsAlive is true; i++) {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }
                }

                // Assert
                Assert.False(contextRef.IsAlive);
                var error = capturedEvent.GetError();
                int outerId = FixtureModuleId(error);
                int innerId = FixtureModuleId(error.Inner);
                Assert.NotEqual(outerId, innerId);

                var outerModule = Assert.Single(error.Modules, m => m.ModuleId == outerId);
                var innerModule = Assert.Single(error.Modules, m => m.ModuleId == innerId);
                Assert.Equal("Exceptionless.PrefixFixture", outerModule.Name);
                Assert.Equal("Exceptionless.PrefixFixture.Sub", innerModule.Name);
            } finally {
                directory.Delete(recursive: true);
            }
        }
#endif

        private static class FailingStaticConstructor {
            private static readonly Func<int> _factory = () => throw new InvalidOperationException("real cause");
            private static readonly int _value = _factory();

            public static int GetValue() => _value;
        }

        [Fact]
        public void ToErrorModel_LambdaFailsInStaticConstructor_PreservesInnerStackTrace() {
            // Arrange
            var client = CreateClient();
            var exception = Assert.Throws<TypeInitializationException>(() => FailingStaticConstructor.GetValue());
            var expected = new System.Diagnostics.StackTrace(exception.InnerException, false).GetFrames();

            string stackTrace = exception.StackTrace;

            // Act
            var error = exception.ToErrorModel(client);
            var secondError = exception.ToErrorModel(client);

            // Assert
            Assert.Equal(2, expected.Length);
            Assert.NotEmpty(error.StackTrace);
            Assert.Equal(error.StackTrace.Count, secondError.StackTrace.Count);
            Assert.Equal(stackTrace, exception.StackTrace);
            Assert.Equal("real cause", error.Inner.Message);
            Assert.Equal(expected.Select(f => f.GetMethod().Name), error.Inner.StackTrace.Select(f => f.Name));
        }

        private static class FailingStaticConstructorForSimpleError {
            private static readonly Func<int> _factory = () => throw new InvalidOperationException("real cause");
            private static readonly int _value = _factory();

            public static int GetValue() => _value;
        }

        [Fact]
        public void ToSimpleErrorModel_LambdaFailsInStaticConstructor_PreservesOuterStackTrace() {
            // Arrange
            var client = CreateClient();
            var exception = Assert.Throws<TypeInitializationException>(() => FailingStaticConstructorForSimpleError.GetValue());

            // Act
            var error = exception.ToSimpleErrorModel(client);

            // Assert
            Assert.Contains(nameof(ToSimpleErrorModel_LambdaFailsInStaticConstructor_PreservesOuterStackTrace), error.StackTrace);
            Assert.Contains(nameof(FailingStaticConstructorForSimpleError), error.Inner.StackTrace);
            Assert.Equal(error.StackTrace, exception.StackTrace);
        }

        private static class FailingStaticConstructorForInnerException {
            private static readonly Func<int> _factory = () => throw new InvalidOperationException("real cause");
            private static readonly int _value = _factory();

            public static int GetValue() => _value;
        }

        [Fact]
        public void EnhancedStackTrace_OnlyInnerExceptionOfFailedStaticConstructor_PreservesOuterStackTrace() {
            // Arrange
            var exception = Assert.Throws<TypeInitializationException>(() => FailingStaticConstructorForInnerException.GetValue());
            string stackTrace = exception.StackTrace;

            // Act
            var trace = new System.Diagnostics.EnhancedStackTrace(exception.InnerException);

            // Assert
            Assert.Equal(2, trace.FrameCount);
            Assert.EndsWith($"{nameof(FailingStaticConstructorForInnerException)}._factory()", trace.GetFrame(0).ToString());
            Assert.Equal(stackTrace, exception.StackTrace);
        }

        private static class StaticConstructorWaitingForReport {
            // Only a type with a static field shows the problem, because reading that field is what waited.
            public static readonly object Field = new();

            static StaticConstructorWaitingForReport() {
                var thread = new Thread(() => {
                    try {
                        throw new InvalidOperationException("background");
                    } catch (InvalidOperationException ex) {
                        StaticConstructorReport.Trace = new System.Diagnostics.EnhancedStackTrace(ex);
                    }
                }) { IsBackground = true };

                thread.Start();
                StaticConstructorReport.IsFinished = thread.Join(TimeSpan.FromSeconds(30));
            }

            public static void Initialize() { }
        }

        private static class StaticConstructorReport {
            public static System.Diagnostics.EnhancedStackTrace Trace;
            public static bool IsFinished;
        }

        [Fact]
        public void EnhancedStackTrace_LambdaFailsWhileStaticConstructorIsRunning_DoesNotWaitForIt() {
            // Act
            StaticConstructorWaitingForReport.Initialize();

            // Assert
            Assert.True(StaticConstructorReport.IsFinished);
            Assert.EndsWith("+() => { }", StaticConstructorReport.Trace.GetFrame(0).ToString());
        }

        private static class StaticLambdaFields {
            public static readonly Func<int> First = () => throw new InvalidOperationException("first");
            public static readonly Func<int> Second = () => throw new InvalidOperationException("second");
        }

        [Fact]
        public void EnhancedStackTrace_LambdaInStaticField_UsesFieldName() {
            // Arrange
            var exception = Assert.Throws<InvalidOperationException>(() => StaticLambdaFields.Second());

            // Act
            var trace = new System.Diagnostics.EnhancedStackTrace(exception);

            // Assert
            Assert.EndsWith($"{nameof(StaticLambdaFields)}.{nameof(StaticLambdaFields.Second)}()", trace.GetFrame(0).ToString());
        }

        private sealed class StubStackTrace : System.Diagnostics.StackTrace {
            private readonly System.Diagnostics.StackFrame[] _frames;

            public StubStackTrace(params MethodBase[] methods) => _frames = methods.Select(m => new StubStackFrame(m)).ToArray();

            public override System.Diagnostics.StackFrame[] GetFrames() => _frames;
        }

        private sealed class StubStackFrame : System.Diagnostics.StackFrame {
            private readonly MethodBase _method;

            public StubStackFrame(MethodBase method) => _method = method;

            public override MethodBase GetMethod() => _method;

            // A file name keeps the PDB lookup from reading the assembly of the mocked method.
            public override string GetFileName() => "stub.cs";
        }

        [Fact]
        public void GetFrames_MethodCannotBeResolved_PreservesAllFrames() {
            // Arrange
            var resolvable = typeof(ErrorPluginTests).GetMethod(nameof(WillPreserveLineBreaks));
            var unresolvable = new Moq.Mock<MethodInfo>();
            unresolvable.Setup(m => m.Name).Returns("Unresolvable");
            unresolvable.Setup(m => m.DeclaringType).Returns(typeof(ErrorPluginTests));
            unresolvable.Setup(m => m.Module).Returns(typeof(ErrorPluginTests).Module);
            unresolvable.Setup(m => m.ReturnType).Returns(typeof(void));
            unresolvable.Setup(m => m.GetCustomAttributes(Moq.It.IsAny<Type>(), Moq.It.IsAny<bool>())).Returns(Array.Empty<object>());
            unresolvable.Setup(m => m.GetCustomAttributesData()).Returns(new List<CustomAttributeData>());
            unresolvable.Setup(m => m.GetParameters()).Throws(new FileNotFoundException("missing assembly"));

            // Act
            var frames = System.Diagnostics.EnhancedStackTrace.GetFrames(new StubStackTrace(resolvable, unresolvable.Object, resolvable));

            // Assert
            Assert.Equal(new[] { resolvable.Name, "Unresolvable", resolvable.Name }, frames.Select(f => f.MethodInfo.Name));
            Assert.EndsWith($"{nameof(ErrorPluginTests)}.Unresolvable(?)", frames[1].ToString());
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

        private const string FixtureAssemblyName = "Exceptionless.ModuleIdRegressionFixture";
        private const string ModuleFixtureType = "ModuleIdFixture";
        private const string ModuleFixtureMethod = "Throw";

#if NET10_0_OR_GREATER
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
            } finally {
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
                } finally {
                    AppDomain.Unload(domain);
                }
            } finally {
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

                foreach (var module in context.Event.GetError().Modules.Where(m => String.Equals(m.Name, FixtureAssemblyName, StringComparison.Ordinal)))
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

                var modules = error.Modules.Where(m => String.Equals(m.Name, FixtureAssemblyName, StringComparison.Ordinal)).ToList();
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

            var frameworkFrames = filtered.StackTrace.Where(f => String.Equals(f.DeclaringNamespace, typeof(Enumerable).Namespace, StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(frameworkFrames);
            Assert.All(frameworkFrames, frame => Assert.Equal(-1, frame.ModuleId));

            var simpleIds = simple.Modules
                .Where(m => String.Equals(m.Name, FixtureAssemblyName, StringComparison.Ordinal))
                .Select(m => m.ModuleId);

            Assert.Equal(2, simpleIds.Distinct().Count());

            Assert.Empty(withoutModules.Modules);
            Assert.Equal(-1, FixtureModuleId(withoutModules.Inner));

            return events[0];
        }

        private static int FixtureModuleId(InnerError error) {
            return Assert.Single(error.StackTrace, f => String.Equals(f.DeclaringType, ModuleFixtureType, StringComparison.Ordinal)).ModuleId;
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
#if NET10_0_OR_GREATER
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

#if NET10_0_OR_GREATER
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
            } finally {
                File.Delete(path);
            }
        }

        private static AssemblyBuilder CreateDynamicAssembly(AssemblyName name) {
#if NET10_0_OR_GREATER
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

#if NET10_0_OR_GREATER
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Event CapturePrefixCollidingAssemblies(string directory, out WeakReference contextReference) {
            var context = new AssemblyLoadContext("Prefix collision fixture", isCollectible: true);
            contextReference = new WeakReference(context, trackResurrection: true);

            try {
                string shorterPath = Path.Combine(directory, "shorter.dll");
                string longerPath = Path.Combine(directory, "longer.dll");

                WriteThrowingAssembly(shorterPath, "Exceptionless.PrefixFixture", "1.0.0.1");
                WriteThrowingAssembly(longerPath, "Exceptionless.PrefixFixture.Sub", "1.0.0.2");

                // Load shorter-named assembly first so prefix matching would have collided on main.
                var shorter = context.LoadFromAssemblyPath(shorterPath);
                var longer = context.LoadFromAssemblyPath(longerPath);

                var throwOuter = GetThrower(shorter);
                var throwInner = GetThrower(longer);

                using var client = new ExceptionlessClient(c => {
                    c.IncludeModules = true;
                    c.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
                });

                var inner = Record.Exception(() => throwInner(null));
                var outer = Record.Exception(() => throwOuter(inner));

                var pluginContext = new EventPluginContext(client, new Event());
                pluginContext.ContextData.SetException(outer);
                new ErrorPlugin().Run(pluginContext);

                return pluginContext.Event;
            } finally {
                context.Unload();
            }
        }
#endif

        private sealed class StubAssembly : Assembly {
            public bool IsDynamicValue { get; set; }
            public string LocationValue { get; set; } = String.Empty;
            public Exception LocationException { get; set; }
            public int LocationAccessCount { get; private set; }
            public AssemblyName AssemblyNameValue { get; set; }
            public Exception GetNameException { get; set; }
            public string FullNameValue { get; set; }
            public Guid ModuleVersionIdValue { get; set; } = Guid.NewGuid();
            public Exception ManifestModuleException { get; set; }
            public bool IsGeneratedCode { get; set; }
            public Exception IsDefinedException { get; set; }

            public override bool IsDynamic => IsDynamicValue;

            public override string Location {
                get {
                    LocationAccessCount++;
                    if (LocationException is not null)
                        throw LocationException;

                    return LocationValue;
                }
            }

            public override string FullName => FullNameValue ?? AssemblyNameValue?.FullName;

            public override System.Reflection.Module ManifestModule {
                get {
                    if (ManifestModuleException is not null)
                        throw ManifestModuleException;

                    return new StubModule(this, ModuleVersionIdValue);
                }
            }

            public override AssemblyName GetName() {
                if (GetNameException is not null)
                    throw GetNameException;

                return AssemblyNameValue ?? new AssemblyName(FullNameValue);
            }

            public override bool IsDefined(Type attributeType, bool inherit) {
                if (IsDefinedException is not null)
                    throw IsDefinedException;

                return IsGeneratedCode && ReferenceEquals(attributeType, typeof(System.CodeDom.Compiler.GeneratedCodeAttribute));
            }

            public override object[] GetCustomAttributes(Type attributeType, bool inherit) => (object[])Array.CreateInstance(attributeType, 0);

            public override object[] GetCustomAttributes(bool inherit) => Array.Empty<Attribute>();
        }

        private sealed class StubModule : System.Reflection.Module {
            private readonly Assembly _assembly;
            private readonly Guid _versionId;

            public StubModule(Assembly assembly, Guid versionId) {
                _assembly = assembly;
                _versionId = versionId;
            }

            public override Assembly Assembly => _assembly;

            public override Guid ModuleVersionId => _versionId;
        }
    }
}
