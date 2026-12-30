using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BenchmarkDotNet.Running;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Models.Collections;
using Xunit;

namespace Exceptionless.Tests.Configuration {
    public class SettingsDictionaryTests {
        private readonly ITestOutputHelper _output;

        public SettingsDictionaryTests(ITestOutputHelper output) {
            _output = output;
        }

        [Fact]
        public void Apply_WhenNullValuesProvided_DoesNotThrowOrChangeSettings() {
            // Arrange
            var settings = new SettingsDictionary { { "existing", "1" } };

            // Act
            settings.Apply(null);

            // Assert
            Assert.Single(settings);
            Assert.Equal("1", settings["existing"]);
        }

        [Fact]
        public void Apply_WhenTypeAndLogSettingsUpdated_InvalidatesCachedLookups() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@log:*", "Info" },
                { "@@error:*Exception", "false" }
            };
            Assert.Equal(LogLevel.Info, settings.GetMinLogLevel("MyApp.Service"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.InvalidOperationException"));

            // Act
            settings.Apply(new[] {
                new KeyValuePair<string, string>("@@log:*", "Debug"),
                new KeyValuePair<string, string>("@@error:*Exception", "true")
            });

            // Assert
            Assert.Equal(LogLevel.Debug, settings.GetMinLogLevel("MyApp.Service"));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.InvalidOperationException"));
        }

        [Fact]
        public void Apply_WhenValuesContainUnchangedAndNullKeys_OnlyRaisesChangedForMutations() {
            // Arrange
            var settings = new SettingsDictionary {
                { "unchanged", "same" },
                { "updated", "old" }
            };
            var changedEvents = new List<ChangedEventArgs<KeyValuePair<string, string>>>();
            settings.Changed += (_, args) => changedEvents.Add(args);

            // Act
            settings.Apply(new[] {
                new KeyValuePair<string, string>(null, "ignored"),
                new KeyValuePair<string, string>("unchanged", "same"),
                new KeyValuePair<string, string>("updated", "new"),
                new KeyValuePair<string, string>("added", "value")
            });

            // Assert
            Assert.Equal(3, settings.Count);
            Assert.Equal("same", settings["unchanged"]);
            Assert.Equal("new", settings["updated"]);
            Assert.Equal("value", settings["added"]);
            Assert.Equal(2, changedEvents.Count);
            Assert.Contains(changedEvents, e => e.Action == ChangedAction.Update && e.Item.Key == "updated" && e.Item.Value == "new");
            Assert.Contains(changedEvents, e => e.Action == ChangedAction.Add && e.Item.Key == "added" && e.Item.Value == "value");
        }

        [Fact]
        public void Changed_WhenItemsAddedUpdatedRemovedOrCleared_RaisesExpectedActions() {
            // Arrange
            var settings = new SettingsDictionary();
            var actions = new List<ChangedAction>();
            settings.Changed += (_, args) => actions.Add(args.Action);

            // Act
            settings.Add("key1", "value1");
            settings["key1"] = "value2";
            settings.Remove("key1");
            settings.Add("key2", "value2");
            settings.Clear();

            // Assert
            Assert.Equal(new[] {
                ChangedAction.Add,
                ChangedAction.Update,
                ChangedAction.Remove,
                ChangedAction.Add,
                ChangedAction.Clear
            }, actions);
        }

        [Fact]
        public void Clear_WhenCalled_InvalidatesCachedLogLevelsAndTypeSourceSettings() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@log:*", "Trace" },
                { "@@error:*", "false" },
                { "@@404:*.php", "false" }
            };
            Assert.Equal(LogLevel.Trace, settings.GetMinLogLevel("MyApp.Service"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, "/index.php"));

            // Act
            settings.Clear();

