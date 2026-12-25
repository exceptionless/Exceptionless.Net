using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Plugins;
using Exceptionless.Plugins.Default;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Services;
using Xunit;

namespace Exceptionless.Tests.Plugins {
    public class EnvironmentInfoPluginTests : PluginTestBase {
        public EnvironmentInfoPluginTests(ITestOutputHelper output) : base(output) { }
        
        [Fact]
        public void CanRunInParallel() {
            var client = CreateClient();
            var plugin = new EnvironmentInfoPlugin();

            Parallel.For(0, 10000, i => {
                var ev = new Event { Type = Event.KnownTypes.Session };
                var context = new EventPluginContext(client, ev);
                plugin.Run(context);
                Assert.Single(context.Event.Data);
                Assert.NotNull(context.Event.Data[Event.KnownDataKeys.EnvironmentInfo]);
            });
        }

        [Fact]
        public void Clone_WhenDataIsNull_InitializesDataDictionary() {
            // Arrange
            var info = new EnvironmentInfo { Data = null };

            // Act
            EnvironmentInfo clone = info.Clone();

            // Assert
            Assert.NotNull(clone.Data);
            Assert.Empty(clone.Data);
        }

        [Fact]
        public void GetEnvironmentInfo_DefaultCollector_ReusesCachedEnvironment() {
            // Arrange
            using var client = CreateClient();
            IEnvironmentInfoCollector collector = client.Configuration.Resolver.GetEnvironmentInfoCollector();

            // Act
            EnvironmentInfo first = collector.GetEnvironmentInfo();
            EnvironmentInfo second = collector.GetEnvironmentInfo();

            // Assert
            Assert.Same(first, second);
        }

        [Fact]
        public void GetEnvironmentInfo_WhenSnapshotRequested_IsolatesReportsInParallel() {
            // Arrange
            using var client = CreateClient();
            var collector = new SnapshotCollector(client.Configuration) { WindowCount = 3 };
            var infos = new EnvironmentInfo[100];

            // Act
            Parallel.For(0, infos.Length, i => {
                infos[i] = collector.GetEnvironmentInfo();
                infos[i].Data["Iteration"] = i;
            });

            // Assert
            for (int i = 0; i < infos.Length; i++) {
                Assert.Equal(3, infos[i].Data["OpenWindowCount"]);
                Assert.Equal(i, infos[i].Data["Iteration"]);
            }
        }

        [Fact]
        public void Run_WhenCollectorRequestsSnapshots_IsolatesAdditionalInfoPerReport() {
            // Arrange
            using var client = CreateClient();
            var collector = new SnapshotCollector(client.Configuration);
            client.Configuration.Resolver.Register(typeof(IEnvironmentInfoCollector), () => collector);
            var plugin = new EnvironmentInfoPlugin();
            var first = new Event();
            var second = new Event();

            // Act
            collector.WindowCount = 3;
            plugin.Run(new EventPluginContext(client, first));
            collector.WindowCount = null;
            plugin.Run(new EventPluginContext(client, second));

            // Assert
            Assert.Equal(3, first.GetEnvironmentInfo().Data["OpenWindowCount"]);
            Assert.DoesNotContain("OpenWindowCount", second.GetEnvironmentInfo().Data.Keys);
        }

        [Fact]
        public void ShouldAddSessionStart() {
            var client = CreateClient();
            var context = new EventPluginContext(client, new Event { Type = Event.KnownTypes.Session });

            var plugin = new EnvironmentInfoPlugin();
            plugin.Run(context);
            Assert.Single(context.Event.Data);
            Assert.NotNull(context.Event.Data[Event.KnownDataKeys.EnvironmentInfo]);
        }

        private sealed class SnapshotCollector : DefaultEnvironmentInfoCollector {
            protected override bool RequiresEnvironmentInfoSnapshot => true;
            public int? WindowCount { get; set; }

            public SnapshotCollector(ExceptionlessConfiguration config) : base(config, config.Resolver.GetLog()) { }

            protected override void PopulateAdditionalInfo(EnvironmentInfo info) {
                if (WindowCount is int count)
                    info.Data["OpenWindowCount"] = count;
            }
        }
    }
}
