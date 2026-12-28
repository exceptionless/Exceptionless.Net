using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BenchmarkDotNet.Running;
using Exceptionless.Dependency;
using Exceptionless.Plugins;
using Exceptionless.Plugins.Default;
using Exceptionless.Models;
using Xunit;

namespace Exceptionless.Tests.Plugins {
    public class PluginTests : PluginTestBase {
        public PluginTests(ITestOutputHelper output) : base(output) { }
        
        [Fact]
        public void CanAddPluginConcurrently() {
            var client = CreateClient();
            foreach (var plugin in client.Configuration.Plugins)
                client.Configuration.RemovePlugin(plugin.Key);

            Assert.Empty(client.Configuration.Plugins);

            Parallel.For(0, 1000, i => {
                client.Configuration.AddPlugin<EnvironmentInfoPlugin>();
            });

            Assert.Single(client.Configuration.Plugins);
            client.Configuration.RemovePlugin<EnvironmentInfoPlugin>();
            Assert.Empty(client.Configuration.Plugins);
        }

        [Fact]
        public void AddPlugin_WhenChangedConcurrently_PreservesPriorityOrder() {
            // Arrange
            using var client = CreateClient();
            var config = client.Configuration;
            foreach (var plugin in config.Plugins)
                config.RemovePlugin(plugin.Key);

            // Act
            Parallel.For(0, 100, i => {
                config.AddPlugin($"plugin-{i}", i, ctx => { });
                if (i % 2 is 0)
                    config.RemovePlugin($"plugin-{i}");
            });

            // Assert
            Assert.Equal(Enumerable.Range(0, 100).Where(i => i % 2 is not 0), config.Plugins.Select(p => p.Priority));
        }

        [Fact]
        public void Run_WhenPluginsChangeDuringRun_AppliesChangesOnTheNextRun() {
            // Arrange
            using var client = CreateClient();
            var config = client.Configuration;
            foreach (var plugin in config.Plugins)
                config.RemovePlugin(plugin.Key);

            var calls = new List<string>();
            config.AddPlugin("second", 2, ctx => calls.Add("second"));
            config.AddPlugin("first", 1, ctx => {
                calls.Add("first");
                config.RemovePlugin("second");
            });
            var context = new EventPluginContext(client, new Event());

            // Act
            EventPluginManager.Run(context);
            config.AddPlugin("first", 3, ctx => calls.Add("replacement"));
            config.AddPlugin("new", 2, ctx => calls.Add("new"));
            EventPluginManager.Run(context);

            // Assert
            Assert.Equal(new[] { "first", "second", "new", "replacement" }, calls);
        }

        [Fact]
        public void AddPlugin_WithSamePriority_PreservesRegistrationOrder() {
            // Arrange
            using var client = CreateClient();
            var config = client.Configuration;
            foreach (var plugin in config.Plugins)
                config.RemovePlugin(plugin.Key);

            // Act
            for (int i = 0; i < 10; i++)
                config.AddPlugin($"plugin-{i}", 5, ctx => { });

            // Assert
            Assert.Equal(Enumerable.Range(0, 10).Select(i => $"plugin-{i}"), config.Plugins.Select(p => p.Key));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Run_WhenPluginCannotBeCreated_RunsTheRemainingPlugins(bool throws) {
            // Arrange
            using var client = CreateClient();
            var config = client.Configuration;
            foreach (var plugin in config.Plugins)
                config.RemovePlugin(plugin.Key);

            config.AddPlugin("broken", 1, _ => throws ? throw new InvalidOperationException() : (IEventPlugin)null);
            config.AddPlugin("add-tag", 2, ctx => ctx.Event.Tags.Add("ran"));
            var context = new EventPluginContext(client, new Event());

            // Act
            EventPluginManager.Run(context);

            // Assert
            Assert.Contains("ran", context.Event.Tags);
        }

        [Fact]
        public void AddPlugin_WhenReplacingAPlugin_AddsTheNewPluginBeforeDisposingTheOldOne() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            int? priorityDuringDispose = null;
            config.AddPlugin("plugin", 1, _ => new DisposeCallbackPlugin(() => priorityDuringDispose = config.Plugins.SingleOrDefault(p => String.Equals(p.Key, "plugin"))?.Priority));
            _ = config.Plugins.Single(p => String.Equals(p.Key, "plugin")).Plugin; // A plugin is only disposed after it was created.

            // Act
            config.AddPlugin("plugin", 2, ctx => { });

            // Assert
            Assert.Equal(2, priorityDuringDispose);
        }

        private class DisposeCallbackPlugin : IEventPlugin, IDisposable {
            private readonly Action _onDispose;

            public DisposeCallbackPlugin(Action onDispose) {
                _onDispose = onDispose;
            }

            public void Run(EventPluginContext context) {}

            public void Dispose() {
                _onDispose();
            }
        }

        [Fact]
        public void AddPlugin_WithNullPlugin_ThrowsAndKeepsTheExistingPlugin() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            config.AddPlugin("existing", 1, ctx => { });

            // Act
            var instance = Record.Exception(() => config.AddPlugin<PluginWithNoPriority>(null));
            var type = Record.Exception(() => config.AddPlugin("existing", (Type)null));
            var factory = Record.Exception(() => config.AddPlugin("existing", (Func<ExceptionlessConfiguration, IEventPlugin>)null));

