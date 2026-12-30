using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Configuration;
using Exceptionless.Dependency;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Plugins;
using Exceptionless.Plugins.Default;
using Exceptionless.Storage;
using Exceptionless.Submission;
using Exceptionless.Tests.Utility;
#if NETSTANDARD
using Microsoft.Extensions.Configuration;
#endif
using Moq;
using Xunit;

[assembly: Exceptionless("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest", ServerUrl = "https://ex.dev.localhost:7111")]
[assembly: ExceptionlessSetting("testing", "configuration")]
namespace Exceptionless.Tests.Configuration {
    public class ConfigurationTests {
        [Fact]
        public void CanConfigureApiKeyFromClientConstructor() {
            var client = new ExceptionlessClient("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest");
            Assert.NotNull(client);
            Assert.Equal("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest", client.Configuration.ApiKey);
            Assert.True(client.Configuration.IncludePrivateInformation);
            Assert.True(client.Configuration.IncludeUserName);
            Assert.True(client.Configuration.IncludeMachineName);
            Assert.True(client.Configuration.IncludeIpAddress);
            Assert.True(client.Configuration.IncludeHeaders);
            Assert.True(client.Configuration.IncludeCookies);
            Assert.True(client.Configuration.IncludePostData);
            Assert.True(client.Configuration.IncludeQueryString);

            client.Configuration.IncludePrivateInformation = false;
            Assert.False(client.Configuration.IncludePrivateInformation);
            Assert.False(client.Configuration.IncludeUserName);
            Assert.False(client.Configuration.IncludeMachineName);
            Assert.False(client.Configuration.IncludeIpAddress);
            Assert.False(client.Configuration.IncludeHeaders);
            Assert.False(client.Configuration.IncludeCookies);
            Assert.False(client.Configuration.IncludePostData);
            Assert.False(client.Configuration.IncludeQueryString);

            client.Configuration.IncludeMachineName = true;
            Assert.False(client.Configuration.IncludePrivateInformation);
            Assert.False(client.Configuration.IncludeUserName);
            Assert.True(client.Configuration.IncludeMachineName);
            Assert.False(client.Configuration.IncludeIpAddress);
            Assert.False(client.Configuration.IncludeHeaders);
            Assert.False(client.Configuration.IncludeCookies);
            Assert.False(client.Configuration.IncludePostData);
            Assert.False(client.Configuration.IncludeQueryString);
        }

        [Fact]
        public void CanConfigureClientUsingActionMethod() {
            const string version = "1.2.3";
            
            var client = new ExceptionlessClient(c => {
                c.ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest";
                c.ServerUrl = "https://ex.dev.localhost:7111";
                c.SetVersion(version);
                c.IncludeUserName = false;
            });

            Assert.Equal("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest", client.Configuration.ApiKey);
            Assert.Equal("https://ex.dev.localhost:7111", client.Configuration.ServerUrl);
            Assert.Equal(version, client.Configuration.DefaultData[Event.KnownDataKeys.Version].ToString());

            Assert.True(client.Configuration.IncludePrivateInformation);
            Assert.False(client.Configuration.IncludeUserName);
            Assert.True(client.Configuration.IncludeMachineName);
            Assert.True(client.Configuration.IncludeIpAddress);
            Assert.True(client.Configuration.IncludeCookies);
            Assert.True(client.Configuration.IncludePostData);
            Assert.True(client.Configuration.IncludeQueryString);
        }

        [Fact]
        public void CanReadFromAttributes() {
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            Assert.Null(config.ApiKey);
            Assert.Equal("https://collector.exceptionless.io", config.ServerUrl);
            Assert.Empty(config.Settings);

            config.ReadFromAttributes(typeof(ConfigurationTests).GetTypeInfo().Assembly);
            Assert.Equal("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest", config.ApiKey);
            Assert.Equal("https://ex.dev.localhost:7111", config.ServerUrl);
            Assert.Single(config.Settings);
            Assert.Equal("configuration", config.Settings["testing"]);
        }

