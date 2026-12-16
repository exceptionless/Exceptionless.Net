using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Exceptionless.Extensions;
using Exceptionless.Logging;
using Exceptionless.Models.Collections;

namespace Exceptionless.Models {
    public class SettingsDictionary : ObservableDictionary<string, string> {
        public SettingsDictionary() : base(StringComparer.OrdinalIgnoreCase) {}

        public SettingsDictionary(IEnumerable<KeyValuePair<string, string>> values) : base(StringComparer.OrdinalIgnoreCase) {
            foreach (var kvp in values)
                Add(kvp.Key, kvp.Value);
        }

        public string GetString(string name) {
            return GetString(name, String.Empty);
        }

        public string GetString(string name, string @default) {
            if (name != null && TryGetValue(name, out string value))
                return value;

            return @default;
        }

        public bool GetBoolean(string name) {
            return GetBoolean(name, false);
        }

        public bool GetBoolean(string name, bool @default) {
            if (String.IsNullOrWhiteSpace(name) || !TryGetValue(name, out string temp))
                return @default;

            if (String.IsNullOrEmpty(temp))
                return @default;

            return temp.ToBoolean(@default);
        }

        public int GetInt32(string name) {
            return GetInt32(name, 0);
        }

        public int GetInt32(string name, int @default) {
            string temp = null;

            bool result = name != null && TryGetValue(name, out temp);
            if (!result)
                return @default;

            result = int.TryParse(temp, out int value);
            return result ? value : @default;
        }

        public long GetInt64(string name) {
            return GetInt64(name, 0L);
        }

        public long GetInt64(string name, long @default) {
            string temp = null;

            bool result = name != null && TryGetValue(name, out temp);
            if (!result)
                return @default;

            result = long.TryParse(temp, out long value);
            return result ? value : @default;
        }

        public double GetDouble(string name, double @default = 0d) {
            string temp = null;

            bool result = name != null && TryGetValue(name, out temp);
            if (!result)
                return @default;

            result = double.TryParse(temp, out double value);
            return result ? value : @default;
        }

        public DateTime GetDateTime(string name) {
            return GetDateTime(name, DateTime.MinValue);
        }

        public DateTime GetDateTime(string name, DateTime @default) {
            string temp = null;

            bool result = name != null && TryGetValue(name, out temp);
            if (!result)
                return @default;

            result = DateTime.TryParse(temp, out var value);
            return result ? value : @default;
        }

        public DateTimeOffset GetDateTimeOffset(string name) {
            return GetDateTimeOffset(name, DateTimeOffset.MinValue);
        }

        public DateTimeOffset GetDateTimeOffset(string name, DateTimeOffset @default) {
            string temp = null;

            bool result = name != null && TryGetValue(name, out temp);
            if (!result)
                return @default;

            result = DateTimeOffset.TryParse(temp, out var value);
            return result ? value : @default;
        }

        public Guid GetGuid(string name) {
            return GetGuid(name, Guid.Empty);
        }

        public Guid GetGuid(string name, Guid @default) {
            string temp = null;

            bool result = name != null && TryGetValue(name, out temp);
            return result ? new Guid(temp) : @default;
        }

        public IEnumerable<string> GetStringCollection(string name) {
            return GetStringCollection(name, null);
        }