            // Assert
            Assert.Equal(LogLevel.Warn, settings.GetMinLogLevel("MyApp.Service"));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception"));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, "/index.php"));
        }

        [Fact]
        public void Constructor_WithInitialValues_ResolvesLogAndTypeSourceSettings() {
            // Arrange
            var initialValues = new[] {
                new KeyValuePair<string, string>("@@log:*", "Debug"),
                new KeyValuePair<string, string>("@@error:System.Exception", "false")
            };

            // Act
            var settings = new SettingsDictionary(initialValues);

            // Assert
            Assert.Equal(LogLevel.Debug, settings.GetMinLogLevel("MyApp.Service"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception"));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.ArgumentException"));
        }

        [Theory]
        [InlineData("true", false, true)]
        [InlineData("TRUE", false, true)]
        [InlineData("  True  ", false, true)]
        [InlineData("yes", false, true)]
        [InlineData("  YeS ", false, true)]
        [InlineData("1", false, true)]
        [InlineData(" 1 ", false, true)]
        [InlineData("false", true, false)]
        [InlineData("FALSE", true, false)]
        [InlineData("  False  ", true, false)]
        [InlineData("no", true, false)]
        [InlineData("  No ", true, false)]
        [InlineData("0", true, false)]
        [InlineData(" 0 ", true, false)]
        [InlineData("", true, true)]
        [InlineData("   ", true, true)]
        [InlineData(null, true, true)]
        [InlineData("invalid", true, true)]
        [InlineData("invalid", false, false)]
        public void GetBoolean_VariousInputFormats_ReturnsExpectedValue(string? rawValue, bool defaultValue, bool expected) {
            // Arrange
            var settings = new SettingsDictionary {
                { "flag", rawValue }
            };

            // Act
            bool result = settings.GetBoolean("flag", defaultValue);

            // Assert
            Assert.Equal(expected, result);
        }

        [Fact]
        public void GetBoolean_WhenKeyMissingOrWhitespace_ReturnsDefault() {
            // Arrange
            var settings = new SettingsDictionary { { "flag", "true" } };

            // Act & Assert
            Assert.False(settings.GetBoolean("missing"));
            Assert.True(settings.GetBoolean("missing", true));
            Assert.True(settings.GetBoolean(null, true));
            Assert.True(settings.GetBoolean("   ", true));
        }

        [Fact]
        public void GetDateTime_ValidInvalidAndMissingKeys_ReturnsExpectedValue() {
            // Arrange
            var expected = new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Utc);
            var fallback = new DateTime(2020, 1, 1);
            var settings = new SettingsDictionary {
                { "valid", expected.ToString("O", CultureInfo.InvariantCulture) },
                { "invalid", "not-a-date" }
            };

            // Act & Assert
            Assert.Equal(expected.ToLocalTime(), settings.GetDateTime("valid").ToLocalTime());
            Assert.Equal(DateTime.MinValue, settings.GetDateTime("missing"));
            Assert.Equal(fallback, settings.GetDateTime("missing", fallback));
            Assert.Equal(fallback, settings.GetDateTime("invalid", fallback));
            Assert.Equal(fallback, settings.GetDateTime(null, fallback));
        }

        [Fact]
        public void GetDateTimeOffset_ValidInvalidAndMissingKeys_ReturnsExpectedValue() {
            // Arrange
            var expected = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.FromHours(-5));
            var fallback = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var settings = new SettingsDictionary {
                { "valid", expected.ToString("O", CultureInfo.InvariantCulture) },
                { "invalid", "not-a-date" }
            };

            // Act & Assert
            Assert.Equal(expected, settings.GetDateTimeOffset("valid"));
            Assert.Equal(DateTimeOffset.MinValue, settings.GetDateTimeOffset("missing"));
            Assert.Equal(fallback, settings.GetDateTimeOffset("missing", fallback));
            Assert.Equal(fallback, settings.GetDateTimeOffset("invalid", fallback));
            Assert.Equal(fallback, settings.GetDateTimeOffset(null, fallback));
        }

        [Fact]
        public void GetDouble_ValidInvalidAndMissingKeys_ReturnsExpectedValue() {
            // Arrange
            var settings = new SettingsDictionary {
                { "valid", 42.5d.ToString(CultureInfo.CurrentCulture) },
                { "invalid", "abc" }
            };

            // Act & Assert
            Assert.Equal(42.5d, settings.GetDouble("valid"));
            Assert.Equal(0d, settings.GetDouble("missing"));
            Assert.Equal(9.75d, settings.GetDouble("missing", 9.75d));
            Assert.Equal(9.75d, settings.GetDouble("invalid", 9.75d));
            Assert.Equal(9.75d, settings.GetDouble(null, 9.75d));
        }

        [Fact]
        public void GetGuid_ValidAndMissingKeys_ReturnsExpectedValue() {
            // Arrange
            Guid expected = Guid.Parse("11111111-2222-3333-4444-555555555555");
            Guid fallback = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var settings = new SettingsDictionary {
                { "valid", expected.ToString() }
            };

            // Act & Assert
            Assert.Equal(expected, settings.GetGuid("valid"));
            Assert.Equal(Guid.Empty, settings.GetGuid("missing"));
            Assert.Equal(fallback, settings.GetGuid("missing", fallback));
            Assert.Equal(fallback, settings.GetGuid(null, fallback));
        }

        [Fact]
        public void GetInt32_ValidInvalidAndMissingKeys_ReturnsExpectedValue() {
            // Arrange
            var settings = new SettingsDictionary {
                { "valid", "-123" },
                { "invalid", "abc" }
            };

            // Act & Assert
            Assert.Equal(-123, settings.GetInt32("valid"));
            Assert.Equal(0, settings.GetInt32("missing"));
            Assert.Equal(99, settings.GetInt32("missing", 99));
            Assert.Equal(99, settings.GetInt32("invalid", 99));
            Assert.Equal(99, settings.GetInt32(null, 99));
        }

        [Fact]
        public void GetInt64_ValidInvalidAndMissingKeys_ReturnsExpectedValue() {
            // Arrange
            long largeValue = (long)Int32.MaxValue + 5000L;
            var settings = new SettingsDictionary {
                { "valid", largeValue.ToString(CultureInfo.InvariantCulture) },
                { "invalid", "abc" }
            };

            // Act & Assert
            Assert.Equal(largeValue, settings.GetInt64("valid"));
            Assert.Equal(0L, settings.GetInt64("missing"));
            Assert.Equal(77L, settings.GetInt64("missing", 77L));
            Assert.Equal(77L, settings.GetInt64("invalid", 77L));
            Assert.Equal(77L, settings.GetInt64(null, 77L));
        }

        [Fact]
        public void GetMinLogLevel_CaseInsensitivePrefix_ResolvesAndInvalidates() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@LOG:*", "Debug" },
                { "@@Log:MyApp.*", "Info" }
            };

            // Act
            LogLevel initialLevel = settings.GetMinLogLevel("MyApp.Orders");
            settings["@@LOG:MyApp.*"] = "Error";
            LogLevel updatedLevel = settings.GetMinLogLevel("MyApp.Orders");

            // Assert
            Assert.Equal(LogLevel.Info, initialLevel);
            Assert.Equal(LogLevel.Error, updatedLevel);
        }

        [Fact]
        public void GetMinLogLevel_ConcurrentColdStartAcrossInstances_ReturnsExpectedLevel() {
            // Arrange
            const int instanceCount = 200;
            const int lookupsPerInstance = 16;

            // Act & Assert
            for (int instance = 0; instance < instanceCount; instance++) {
                var settings = new SettingsDictionary {
                    { "@@log:*", "Info" },
                    { "@@log:Source1", "Trace" },
                    { "@@error:*Exception", "false" }
                };

                Parallel.For(0, lookupsPerInstance, i => {
                    Assert.Equal(LogLevel.Trace, settings.GetMinLogLevel("Source1"));
                    Assert.Equal(LogLevel.Info, settings.GetMinLogLevel($"Other{i}"));
                    Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception"));
                });
            }
        }

        [Fact]
        public async Task GetMinLogLevel_ConcurrentReadsAndMutations_RemainsConsistentWithoutThrowing() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@log:*", "Info" },
                { "@@log:Source1", "Trace" }
            };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            // Act
            Task writer = Task.Run(() => {
                try {
                    for (int i = 0; i < 500; i++) {
                        settings["@@log:Source1"] = (i % 2 == 0) ? "Debug" : "Trace";
                        settings["@@log:Dynamic*"] = (i % 2 == 0) ? "Warn" : "Error";
                        if (i % 50 == 0) {
                            settings.Remove("@@log:Dynamic*");
                        }

                        if (i % 100 == 0) {
                            settings.Clear();
                            settings["@@log:*"] = "Info";
                            settings["@@log:Source1"] = "Trace";
                        }
                    }
                } finally {
                    cts.Cancel();
                }
            }, TestContext.Current.CancellationToken);

            var tasks = new Task[5];
            tasks[0] = writer;
            for (int r = 0; r < 4; r++) {
                int readerId = r;
                tasks[r + 1] = Task.Run(() => {
                    while (!cts.IsCancellationRequested) {
                        LogLevel level = settings.GetMinLogLevel(readerId % 2 == 0 ? "Source1" : $"Dynamic{readerId}");
                        Assert.NotNull(level);
                    }
                }, TestContext.Current.CancellationToken);
            }

            await Task.WhenAll(tasks);

            // Assert — final state after all mutations must not be stale
            settings["@@log:Source1"] = "Fatal";
            Assert.Equal(LogLevel.Fatal, settings.GetMinLogLevel("Source1"));
        }

        [Fact]
        public void GetMinLogLevel_ExactOnlyRules_ResolvesAndInvalidatesWithoutWildcards() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@log:Source1", "Debug" },
                { "@@log:SourceNull", null }
            };

            // Act & Assert — initial lookups
            Assert.Equal(LogLevel.Debug, settings.GetMinLogLevel("Source1"));
            Assert.Equal(LogLevel.Trace, settings.GetMinLogLevel("SourceNull"));
            Assert.Equal(LogLevel.Warn, settings.GetMinLogLevel("UnknownSource"));

            // Act & Assert — update and remove
            settings["@@log:Source1"] = "Error";
            Assert.Equal(LogLevel.Error, settings.GetMinLogLevel("Source1"));

            settings.Remove("@@log:Source1");
            Assert.Equal(LogLevel.Warn, settings.GetMinLogLevel("Source1"));
        }

        [Fact]
        public void GetMinLogLevel_HighCardinalitySources_EvaluatesAccuratelyBeyondCacheLimit() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@log:*", "Warn" },
                { "@@log:MyApp.Jobs.*", "Debug" }
            };

            // Act & Assert — exceed typical cache limits with unique logger names
            for (int i = 0; i < 6000; i++) {
                Assert.Equal(LogLevel.Debug, settings.GetMinLogLevel($"MyApp.Jobs.Worker{i}"));
                Assert.Equal(LogLevel.Warn, settings.GetMinLogLevel($"Other.Worker{i}"));
            }
        }

        [Fact]
        public void GetMinLogLevel_NoLogSettings_ReturnsWarn() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@error:*", "false" },
                { "CustomKey", "CustomValue" }
            };

            // Act
            LogLevel level = settings.GetMinLogLevel("MyApp.Service");

            // Assert
            Assert.Equal(LogLevel.Warn, level);
        }

        [Fact]
        public void GetMinLogLevel_NullSettingValue_ReturnsTrace() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@log:Source1", null }
            };

            // Act
            LogLevel level = settings.GetMinLogLevel("Source1");

            // Assert
            Assert.Equal(LogLevel.Trace, level);
        }

        [Fact]
        public void GetMinLogLevel_WhenSettingUpdatedOrRemoved_InvalidatesCache() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@log:*", "Info" },
                { "@@log:Source1", "Trace" }
            };
            Assert.Equal(LogLevel.Trace, settings.GetMinLogLevel("Source1"));

            // Act & Assert — update
            settings["@@log:Source1"] = "Error";
            Assert.Equal(LogLevel.Error, settings.GetMinLogLevel("Source1"));

            // Act & Assert — remove falls back to wildcard
            settings.Remove("@@log:Source1");
            Assert.Equal(LogLevel.Info, settings.GetMinLogLevel("Source1"));
        }

        [Fact]
        public void GetString_ExistingCaseInsensitiveAndMissingKeys_ReturnsExpectedValue() {
            // Arrange
            var settings = new SettingsDictionary { { "ApiMode", "Production" } };

            // Act & Assert
            Assert.Equal("Production", settings.GetString("ApiMode"));
            Assert.Equal("Production", settings.GetString("apimode"));
            Assert.Equal(String.Empty, settings.GetString("missing"));
            Assert.Equal("fallback", settings.GetString("missing", "fallback"));
            Assert.Equal("fallback", settings.GetString(null, "fallback"));
        }

        [Fact]
        public void GetStringCollection_CommaSemicolonAndNewlineDelimiters_TrimsAndSplitsValues() {
            // Arrange
            var settings = new SettingsDictionary {
                { "items", $" alpha , beta; gamma {Environment.NewLine} delta,,;" },
                { "empty", "" }
            };

            // Act
            string[] items = settings.GetStringCollection("items").ToArray();
            string[] empty = settings.GetStringCollection("empty").ToArray();
            string[] missing = settings.GetStringCollection("missing").ToArray();
            string[] fallback = settings.GetStringCollection("missing", "one, two").ToArray();

            // Assert
            Assert.Equal(new[] { "alpha", "beta", "gamma", "delta" }, items);
            Assert.Empty(empty);
            Assert.Empty(missing);
            Assert.Equal(new[] { "one", "two" }, fallback);
        }

        [Theory]
        [InlineData("true", true)]
        [InlineData("  True  ", true)]
        [InlineData("yes", true)]
        [InlineData("1", true)]
        [InlineData("false", false)]
        [InlineData("  FALSE  ", false)]
        [InlineData("no", false)]
        [InlineData("0", false)]
        [InlineData("", true)]
        [InlineData("   ", true)]
        [InlineData(null, true)]
        [InlineData("invalid", true)]
        public void GetTypeAndSourceEnabled_BooleanValueVariants_ParsesExpectedResult(string? settingValue, bool expected) {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@error:System.Exception", settingValue }
            };

            // Act
            bool enabled = settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception");

            // Assert
            Assert.Equal(expected, enabled);
        }

        [Fact]
        public void GetTypeAndSourceEnabled_CaseInsensitiveTypeAndPrefix_ResolvesAndInvalidates() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@ERROR:System.InvalidOperationException", "false" },
                { "@@USAGE:Feature*", "false" }
            };

            // Act
            bool errorInitial = settings.GetTypeAndSourceEnabled("error", "system.invalidoperationexception");
            bool usageInitial = settings.GetTypeAndSourceEnabled("Usage", "featureA");
            settings["@@error:System.InvalidOperationException"] = "true";
            bool errorUpdated = settings.GetTypeAndSourceEnabled("ERROR", "System.InvalidOperationException");

            // Assert
            Assert.False(errorInitial);
            Assert.False(usageInitial);
            Assert.True(errorUpdated);
        }

        [Fact]
        public void GetTypeAndSourceEnabled_ColonInSource_MatchesExactSource() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@usage:EX-FEAT: 1234567890", "false" }
            };

            // Act
            bool exactResult = settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, "EX-FEAT: 1234567890");
            bool otherResult = settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, "EX-FEAT: other");

            // Assert
            Assert.False(exactResult);
            Assert.True(otherResult);
        }

        [Fact]
        public async Task GetTypeAndSourceEnabled_ConcurrentReadsAndMutations_RemainsConsistentWithoutThrowing() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@error:*Exception", "false" },
                { "@@404:*.php", "false" }
            };
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

            // Act
            Task writer = Task.Run(() => {
                try {
                    for (int i = 0; i < 500; i++) {
                        settings["@@error:*Exception"] = (i % 2 == 0) ? "true" : "false";
                        settings["@@404:*.php"] = (i % 2 == 0) ? "false" : "true";
                        if (i % 75 == 0) {
                            settings.Clear();
                            settings["@@error:*Exception"] = "false";
                            settings["@@404:*.php"] = "false";
                        }
                    }
                } finally {
                    cts.Cancel();
                }
            }, TestContext.Current.CancellationToken);

            var tasks = new Task[5];
            tasks[0] = writer;
            for (int r = 0; r < 4; r++) {
                int readerId = r;
                tasks[r + 1] = Task.Run(() => {
                    while (!cts.IsCancellationRequested) {
                        _ = settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, $"System.Test{readerId}Exception");
                        _ = settings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, $"/page{readerId}.php");
                        _ = settings.GetTypeAndSourceEnabled("custom", $"source-{readerId}");
                    }
                }, TestContext.Current.CancellationToken);
            }

            await Task.WhenAll(tasks);

            // Assert — final state after all mutations must reflect the latest setting
            settings["@@error:*Exception"] = "true";
            settings["@@404:*.php"] = "false";
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Test0Exception"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, "/page0.php"));
        }

        [Fact]
        public void GetTypeAndSourceEnabled_EmptyType_MatchesRuleWithEmptyTypePrefix() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@:DisabledSource", "false" }
            };

            // Act
            bool disabled = settings.GetTypeAndSourceEnabled(String.Empty, "DisabledSource");
            bool enabled = settings.GetTypeAndSourceEnabled(String.Empty, "OtherSource");

            // Assert
            Assert.False(disabled);
            Assert.True(enabled);
        }

        [Fact]
        public void GetTypeAndSourceEnabled_ExactOnlyRules_ResolvesAndInvalidatesWithoutWildcards() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@usage:Heartbeat", "false" },
                { "@@usage:", "false" }
            };

            // Act & Assert — initial lookups
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, "Heartbeat"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, null));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, "Checkout"));

            // Act & Assert — update and remove
            settings["@@usage:Heartbeat"] = "true";
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, "Heartbeat"));

            settings.Remove("@@usage:");
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, null));
        }

        [Fact]
        public void GetTypeAndSourceEnabled_HighCardinalitySources_EvaluatesAccuratelyBeyondCacheLimit() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@404:*.php", "false" },
                { "@@404:/admin/*", "false" }
            };

            // Act & Assert — exceed typical cache limits with unique sources
            for (int i = 0; i < 6000; i++) {
                Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, $"/items/{i}"));
                Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, $"/probe/{i}.php"));
                Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, $"/admin/{i}"));
            }
        }

        [Fact]
        public void GetTypeAndSourceEnabled_MiddleAndRepeatedWildcards_MatchesLegacyPatternSemantics() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@error:System.*.Exception", "false" },
                { "@@usage:***", "false" }
            };

            // Act & Assert — middle '*' only matches literal string (same as StringExtensions.IsPatternMatch)
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.*.Exception"));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.IO.Exception"));

            // Act & Assert — '***' strips one leading and one trailing '*' -> contains literal '*'
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, "foo*bar"));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, "foobar"));
        }

        [Fact]
        public void GetTypeAndSourceEnabled_NoSettingsForType_ReturnsTrue() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@log:*", "Off" },
                { "@@DataExclusions", "password" }
            };

            // Act
            bool errorEnabled = settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception");
            bool notFoundEnabled = settings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, "/missing");

            // Assert
            Assert.True(errorEnabled);
            Assert.True(notFoundEnabled);
        }

        [Fact]
        public void GetTypeAndSourceEnabled_NullOrEmptySource_MatchesWildcardAndExactRules() {
            // Arrange
            var wildcardSettings = new SettingsDictionary {
                { "@@404:*", "false" }
            };
            var exactEmptySettings = new SettingsDictionary {
                { "@@404:", "false" }
            };
            var doubleWildcardSettings = new SettingsDictionary {
                { "@@404:**", "false" }
            };

            // Act & Assert
            Assert.False(wildcardSettings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, null));
            Assert.False(wildcardSettings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, String.Empty));

            Assert.False(exactEmptySettings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, null));
            Assert.False(exactEmptySettings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, String.Empty));

            // Null source does not match "**" while empty string does (matches StringExtensions.IsPatternMatch)
            Assert.True(doubleWildcardSettings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, null));
            Assert.False(doubleWildcardSettings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, String.Empty));
        }

        [Fact]
        public void GetTypeAndSourceEnabled_NullType_ReturnsTrue() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@error:*", "false" }
            };

            // Act
            bool enabled = settings.GetTypeAndSourceEnabled(null, "System.Exception");

            // Assert
            Assert.True(enabled);
        }

        [Fact]
        public void GetTypeAndSourceEnabled_TypeContainingColon_ResolvesExactAndWildcardRules() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@custom:sub:ExactItem", "false" },
                { "@@custom:sub:Prefix*", "false" }
            };

            // Act & Assert
            Assert.False(settings.GetTypeAndSourceEnabled("custom:sub", "ExactItem"));
            Assert.False(settings.GetTypeAndSourceEnabled("custom:sub", "PrefixMatch"));
            Assert.True(settings.GetTypeAndSourceEnabled("custom:sub", "OtherItem"));
        }

        [Fact]
        public void GetTypeAndSourceEnabled_WhenNonTypeSettingChanges_PreservesExistingResults() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@error:*Exception", "false" }
            };
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception"));

            // Act
            settings["CustomSetting"] = "value";
            settings[SettingsDictionary.KnownKeys.DataExclusions] = "password";

            // Assert
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception"));
        }

        [Fact]
        public void GetTypeAndSourceEnabled_WhenSettingUpdatedOrRemoved_InvalidatesCache() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@error:*", "false" },
                { "@@error:System.ArgumentException", "true" }
            };
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.ArgumentException"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.InvalidOperationException"));

            // Act & Assert — update exact rule
            settings["@@error:System.ArgumentException"] = "false";
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.ArgumentException"));

            // Act & Assert — remove wildcard rule
            settings.Remove("@@error:*");
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.InvalidOperationException"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.ArgumentException"));

            // Act & Assert — remove exact rule
            settings.Remove("@@error:System.ArgumentException");
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.ArgumentException"));
        }

        [Fact]
        public void GetTypeAndSourceEnabled_WildcardPrecedence_MatchesMostSpecificRule() {
            // Arrange
            var settings = new SettingsDictionary {
                { "@@error:*", "false" },
                { "@@error:MyApp.*", "true" },
                { "@@error:MyApp.Transient*", "false" },
                { "@@error:*Fatal*", "true" },
                { "@@error:MyApp.TransientFatalException", "false" }
            };

            // Act & Assert
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.Exception"));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "MyApp.DomainException"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "MyApp.TransientTimeoutException"));
            Assert.True(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "Other.FatalCrash"));
            Assert.False(settings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "MyApp.TransientFatalException"));
        }

        [Fact(Skip = "Skip until we report benchmark results and look at them over time")]
        public void RunBenchmark() {
            var summary = BenchmarkRunner.Run<SettingsDictionaryBenchmarks>();

            foreach (var report in summary.Reports) {
                _output.WriteLine(report.ToString());
                double medianNanoseconds = report.ResultStatistics?.Median ?? 0;
                _output.WriteLine($"{report.BenchmarkCase.DisplayInfo} - {medianNanoseconds:0.00}ns");
            }
        }
    }
}