        [Fact]
        public void WillLockConfig() {
            var client = new ExceptionlessClient();
            client.Configuration.Resolver.Register<ISubmissionClient, InMemorySubmissionClient>();
            client.Configuration.ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest";
            client.SubmitEvent(new Event());
            Assert.Throws<ArgumentException>(() => client.Configuration.ApiKey = "blah");
            Assert.Throws<ArgumentException>(() => client.Configuration.ServerUrl = "blah");
        }

        [Fact]
        public async Task CanUpdateSettingsFromServer() {
            var config = new ExceptionlessConfiguration(DependencyResolver.Default) {
                ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest",
                Settings = {
                    ["LocalSetting"] = "1",
                    ["LocalSettingToOverride"] = "1"
                }
            };

            var submissionClient = new Mock<ISubmissionClient>();
            submissionClient.Setup(m => m.PostEventsAsync(It.IsAny<IEnumerable<Event>>(), config, It.IsAny<IJsonSerializer>()))
                .Callback(() => SettingsManager.CheckVersionAsync(1, config))
                .ReturnsAsync(() => new SubmissionResponse(202, "Accepted"));
            submissionClient.Setup(m => m.GetSettingsAsync(config, 0, It.IsAny<IJsonSerializer>()))
                .ReturnsAsync(() => new SettingsResponse(true, new SettingsDictionary { { "Test", "Test" }, { "LocalSettingToOverride", "2" } }, 1));

            config.Resolver.Register<ISubmissionClient>(submissionClient.Object);
            var client = new ExceptionlessClient(config);

            Assert.Equal(2, client.Configuration.Settings.Count);
            Assert.False(client.Configuration.Settings.ContainsKey("Test"));
            Assert.Equal("1", client.Configuration.Settings["LocalSettingToOverride"]);
            client.SubmitEvent(new Event { Type = "Log", Message = "Test" });
            await client.ProcessQueueAsync();
            Assert.True(client.Configuration.Settings.ContainsKey("Test"));
            Assert.Equal("2", client.Configuration.Settings["LocalSettingToOverride"]);
            Assert.Equal(3, client.Configuration.Settings.Count);

            var storage = config.Resolver.GetFileStorage() as InMemoryObjectStorage;
            Assert.NotNull(storage);
            Assert.NotNull(config.GetQueueName());
            Assert.True(storage.Exists(Path.Combine(config.GetQueueName(), "server-settings.json")));

            config.Settings.Clear();
            config.ApplySavedServerSettings();
            Assert.True(client.Configuration.Settings.ContainsKey("Test"));
            Assert.Equal("2", client.Configuration.Settings["LocalSettingToOverride"]);
            Assert.Equal(2, client.Configuration.Settings.Count);
        }

        [Fact]
        public void CanGetSettingsMultithreaded() {
            var settings = new SettingsDictionary();
            var result = Parallel.For(0, 20, index => {
                for (int i = 0; i < 10; i++) {
                    string key = $"setting-{i}";
                    if (!settings.ContainsKey(key))
                        settings.Add(key, (index * i).ToString());
                    else
                        settings[key] = (index * i).ToString();
                }
            });

            while (!result.IsCompleted)
                Thread.Yield();
        }

        [Fact]
        public void CanGetLogSettingsMultithreaded() {
            var settings = new SettingsDictionary {
                { "@@log:*", "Info" },
                { "@@log:Source1", "Trace" },
                { "@@log:Source2", "Debug" },
                { "@@log:Source3", "Info" },
                { "@@log:Source4", "Info" }
            };

            Parallel.For(0, 100, _ => {
                Assert.Equal(LogLevel.Trace, settings.GetMinLogLevel("Source1"));
            });
        }

