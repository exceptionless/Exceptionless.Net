using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Exceptionless.Models {
    public class DataDictionary : Dictionary<string, object> {
        private static readonly object _rawJsonMarker = new object();
        private ConditionalWeakTable<string, object> _rawJsonValues;

        public DataDictionary() : base(StringComparer.OrdinalIgnoreCase) {}

        public DataDictionary(IEnumerable<KeyValuePair<string, object>> values) : base(StringComparer.OrdinalIgnoreCase) {
            foreach (var kvp in values)
                Add(kvp.Key, kvp.Value);
        }

        public object GetValueOrDefault(string key) {
            return TryGetValue(key, out object value) ? value : null;
        }

        public object GetValueOrDefault(string key, object defaultValue) {
            return TryGetValue(key, out object value) ? value : defaultValue;
        }

        public object GetValueOrDefault(string key, Func<object> defaultValueProvider) {
            return TryGetValue(key, out object value) ? value : defaultValueProvider();
        }

        public string GetString(string name) {
            return GetString(name, String.Empty);
        }

        public string GetString(string name, string @default) {
            if (!TryGetValue(name, out object value))
                return @default;

            if (value is string)
                return (string)value;
                
            return String.Empty;
        }

        internal bool IsRawJson(object value) {
            return value is string text && _rawJsonValues?.TryGetValue(text, out _) == true;
        }

        internal void SetRawJson(string key, string value) {
            base[key] = value;
            if (value != null) {
                // Preserve the identity of decoded strings without retaining replaced or removed values.
                _rawJsonValues ??= new ConditionalWeakTable<string, object>();
                _rawJsonValues.GetValue(value, _ => _rawJsonMarker);
            }
        }
    }
}
