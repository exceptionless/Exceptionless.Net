using System.Diagnostics;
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
        public void ShouldAddSessionStart() {
            var client = CreateClient();
            var context = new EventPluginContext(client, new Event { Type = Event.KnownTypes.Session });

            var plugin = new EnvironmentInfoPlugin();
            plugin.Run(context);
            Assert.Single(context.Event.Data);
            Assert.NotNull(context.Event.Data[Event.KnownDataKeys.EnvironmentInfo]);
        }

        [Fact]
        public void DefaultCollectorReusesTheCachedEnvironment() {
            using ExceptionlessClient client = CreateClient();
            IEnvironmentInfoCollector collector = client.Configuration.Resolver.GetEnvironmentInfoCollector();
            EnvironmentInfo first = collector.GetEnvironmentInfo();

            Assert.Same(first, collector.GetEnvironmentInfo());
        }

        [Fact]
        public void AdditionalInfoIsIsolatedWhenTheCollectorRequestsSnapshots() {
            using ExceptionlessClient client = CreateClient();
            SnapshotCollector collector = new SnapshotCollector(client.Configuration);
            client.Configuration.Resolver.Register(typeof(IEnvironmentInfoCollector), () => collector);
            EnvironmentInfoPlugin plugin = new EnvironmentInfoPlugin();
            Event first = new Event();
            Event second = new Event();

            collector.WindowCount = 3;
            plugin.Run(new EventPluginContext(client, first));
            collector.WindowCount = null;
            plugin.Run(new EventPluginContext(client, second));

            Assert.Equal(3, first.GetEnvironmentInfo().Data["OpenWindowCount"]);
            Assert.DoesNotContain("OpenWindowCount", second.GetEnvironmentInfo().Data.Keys);
        }

        private sealed class SnapshotCollector : DefaultEnvironmentInfoCollector {
            protected override bool RequiresEnvironmentInfoSnapshot => true;
            public int? WindowCount { get; set; }

            public SnapshotCollector(ExceptionlessConfiguration config) : base(config, config.Resolver.GetLog()) { }

            protected override void PopulateAdditionalInfo(EnvironmentInfo info, Process process) {
                if (WindowCount is int count)
                    info.Data["OpenWindowCount"] = count;
            }
        }
    }
}