        [Fact]
        public void LogLevels_GetMinLogLevel_Settings_Order() {
            var settings = new SettingsDictionary {{"@@log:", "Info"}, {"@@log:*", "Debug"}};
            Assert.Equal(LogLevel.Info, settings.GetMinLogLevel(null));
            Assert.Equal(LogLevel.Info, settings.GetMinLogLevel(String.Empty));
            Assert.Equal(LogLevel.Debug, settings.GetMinLogLevel("*"));
            
            settings = new SettingsDictionary {{"@@log:*", "Debug"}, {"@@log:", "Info"}};
            Assert.Equal(LogLevel.Info, settings.GetMinLogLevel(String.Empty));
            Assert.Equal(LogLevel.Debug, settings.GetMinLogLevel("*"));
            
            settings = new SettingsDictionary {
                { "@@log:*", "Fatal" }, 
                { "@@log:", "Debug" }, 
                { "@@log:abc*", "Off" }, 
                { "@@log:abc.de*", "Debug" }, 
                { "@@log:abc.def*", "Info" }, 
                { "@@log:abc.def.ghi", "Trace" }
            };
            
            Assert.Equal(LogLevel.Fatal, settings.GetMinLogLevel("other"));
            Assert.Equal(LogLevel.Debug, settings.GetMinLogLevel(null));
            Assert.Equal(LogLevel.Debug, settings.GetMinLogLevel(String.Empty));
            Assert.Equal(LogLevel.Off, settings.GetMinLogLevel("abc"));
            Assert.Equal(LogLevel.Info, settings.GetMinLogLevel("abc.def"));
            Assert.Equal(LogLevel.Trace, settings.GetMinLogLevel("abc.def.ghi"));
            
            settings = new SettingsDictionary {
                { "@@log:abc.def.ghi", "Trace" },
                { "@@log:abc.def*", "Info" }, 
                { "@@log:abc*", "Off" }
            };
            
            Assert.Equal(LogLevel.Off, settings.GetMinLogLevel("abc"));
            Assert.Equal(LogLevel.Info, settings.GetMinLogLevel("abc.def"));
            Assert.Equal(LogLevel.Trace, settings.GetMinLogLevel("abc.def.ghi"));
        }

        [Theory]
        [InlineData("AWS_LAMBDA_FUNCTION_NAME", "my-function")]
        [InlineData("FUNCTIONS_WORKER_RUNTIME", "dotnet")]
        public void ReadFromEnvironmentalVariables_ServerlessEnvironment_EnablesProcessQueueOnCompletedRequest(string name, string value) {
            // Arrange
            var field = typeof(ExceptionlessConfigurationExtensions).GetField("_environmentVariables", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(field);
            var original = field.GetValue(null);

            try {
                field.SetValue(null, new Dictionary<string, string> { { name, value } });

                var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

                // Act
                config.ReadFromEnvironmentalVariables();

                // Assert
                Assert.True(config.ProcessQueueOnCompletedRequest);
            } finally {
                field.SetValue(null, original);
            }
        }

        [Fact]
        public void AddEventExclusion_WhenCallbackProvidedOrNull_IgnoresNullAndAppendsCallback() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            Func<Event, bool> callback = _ => true;

            // Act
            config.AddEventExclusion(null);
            config.AddEventExclusion(callback);

            // Assert
            Assert.Single(config.EventExclusions);
            Assert.Same(callback, config.EventExclusions.Single());
        }

        [Fact]
        public void AddPlugin_AndRemovePlugin_OrdersByPriorityReplacesKeyAndDisposesMaterialized() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            var highPriorityPlugin = new DisposableTestPlugin();
            var replacementPlugin = new DisposableTestPlugin();
            bool lazyFactoryInvoked = false;

            // Act
            config.AddPlugin("custom-low", 5000, _ => new DisposableTestPlugin());
            config.AddPlugin("custom-high", -100, _ => highPriorityPlugin);
            _ = config.Plugins.First(p => p.Key == "custom-high").Plugin; // materialize so Dispose is expected

            // Replace key — previous materialized plugin should be disposed
            config.AddPlugin("custom-high", -50, _ => replacementPlugin);

            // Register lazy plugin and remove it before materializing
            config.AddPlugin("custom-lazy", 10, _ => {
                lazyFactoryInvoked = true;
                return new DisposableTestPlugin();
            });
            config.RemovePlugin("custom-lazy");

            string[] orderedCustomKeys = config.Plugins
                .Where(p => p.Key.StartsWith("custom-", StringComparison.Ordinal))
                .Select(p => p.Key)
                .ToArray();

            // Assert
            Assert.True(highPriorityPlugin.Disposed);
            Assert.False(replacementPlugin.Disposed);
            Assert.False(lazyFactoryInvoked);
            Assert.Equal(new[] { "custom-high", "custom-low" }, orderedCustomKeys);

