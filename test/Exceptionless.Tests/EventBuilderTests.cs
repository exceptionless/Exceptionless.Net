using System;
using Exceptionless.Models;
using Exceptionless.Tests.Log;
using Exceptionless.Tests.Utility;
using Xunit;
using LogLevel = Exceptionless.Logging.LogLevel;

namespace Exceptionless.Tests {
    public class EventBuilderTests {
        private readonly TestOutputWriter _writer;
        public EventBuilderTests(ITestOutputHelper output) {
            _writer = new TestOutputWriter(output);
        }

        private ExceptionlessClient CreateClient() {
            return new ExceptionlessClient(c => {
                c.UseLogger(new XunitExceptionlessLog(_writer) { MinimumLogLevel = LogLevel.Trace });
                c.UserAgent = "testclient/1.0.0.0";

                // Disable updating settings.
                c.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
            });
        }

        [Fact]
        public void SetProperty_RespectsClientSpecificExclusions() {
            using var client = CreateClient();
            using var otherClient = CreateClient();
            client.Configuration.AddDataExclusions("Password");

            var filtered = client.CreateEvent().SetProperty("Password", "sensitive-value");
            var unfiltered = otherClient.CreateEvent().SetProperty("Password", "allowed-value");

            Assert.Empty(filtered.Target.Data);
            Assert.Equal("allowed-value", unfiltered.Target.Data["Password"]);
        }

        [Fact]
        public void AddObject_CombinesLocalServerAndPerCallExclusions() {
            using var client = CreateClient();
            client.Configuration.AddDataExclusions("Password");
            client.Configuration.Settings[SettingsDictionary.KnownKeys.DataExclusions] = "*Token";
            var account = new { Name = "Alice", Password = "password", AccessToken = "token", Pin = "1234" };

            var builder = client.CreateEvent().AddObject(account, "Account", excludedPropertyNames: new[] { "Pin" });

            Assert.Equal("{\"Name\":\"Alice\"}", builder.Target.Data["Account"]);
        }

        [Fact]
        public void CanCreateEventWithNoDuplicateTags() {
            var client = CreateClient();
            var builder = client.CreateLog("Tag Example");
            Assert.Empty(builder.Target.Tags);

            builder.AddTags("Exceptionless", null, "");
            Assert.Single(builder.Target.Tags);

            builder.AddTags("Exceptionless");
            Assert.Single(builder.Target.Tags);

            builder.AddTags("test", "Exceptionless", "exceptionless");
            Assert.Equal(2, builder.Target.Tags.Count);
        }
    }
}
