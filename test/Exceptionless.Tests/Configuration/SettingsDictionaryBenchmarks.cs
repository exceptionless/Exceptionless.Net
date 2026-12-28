using System;
using BenchmarkDotNet.Attributes;
using Exceptionless.Logging;
using Exceptionless.Models;

namespace Exceptionless.Tests.Configuration {
    [MemoryDiagnoser]
    public class SettingsDictionaryBenchmarks {
        private SettingsDictionary _emptySettings;
        private SettingsDictionary _logOnlySettings;
        private SettingsDictionary _richSettings;
        private string[] _uniqueUrls;
        private int _urlIndex;

        [GlobalSetup]
        public void Setup() {
            _emptySettings = new SettingsDictionary();

            _logOnlySettings = new SettingsDictionary {
                { "@@log:*", "Info" },
                { "@@log:Source1", "Trace" },
                { "@@log:MyApp.Services.*", "Debug" },
                { "@@log:MyApp.Services.Auth*", "Warn" }
            };

            _richSettings = new SettingsDictionary {
                { "@@log:*", "Info" },
                { "@@log:Source1", "Trace" },
                { "@@log:MyApp.Services.*", "Debug" },
                { "@@log:MyApp.Services.Auth*", "Warn" },
                { "@@error:System.OperationCanceledException", "false" },
                { "@@error:*.CustomIgnoredException", "false" },
                { "@@error:MyApp.Transient*", "false" },
                { "@@404:*.php", "false" },
                { "@@404:/wp-admin*", "false" },
                { "@@usage:Heartbeat", "false" },
                { "@@DataExclusions", "password,secret" }
            };

            _uniqueUrls = new string[8192];
            for (int i = 0; i < _uniqueUrls.Length; i++)
                _uniqueUrls[i] = $"/api/items/{i}/details";

            // Warm steady-state caches
            _ = _richSettings.GetMinLogLevel("Source1");
            _ = _richSettings.GetMinLogLevel("MyApp.Services.Billing");
            _ = _richSettings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.OperationCanceledException");
            _ = _richSettings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "MyApp.CustomIgnoredException");
            _ = _richSettings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.NullReferenceException");
        }

        [Benchmark]
        public LogLevel GetMinLogLevel_NoLogSettings() {
            return _emptySettings.GetMinLogLevel("MyApp.OrdersService");
        }

        [Benchmark]
        public LogLevel GetMinLogLevel_CachedExactMatch() {
            return _richSettings.GetMinLogLevel("Source1");
        }

        [Benchmark]
        public LogLevel GetMinLogLevel_CachedWildcardMatch() {
            return _richSettings.GetMinLogLevel("MyApp.Services.Billing");
        }

        [Benchmark]
        public bool GetTypeAndSourceEnabled_EmptySettings() {
            return _emptySettings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.NullReferenceException");
        }

        [Benchmark]
        public bool GetTypeAndSourceEnabled_NoRulesForType() {
            return _logOnlySettings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.NullReferenceException");
        }

        [Benchmark]
        public bool GetTypeAndSourceEnabled_ExactOnlyType() {
            return _richSettings.GetTypeAndSourceEnabled(Event.KnownTypes.FeatureUsage, "Heartbeat");
        }

        [Benchmark]
        public bool GetTypeAndSourceEnabled_ExactMatch() {
            return _richSettings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.OperationCanceledException");
        }

        [Benchmark]
        public bool GetTypeAndSourceEnabled_WildcardMatch() {
            return _richSettings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "MyApp.CustomIgnoredException");
        }

        [Benchmark]
        public bool GetTypeAndSourceEnabled_WildcardMiss() {
            return _richSettings.GetTypeAndSourceEnabled(Event.KnownTypes.Error, "System.NullReferenceException");
        }

        [Benchmark]
        public bool GetTypeAndSourceEnabled_HighCardinality404Urls() {
            string url = _uniqueUrls[_urlIndex++ & 8191];
            return _richSettings.GetTypeAndSourceEnabled(Event.KnownTypes.NotFound, url);
        }
    }
}