            // Remove remaining materialized plugin and verify disposal
            _ = config.Plugins.First(p => p.Key == "custom-high").Plugin;
            config.RemovePlugin("custom-high");
            Assert.True(replacementPlugin.Disposed);
        }

        [Fact]
        public void Changed_WhenHandlerThrows_DoesNotPropagateException() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            config.Changed += (_, _) => throw new InvalidOperationException("Handler failed");

            // Act
            config.ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest";

            // Assert
            Assert.Equal("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest", config.ApiKey);
        }

        [Fact]
        public void Constructor_WithDefaultResolver_InitializesExpectedDefaults() {
            // Arrange & Act
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Assert
            Assert.Equal("https://collector.exceptionless.io", config.ServerUrl);
            Assert.Equal("https://config.exceptionless.io", config.ConfigServerUrl);
            Assert.Equal("https://heartbeat.exceptionless.io", config.HeartbeatServerUrl);
            Assert.StartsWith("exceptionless/", config.UserAgent);
            Assert.Equal(50, config.SubmissionBatchSize);
            Assert.True(config.Enabled);
            Assert.Equal(TimeSpan.FromDays(7), config.QueueMaxAge);
            Assert.Equal(3, config.QueueMaxAttempts);
            Assert.True(config.IncludePrivateInformation);
            Assert.True(config.IncludeModules);
            Assert.False(config.SessionsEnabled);
            Assert.False(config.ProcessQueueOnCompletedRequest);
            Assert.NotEmpty(config.Plugins);
            Assert.Contains("__Restricted*", config.DataExclusions);
            Assert.Contains("Restricted*", config.DataExclusions);
        }

        [Fact]
        public void Constructor_WithNullResolver_ThrowsArgumentNullException() {
            // Arrange, Act & Assert
            Assert.Throws<ArgumentNullException>(() => new ExceptionlessConfiguration(null));
        }

        [Fact]
        public void DataExclusions_CombinesLocalAndServerSettingsExclusions() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act
            config.AddDataExclusions("Password", "Secret");
            config.AddDataExclusions(new[] { "ApiKey" });
            config.Settings[SettingsDictionary.KnownKeys.DataExclusions] = "Token, CreditCard";
            string[] exclusions = config.DataExclusions.ToArray();

            // Assert
            Assert.Contains("__Restricted*", exclusions);
            Assert.Contains("Restricted*", exclusions);
            Assert.Contains("Password", exclusions);
            Assert.Contains("Secret", exclusions);
            Assert.Contains("ApiKey", exclusions);
            Assert.Contains("Token", exclusions);
            Assert.Contains("CreditCard", exclusions);
        }

        [Fact]
        public void GetInstallId_WhenCalledMultipleTimes_ReturnsPersistentGuid() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act
            string first = config.GetInstallId();
            string second = config.GetInstallId();

            // Assert
            Assert.False(String.IsNullOrEmpty(first));
            Assert.Equal(first, second);
            Assert.True(Guid.TryParseExact(first, "N", out _));
        }

        [Theory]
        [InlineData(null, null)]
        [InlineData("", null)]
        [InlineData("1234567", null)]
        [InlineData("12345678", "12345678")]
        [InlineData("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest", "LhhP1C9g")]
        public void GetQueueName_ApiKeyVariants_ReturnsFirstEightCharsOrNull(string? apiKey, string? expected) {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = apiKey
            };

            // Act
            string queueName = config.GetQueueName();

            // Assert
            Assert.Equal(expected, queueName);
        }

        [Fact]
        public void IsValid_WhenPropertiesChange_RecomputesValidationResult() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            Assert.False(config.IsValid);

            // Act & Assert — valid once ApiKey is set
            config.ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest";
            Assert.True(config.IsValid);

            // Act & Assert — invalid when ConfigServerUrl is cleared
            config.ConfigServerUrl = String.Empty;
            Assert.False(config.IsValid);

            // Act & Assert — valid again once restored
            config.ConfigServerUrl = "https://config.exceptionless.io";
            Assert.True(config.IsValid);
        }

        [Fact]
        public void LockConfig_WhenConfigInvalid_DisablesConfigurationAndLocksUrls() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            Assert.True(config.Enabled);
            Assert.False(config.IsValid);

            // Act
            config.LockConfig();

            // Assert
            Assert.True(config.IsLocked);
            Assert.False(config.Enabled);
            Assert.Throws<ArgumentException>(() => config.ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest");
            Assert.Throws<ArgumentException>(() => config.ServerUrl = "https://example.com");
            Assert.Throws<ArgumentException>(() => config.ConfigServerUrl = "https://example.com");
            Assert.Throws<ArgumentException>(() => config.HeartbeatServerUrl = "https://example.com");
        }