            // Assert
            Assert.Equal("plugin", Assert.IsType<ArgumentNullException>(instance).ParamName);
            Assert.Equal("pluginType", Assert.IsType<ArgumentNullException>(type).ParamName);
            Assert.Equal("factory", Assert.IsType<ArgumentNullException>(factory).ParamName);
            Assert.Single(config.Plugins, p => String.Equals(p.Key, "existing") && p.Priority is 1);
        }

        [Fact]
        public void CanCancel() {
            var client = CreateClient();
            foreach (var plugin in client.Configuration.Plugins)
                client.Configuration.RemovePlugin(plugin.Key);

            client.Configuration.AddPlugin("cancel", 1, ctx => ctx.Cancel = true);
            client.Configuration.AddPlugin("add-tag", 2, ctx => ctx.Event.Tags.Add("Was Not Canceled"));

            var context = new EventPluginContext(client, new Event());
            EventPluginManager.Run(context);
            Assert.True(context.Cancel);
            Assert.Empty(context.Event.Tags);
        }

        [Fact]
        public void LazyLoadAndRemovePlugin() {
            var configuration = new ExceptionlessConfiguration(DependencyResolver.Default);
            foreach (var plugin in configuration.Plugins)
                configuration.RemovePlugin(plugin.Key);

            configuration.AddPlugin<ThrowIfInitializedTestPlugin>();
            configuration.RemovePlugin<ThrowIfInitializedTestPlugin>();
        }

        private class ThrowIfInitializedTestPlugin : IEventPlugin, IDisposable {
            public ThrowIfInitializedTestPlugin() {
                throw new Exception("Plugin shouldn't be constructed");
            }

            public void Run(EventPluginContext context) {}

            public void Dispose() {
                throw new Exception("Plugin shouldn't be created or disposed");
            }
        }

        [Fact]
        public void CanDisposePlugin() {
            var configuration = new ExceptionlessConfiguration(DependencyResolver.Default);
            foreach (var plugin in configuration.Plugins)
                configuration.RemovePlugin(plugin.Key);

            Assert.Equal(0, CounterTestPlugin.ConstructorCount);
            Assert.Equal(0, CounterTestPlugin.RunCount);
            Assert.Equal(0, CounterTestPlugin.DisposeCount);

            configuration.AddPlugin<CounterTestPlugin>();
            configuration.AddPlugin<CounterTestPlugin>();

            for (int i = 0; i < 2; i++) {
                foreach (var pluginRegistration in configuration.Plugins)
                    pluginRegistration.Plugin.Run(new EventPluginContext(CreateClient(), new Event()));
            }

            configuration.RemovePlugin<CounterTestPlugin>();
            configuration.RemovePlugin<CounterTestPlugin>();


            Assert.Equal(1, CounterTestPlugin.ConstructorCount);
            Assert.Equal(2, CounterTestPlugin.RunCount);
            Assert.Equal(1, CounterTestPlugin.DisposeCount);
        }

        private class CounterTestPlugin : IEventPlugin, IDisposable {
            public static byte ConstructorCount = 0;
            public static byte RunCount = 0;
            public static byte DisposeCount = 0;

            public CounterTestPlugin() {
                ConstructorCount++;
            }

            public void Run(EventPluginContext context) {
                RunCount++;
            }

            public void Dispose() {
                DisposeCount++;
            }
        }

        [Fact]
        public void VerifyPriority() {
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            foreach (var plugin in config.Plugins)
                config.RemovePlugin(plugin.Key);

            Assert.Empty(config.Plugins);
            config.AddPlugin<EnvironmentInfoPlugin>();
            config.AddPlugin<PluginWithPriority11>();
            config.AddPlugin(new PluginWithNoPriority());
            config.AddPlugin("version", 1, ctx => ctx.Event.SetVersion("1.0.0.0"));
            config.AddPlugin("version2", 2, ctx => ctx.Event.SetVersion("1.0.0.0"));
            config.AddPlugin("version3", 3, ctx => ctx.Event.SetVersion("1.0.0.0"));

            var plugins = config.Plugins.ToArray();
            Assert.Equal(typeof(PluginWithNoPriority), plugins[0].Plugin.GetType());
            Assert.Equal("version", plugins[1].Key);
            Assert.Equal("version2", plugins[2].Key);
            Assert.Equal("version3", plugins[3].Key);
            Assert.Equal(typeof(PluginWithPriority11), plugins[4].Plugin.GetType());
            Assert.Equal(typeof(EnvironmentInfoPlugin), plugins[5].Plugin.GetType());
        }

        [Fact]
        public void ViewPriority() {
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            foreach (var plugin in config.Plugins)
                Writer.WriteLine(plugin);
        }

        [Fact(Skip="Skip until we report benchmark results and look at them over time")]
        public void RunBenchmark() {
            var summary = BenchmarkRunner.Run<DeduplicationBenchmarks>();

            foreach (var report in summary.Reports) {
                Writer.WriteLine(report.ToString());

                double benchmarkMedianMilliseconds = report.ResultStatistics != null ? report.ResultStatistics.Median / 1000000 : 0;
                Writer.WriteLine($"{report.BenchmarkCase.DisplayInfo} - {benchmarkMedianMilliseconds:0.00}ms");
            }
        }

        private class PluginWithNoPriority : IEventPlugin {
            public void Run(EventPluginContext context) {}
        }

        [Priority(11)]
        private class PluginWithPriority11 : IEventPlugin {
            public void Run(EventPluginContext context) {}
        }
    }
}