        public IEnumerable<string> GetStringCollection(string name, string @default) {
            string value = GetString(name, @default);

            if (String.IsNullOrEmpty(value))
                return Array.Empty<string>();

            string[] values = value.Split(new[] { ",", ";", Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);

            for (int i = 0; i < values.Length; i++)
                values[i] = values[i].Trim();

            var list = new List<string>(values);
            return list;
        }

        private const int MaxCachedSourcesPerType = 4096;
        private long _version;
        private TypeSettingsIndex _typeSettingsIndex;

        protected override void OnChanged(ChangedEventArgs<KeyValuePair<string, string>> args) {
            if (args.Action == ChangedAction.Clear || IsTypeSourceSettingKey(args.Item.Key))
                InvalidateTypeSettingsIndex();

            base.OnChanged(args);
        }

        private static bool IsTypeSourceSettingKey(string key) {
            return key != null && key.Length >= 3 && key[0] == '@' && key[1] == '@' && key.IndexOf(':', 2) >= 2;
        }

        private void InvalidateTypeSettingsIndex() {
            Interlocked.Increment(ref _version);
            Interlocked.Exchange(ref _typeSettingsIndex, null);
        }

        public LogLevel GetMinLogLevel(string source) {
            if (source == null)
                source = String.Empty;

            TypeSettingsIndex index = GetOrBuildTypeSettingsIndex();
            TypeRules logRules = index.LogRules;
            if (logRules == null)
                return LogLevel.Warn;

            return logRules.GetMinLogLevel(source);
        }

        public bool GetTypeAndSourceEnabled(string type, string source) {
            if (type == null)
                return true;

            TypeSettingsIndex index = GetOrBuildTypeSettingsIndex();
            if (index.ByType.Count == 0)
                return true;

            if (index.ByType.TryGetValue(type, out TypeRules rules))
                return rules.GetEnabled(source);

            if (index.HasMultiColonKeys && type.IndexOf(':') >= 0)
                return GetMultiColonTypeAndSourceEnabled(type, source);

            return true;
        }

        private bool GetMultiColonTypeAndSourceEnabled(string type, string source) {
            string prefix = "@@" + type + ":";
            TypeRulesBuilder builder = null;

            foreach (var kvp in this) {
                if (kvp.Key != null && kvp.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    if (builder == null)
                        builder = new TypeRulesBuilder();

                    builder.Add(kvp.Key.Substring(prefix.Length), kvp.Value);
                }
            }

            return builder == null || builder.Build().GetEnabled(source);
        }

        private TypeSettingsIndex GetOrBuildTypeSettingsIndex() {
            TypeSettingsIndex index = Volatile.Read(ref _typeSettingsIndex);
            if (index != null)
                return index;

            long version = Volatile.Read(ref _version);
            TypeSettingsIndex built = BuildTypeSettingsIndex();

            if (Volatile.Read(ref _version) == version) {
                TypeSettingsIndex existing = Interlocked.CompareExchange(ref _typeSettingsIndex, built, null);
                if (existing != null)
                    return existing;

                if (Volatile.Read(ref _version) != version)
                    Interlocked.CompareExchange(ref _typeSettingsIndex, null, built);
            }

            return built;
        }

        private TypeSettingsIndex BuildTypeSettingsIndex() {
            Dictionary<string, TypeRulesBuilder> builders = null;
            bool hasMultiColonKeys = false;

            foreach (var kvp in this) {
                string key = kvp.Key;
                if (!IsTypeSourceSettingKey(key))
                    continue;

                int colonIndex = key.IndexOf(':', 2);
                if (!hasMultiColonKeys && key.IndexOf(':', colonIndex + 1) >= 0)
                    hasMultiColonKeys = true;

                string type = key.Substring(2, colonIndex - 2);
                string sourcePattern = key.Substring(colonIndex + 1);

                if (builders == null)
                    builders = new Dictionary<string, TypeRulesBuilder>(StringComparer.OrdinalIgnoreCase);

                if (!builders.TryGetValue(type, out TypeRulesBuilder builder)) {
                    builder = new TypeRulesBuilder();
                    builders.Add(type, builder);
                }

                builder.Add(sourcePattern, kvp.Value);
            }

            if (builders == null)
                return TypeSettingsIndex.Empty;

            var byType = new Dictionary<string, TypeRules>(builders.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in builders)
                byType.Add(kvp.Key, kvp.Value.Build());

            byType.TryGetValue(Event.KnownTypes.Log, out TypeRules logRules);
            return new TypeSettingsIndex(byType, logRules, hasMultiColonKeys);
        }

        private sealed class TypeSettingsIndex {
            public static readonly TypeSettingsIndex Empty = new TypeSettingsIndex(new Dictionary<string, TypeRules>(0, StringComparer.OrdinalIgnoreCase), null, false);

            public Dictionary<string, TypeRules> ByType { get; }
            public TypeRules LogRules { get; }
            public bool HasMultiColonKeys { get; }

            public TypeSettingsIndex(Dictionary<string, TypeRules> byType, TypeRules logRules, bool hasMultiColonKeys) {
                ByType = byType;
                LogRules = logRules;
                HasMultiColonKeys = hasMultiColonKeys;
            }
        }

        private sealed class TypeRulesBuilder {
            private readonly Dictionary<string, string> _exactRules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private List<WildcardRule> _wildcards;

            public void Add(string sourcePattern, string value) {
                _exactRules[sourcePattern] = value;

                if (sourcePattern.Length > 0 && (sourcePattern[0] == '*' || sourcePattern[sourcePattern.Length - 1] == '*')) {
                    if (_wildcards == null)
                        _wildcards = new List<WildcardRule>();

                    _wildcards.Add(new WildcardRule(sourcePattern, value));
                }
            }

            public TypeRules Build() {
                WildcardRule[] wildcardArray;
                if (_wildcards == null) {
                    wildcardArray = Array.Empty<WildcardRule>();
                } else {
                    wildcardArray = _wildcards.ToArray();
                    if (wildcardArray.Length > 1) {
                        Array.Sort(wildcardArray, static (a, b) => {
                            int lengthComparison = b.Pattern.Length.CompareTo(a.Pattern.Length);
                            return lengthComparison != 0 ? lengthComparison : String.Compare(b.Pattern, a.Pattern, StringComparison.Ordinal);
                        });
                    }
                }

                return new TypeRules(_exactRules, wildcardArray);
            }
        }

        private sealed class TypeRules {
            private readonly Dictionary<string, string> _exactRules;
            private readonly WildcardRule[] _wildcardRules;
            private ConcurrentDictionary<string, LogLevel> _logLevelCache;
            private int _logLevelCacheCount;
            private ConcurrentDictionary<string, bool> _enabledCache;
            private int _enabledCacheCount;
            private int _nullEnabledState; // 0 = unset, 1 = false, 2 = true

            public TypeRules(Dictionary<string, string> exactRules, WildcardRule[] wildcardRules) {
                _exactRules = exactRules;
                _wildcardRules = wildcardRules;
            }

            public LogLevel GetMinLogLevel(string source) {
                if (_wildcardRules.Length == 0) {
                    return _exactRules.TryGetValue(source, out string exactSetting)
                        ? (exactSetting == null ? LogLevel.Trace : LogLevel.FromString(exactSetting))
                        : LogLevel.Warn;
                }

                ConcurrentDictionary<string, LogLevel> cache = Volatile.Read(ref _logLevelCache);
                if (cache != null && cache.TryGetValue(source, out LogLevel cached))
                    return cached;

                LogLevel resolved = TryGetSetting(source, out string setting)
                    ? (setting == null ? LogLevel.Trace : LogLevel.FromString(setting))
                    : LogLevel.Warn;

                if (Volatile.Read(ref _logLevelCacheCount) < MaxCachedSourcesPerType) {
                    if (cache == null) {
                        var created = new ConcurrentDictionary<string, LogLevel>(StringComparer.OrdinalIgnoreCase);
                        cache = Interlocked.CompareExchange(ref _logLevelCache, created, null) ?? created;
                    }

                    if (cache.TryAdd(source, resolved))
                        Interlocked.Increment(ref _logLevelCacheCount);
                }

                return resolved;
            }

            public bool GetEnabled(string source) {
                if (_wildcardRules.Length == 0)
                    return !_exactRules.TryGetValue(source ?? String.Empty, out string exactSetting) || exactSetting.ToBoolean(true);

                if (source == null) {
                    int nullState = Volatile.Read(ref _nullEnabledState);
                    if (nullState != 0)
                        return nullState == 2;

                    bool nullResolved = !TryGetSetting(null, out string nullSetting) || nullSetting.ToBoolean(true);
                    Volatile.Write(ref _nullEnabledState, nullResolved ? 2 : 1);
                    return nullResolved;
                }

                ConcurrentDictionary<string, bool> cache = Volatile.Read(ref _enabledCache);
                if (cache != null && cache.TryGetValue(source, out bool cached))
                    return cached;

                bool resolved = !TryGetSetting(source, out string setting) || setting.ToBoolean(true);

                if (Volatile.Read(ref _enabledCacheCount) < MaxCachedSourcesPerType) {
                    if (cache == null) {
                        var created = new ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                        cache = Interlocked.CompareExchange(ref _enabledCache, created, null) ?? created;
                    }

                    if (cache.TryAdd(source, resolved))
                        Interlocked.Increment(ref _enabledCacheCount);
                }

                return resolved;
            }

            private bool TryGetSetting(string source, out string value) {
                if (_exactRules.TryGetValue(source ?? String.Empty, out value))
                    return true;

                for (int i = 0; i < _wildcardRules.Length; i++) {
                    if (_wildcardRules[i].IsMatch(source)) {
                        value = _wildcardRules[i].SettingValue;
                        return true;
                    }
                }

                value = null;
                return false;
            }
        }

        private enum WildcardMatchKind : byte {
            Any,
            StartsWith,
            EndsWith,
            Contains
        }

        private readonly struct WildcardRule {
            public readonly string Pattern;
            public readonly string MatchValue;
            public readonly string SettingValue;
            public readonly WildcardMatchKind MatchKind;

            public WildcardRule(string pattern, string settingValue) {
                Pattern = pattern;
                SettingValue = settingValue;

                if (pattern.Equals("*", StringComparison.Ordinal)) {
                    MatchKind = WildcardMatchKind.Any;
                    MatchValue = String.Empty;
                    return;
                }

                bool startsWithWildcard = pattern.Length > 0 && pattern[0] == '*';
                int start = startsWithWildcard ? 1 : 0;
                int length = pattern.Length - start;
                bool endsWithWildcard = length > 0 && pattern[start + length - 1] == '*';
                if (endsWithWildcard)
                    length--;

                MatchValue = pattern.Substring(start, length);
                if (startsWithWildcard && endsWithWildcard)
                    MatchKind = WildcardMatchKind.Contains;
                else if (startsWithWildcard)
                    MatchKind = WildcardMatchKind.EndsWith;
                else
                    MatchKind = WildcardMatchKind.StartsWith;
            }

            public bool IsMatch(string source) {
                if (MatchKind == WildcardMatchKind.Any)
                    return true;

                if (source == null)
                    return false;

                switch (MatchKind) {
                    case WildcardMatchKind.StartsWith:
                        return source.StartsWith(MatchValue, StringComparison.OrdinalIgnoreCase);
                    case WildcardMatchKind.EndsWith:
                        return source.EndsWith(MatchValue, StringComparison.OrdinalIgnoreCase);
                    case WildcardMatchKind.Contains:
                        return source.IndexOf(MatchValue, StringComparison.OrdinalIgnoreCase) >= 0;
                    default:
                        return false;
                }
            }
        }

        public void Apply(IEnumerable<KeyValuePair<string, string>> values) {
            if (values == null)
                return;

            foreach (var v in values) {
                if (v.Key == null)
                    continue;

                if (!TryGetValue(v.Key, out string temp) || v.Value != temp)
                    this[v.Key] = v.Value;
            }
        }

        public static class KnownKeys {
            public const string DataExclusions = "@@DataExclusions";
            public const string UserAgentBotPatterns = "@@UserAgentBotPatterns";
            public const string LogLevelPrefix = "@@log:";
        }
    }
}