#if NETSTANDARD
        [Fact]
        public void ReadFromConfiguration_WithNullArguments_ThrowsArgumentNullException() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            IConfiguration emptyConfig = new ConfigurationBuilder().Build();

            // Act & Assert
            Assert.Throws<ArgumentNullException>(() => ((ExceptionlessConfiguration)null).ReadFromConfiguration(emptyConfig));
            Assert.Throws<ArgumentNullException>(() => config.ReadFromConfiguration(null));
        }

        [Fact]
        public void ReadFromConfiguration_WithPopulatedSection_AppliesAllSupportedSettings() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            IConfiguration configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> {
                    ["Exceptionless:ApiKey"] = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest",
                    ["Exceptionless:ServerUrl"] = "https://selfhosted.example.com",
                    ["Exceptionless:Enabled"] = "false",
                    ["Exceptionless:QueueMaxAge"] = "2.00:00:00",
                    ["Exceptionless:QueueMaxAttempts"] = "5",
                    ["Exceptionless:IncludePrivateInformation"] = "false",
                    ["Exceptionless:ProcessQueueOnCompletedRequest"] = "true",
                    ["Exceptionless:DefaultTags:0"] = "tag1",
                    ["Exceptionless:DefaultTags:1"] = "tag2",
                    ["Exceptionless:DefaultData:Environment"] = "Staging",
                    ["Exceptionless:Settings:@@DataExclusions"] = "secret",
                    ["Exceptionless:Settings:CustomKey"] = "CustomValue"
                })
                .Build();

            // Act
            config.ReadFromConfiguration(configuration);

            // Assert
            Assert.Equal("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest", config.ApiKey);
            Assert.Equal("https://selfhosted.example.com", config.ServerUrl);
            Assert.False(config.Enabled);
            Assert.Equal(TimeSpan.FromDays(2), config.QueueMaxAge);
            Assert.Equal(5, config.QueueMaxAttempts);
            Assert.False(config.IncludePrivateInformation);
            Assert.True(config.ProcessQueueOnCompletedRequest);
            Assert.Contains("tag1", config.DefaultTags);
            Assert.Contains("tag2", config.DefaultTags);
            Assert.Equal("Staging", config.DefaultData["Environment"]);
            Assert.Equal("secret", config.Settings[SettingsDictionary.KnownKeys.DataExclusions]);
            Assert.Equal("CustomValue", config.Settings["CustomKey"]);
        }
#endif

        [Fact]
        public void ServerUrl_WhenUpdated_CascadesToConfigAndHeartbeatUrlsAndRaisesChanged() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            int changedCount = 0;
            config.Changed += (_, _) => changedCount++;

            // Act
            config.ServerUrl = "https://custom.exceptionless.local";
            config.ServerUrl = "https://custom.exceptionless.local"; // no-op when unchanged

            // Assert
            Assert.Equal("https://custom.exceptionless.local", config.ServerUrl);
            Assert.Equal("https://custom.exceptionless.local", config.ConfigServerUrl);
            Assert.Equal("https://custom.exceptionless.local", config.HeartbeatServerUrl);
            Assert.Equal(1, changedCount);
        }

        [Fact]
        public void SetDefaultMinLogLevel_WhenUnset_AddsGlobalRuleWithoutOverwritingExisting() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act
            config.SetDefaultMinLogLevel(LogLevel.Info);
            config.SetDefaultMinLogLevel(LogLevel.Error);

            // Assert
            Assert.Equal("Info", config.Settings["@@log:*"]);
            Assert.Equal(LogLevel.Info, config.Settings.GetMinLogLevel("AnyLogger"));
        }

        [Fact]
        public void SettingsManager_ApplySavedServerSettings_WhenApiKeyMissing_DoesNotModifySettings() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                Settings = {
                    ["LocalOnly"] = "value"
                }
            };

            // Act
            SettingsManager.ApplySavedServerSettings(null);
            SettingsManager.ApplySavedServerSettings(config);

            // Assert
            Assert.Single(config.Settings);
            Assert.Equal("value", config.Settings["LocalOnly"]);
        }

        [Fact]
        public async Task SettingsManager_CheckVersionAsync_WhenVersionNotNewer_SkipsUpdate() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest"
            };
            var submissionClient = new Mock<ISubmissionClient>();
            config.Resolver.Register<ISubmissionClient>(submissionClient.Object);

            // Act
            await SettingsManager.CheckVersionAsync(0, config);

            // Assert
            submissionClient.Verify(
                m => m.GetSettingsAsync(It.IsAny<ExceptionlessConfiguration>(), It.IsAny<int>(), It.IsAny<IJsonSerializer>()),
                Times.Never);
        }

        [Fact]
        public void SettingsManager_GetVersion_WhenConfigNullOrApiKeyMissing_ReturnsZero() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act & Assert
            Assert.Equal(0, SettingsManager.GetVersion(null));
            Assert.Equal(0, SettingsManager.GetVersion(config));

            config.ApiKey = "API_KEY_HERE";
            Assert.Equal(0, SettingsManager.GetVersion(config));
        }

        [Fact]
        public async Task SettingsManager_UpdateSettingsAsync_RemovesObsoleteServerSettingsAndUpdatesVersion() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest",
                Settings = {
                    ["LocalOnly"] = "keep"
                }
            };

            var submissionClient = new Mock<ISubmissionClient>();
            submissionClient.Setup(m => m.GetSettingsAsync(config, 0, It.IsAny<IJsonSerializer>()))
                .ReturnsAsync(() => new SettingsResponse(true, new SettingsDictionary {
                    { "ServerKey1", "v1" },
                    { "ServerKeyToRemove", "old" },
                    { "@@log:*", "Info" }
                }, 1));
            submissionClient.Setup(m => m.GetSettingsAsync(config, 1, It.IsAny<IJsonSerializer>()))
                .ReturnsAsync(() => new SettingsResponse(true, new SettingsDictionary {
                    { "ServerKey1", "v2" },
                    { "@@log:*", "Error" }
                }, 2));
            config.Resolver.Register<ISubmissionClient>(submissionClient.Object);

            // Act
            await SettingsManager.UpdateSettingsAsync(config);
            Assert.Equal(1, SettingsManager.GetVersion(config));
            Assert.Equal("old", config.Settings["ServerKeyToRemove"]);
            Assert.Equal(LogLevel.Info, config.Settings.GetMinLogLevel("AnySource"));

            await SettingsManager.UpdateSettingsAsync(config);

            // Assert
            Assert.Equal(2, SettingsManager.GetVersion(config));
            Assert.Equal("keep", config.Settings["LocalOnly"]);
            Assert.Equal("v2", config.Settings["ServerKey1"]);
            Assert.False(config.Settings.ContainsKey("ServerKeyToRemove"));
            Assert.Equal(LogLevel.Error, config.Settings.GetMinLogLevel("AnySource"));
        }

        [Fact]
        public async Task SettingsManager_UpdateSettingsAsync_WhenConfigInvalidOrDisabled_SkipsRequest() {
            // Arrange
            var submissionClient = new Mock<ISubmissionClient>();
            var invalidConfig = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            invalidConfig.Resolver.Register<ISubmissionClient>(submissionClient.Object);

            var disabledConfig = new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest",
                Enabled = false
            };
            disabledConfig.Resolver.Register<ISubmissionClient>(submissionClient.Object);

            // Act
            await SettingsManager.UpdateSettingsAsync(null);
            await SettingsManager.UpdateSettingsAsync(invalidConfig);
            await SettingsManager.UpdateSettingsAsync(disabledConfig);

            // Assert
            submissionClient.Verify(
                m => m.GetSettingsAsync(It.IsAny<ExceptionlessConfiguration>(), It.IsAny<int>(), It.IsAny<IJsonSerializer>()),
                Times.Never);
        }

        [Fact]
        public async Task SettingsManager_UpdateSettingsAsync_WhenResponseFailsOrSettingsNull_PreservesExistingSettings() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest",
                Settings = {
                    ["Existing"] = "1"
                }
            };

            var submissionClient = new Mock<ISubmissionClient>();
            submissionClient.SetupSequence(m => m.GetSettingsAsync(config, 0, It.IsAny<IJsonSerializer>()))
                .ReturnsAsync(new SettingsResponse(false, message: "Server unavailable"))
                .ReturnsAsync(new SettingsResponse(true, settings: null, settingsVersion: 5));
            config.Resolver.Register<ISubmissionClient>(submissionClient.Object);

            // Act
            await SettingsManager.UpdateSettingsAsync(config);
            await SettingsManager.UpdateSettingsAsync(config);

            // Assert
            Assert.Equal(0, SettingsManager.GetVersion(config));
            Assert.Single(config.Settings);
            Assert.Equal("1", config.Settings["Existing"]);
        }

        [Fact]
        public void SetUserIdentity_Overloads_SetsAndClearsDefaultUserInfo() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act & Assert — string identity overload
            config.SetUserIdentity("user-1");
            var info1 = Assert.IsType<UserInfo>(config.DefaultData[Event.KnownDataKeys.UserInfo]);
            Assert.Equal("user-1", info1.Identity);
            Assert.Null(info1.Name);

            // Act & Assert — identity + name overload
            config.SetUserIdentity("user-2", "Jane Doe");
            var info2 = Assert.IsType<UserInfo>(config.DefaultData[Event.KnownDataKeys.UserInfo]);
            Assert.Equal("user-2", info2.Identity);
            Assert.Equal("Jane Doe", info2.Name);

            // Act & Assert — blank clears UserInfo
            config.SetUserIdentity("   ", null);
            Assert.False(config.DefaultData.ContainsKey(Event.KnownDataKeys.UserInfo));

            // Act & Assert — UserInfo overload sets and null clears
            var explicitUser = new UserInfo("user-3", "John Doe");
            config.SetUserIdentity(explicitUser);
            Assert.Same(explicitUser, config.DefaultData[Event.KnownDataKeys.UserInfo]);

            config.SetUserIdentity((UserInfo?)null);
            Assert.False(config.DefaultData.ContainsKey(Event.KnownDataKeys.UserInfo));
        }

        [Fact]
        public void SetVersion_StringAndVersionOverloads_SetsVersionAndIgnoresNullOrEmpty() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act & Assert — null/empty ignored
            config.SetVersion((string)null);
            config.SetVersion(String.Empty);
            config.SetVersion((Version)null);
            Assert.False(config.DefaultData.ContainsKey(Event.KnownDataKeys.Version));

            // Act & Assert — string overload
            config.SetVersion("2.0.0-beta");
            Assert.Equal("2.0.0-beta", config.DefaultData[Event.KnownDataKeys.Version]);

            // Act & Assert — Version overload
            config.SetVersion(new Version(3, 4, 5));
            Assert.Equal("3.4.5", config.DefaultData[Event.KnownDataKeys.Version]);
        }

        [Fact]
        public void SubmissionBatchSize_WhenZeroOrNegative_RetainsPreviousValue() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act
            config.SubmissionBatchSize = 25;
            config.SubmissionBatchSize = 0;
            config.SubmissionBatchSize = -10;

            // Assert
            Assert.Equal(25, config.SubmissionBatchSize);
        }

        [Fact]
        public void UpdateSettingsWhenIdleInterval_ClampsBelowMinimumAndDisablesAtOrBelowZero() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act & Assert — below 2 minutes clamps to 2 minutes
            config.UpdateSettingsWhenIdleInterval = TimeSpan.FromSeconds(30);
            Assert.Equal(TimeSpan.FromMinutes(2), config.UpdateSettingsWhenIdleInterval);

            // Act & Assert — zero or negative maps to -1ms (disabled)
            config.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
            Assert.Equal(TimeSpan.FromMilliseconds(-1), config.UpdateSettingsWhenIdleInterval);

            // Act & Assert — valid >= 2 minutes preserved
            config.UpdateSettingsWhenIdleInterval = TimeSpan.FromMinutes(5);
            Assert.Equal(TimeSpan.FromMinutes(5), config.UpdateSettingsWhenIdleInterval);

            // Act & Assert — null preserved
            config.UpdateSettingsWhenIdleInterval = null;
            Assert.Null(config.UpdateSettingsWhenIdleInterval);
        }

        [Fact]
        public void UserAgentBotPatterns_CombinesLocalAndServerSettingsPatterns() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act
            config.AddUserAgentBotPatterns("*CustomBot*");
            config.AddUserAgentBotPatterns(new[] { "*Crawler*" });
            config.Settings[SettingsDictionary.KnownKeys.UserAgentBotPatterns] = "*Googlebot*, *Bingbot*";
            string[] patterns = config.UserAgentBotPatterns.ToArray();

            // Assert
            Assert.Contains("*CustomBot*", patterns);
            Assert.Contains("*Crawler*", patterns);
            Assert.Contains("*Googlebot*", patterns);
            Assert.Contains("*Bingbot*", patterns);
        }

        [Fact]
        public void UseReferenceIds_RegistersReferenceIdPlugin() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());
            config.RemovePlugin<ReferenceIdPlugin>();

            // Act
            config.UseReferenceIds();

            // Assert
            Assert.Contains(config.Plugins, p => p.Key == typeof(ReferenceIdPlugin).FullName);
        }

        [Fact]
        public void UseSessions_ConfiguresSessionsEnabledAndExpectedPlugins() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault());

            // Act & Assert — with heartbeats and session id management
            config.UseSessions(sendHeartbeats: true, heartbeatInterval: TimeSpan.FromMinutes(2), useSessionIdManagement: true);
            Assert.True(config.SessionsEnabled);
            Assert.Contains(config.Plugins, p => p.Key == typeof(HeartbeatPlugin).FullName);
            Assert.Contains(config.Plugins, p => p.Key == typeof(SessionIdManagementPlugin).FullName);

            // Act & Assert — disabling heartbeats removes HeartbeatPlugin
            config.UseSessions(sendHeartbeats: false);
            Assert.True(config.SessionsEnabled);
            Assert.DoesNotContain(config.Plugins, p => p.Key == typeof(HeartbeatPlugin).FullName);
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("", false)]
        [InlineData("   ", false)]
        [InlineData("API_KEY_HERE", false)]
        [InlineData("short", false)]
        [InlineData("has space 12345", false)]
        [InlineData("1234567890", true)]
        [InlineData("LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest", true)]
        public void Validate_ApiKeyVariants_ReturnsExpectedValidity(string? apiKey, bool expectedValid) {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = apiKey
            };

            // Act
            ExceptionlessConfiguration.ValidationResult result = config.Validate();

            // Assert
            Assert.Equal(expectedValid, result.IsValid);
            if (!expectedValid)
                Assert.NotEmpty(result.Messages);
        }

        [Fact]
        public void Validate_WhenServerUrlsMissing_ReportsAllMissingUrls() {
            // Arrange
            var config = new ExceptionlessConfiguration(DependencyResolver.CreateDefault()) {
                ApiKey = "LhhP1C9gijpSKCslHHCvwdSIz298twx271nTest",
                ServerUrl = String.Empty
            };

            // Act
            ExceptionlessConfiguration.ValidationResult result = config.Validate();

            // Assert
            Assert.False(result.IsValid);
            Assert.Contains(result.Messages, m => m.Contains("ServerUrl"));
            Assert.Contains(result.Messages, m => m.Contains("ConfigServerUrl"));
            Assert.Contains(result.Messages, m => m.Contains("HeartbeatServerUrl"));
        }

        private sealed class DisposableTestPlugin : IEventPlugin, IDisposable {
            public bool Disposed { get; private set; }
            public void Run(EventPluginContext context) { }
            public void Dispose() => Disposed = true;
        }
    }
}
