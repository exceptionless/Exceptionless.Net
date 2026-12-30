using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Exceptionless.Extensions;
using Exceptionless.Json;

namespace Exceptionless.Serializer {
    public class DefaultJsonSerializer : IJsonSerializer, IStorageSerializer {
        // System.Text.Json fails on values nested 64 levels deep, so stop one level earlier.
        private const int MaxSupportedDepth = 63;

        private readonly JsonSerializerOptions _serializerOptions;

        public DefaultJsonSerializer() {
            var typeInfoResolver = new DefaultJsonTypeInfoResolver();
            typeInfoResolver.Modifiers.Add(RemoveLegacyIgnoredMembers);

            _serializerOptions = new JsonSerializerOptions {
                DefaultIgnoreCondition = JsonIgnoreCondition.Never,
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                PropertyNameCaseInsensitive = true,
                IncludeFields = true,
                NumberHandling = JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.AllowNamedFloatingPointLiterals,
                TypeInfoResolver = typeInfoResolver
            };

            _serializerOptions.Converters.Add(new JsonStringEnumConverter());
            _serializerOptions.Converters.Add(new DataDictionaryConverter());
            _serializerOptions.Converters.Add(new SettingsDictionaryConverter());
        }

        private static void RemoveLegacyIgnoredMembers(JsonTypeInfo typeInfo) {
            if (typeInfo.Kind is not JsonTypeInfoKind.Object)
                return;

            bool isDataContract = IsDataContract(typeInfo.Type);
            for (int index = typeInfo.Properties.Count - 1; index >= 0; index--) {
                if (IsLegacyIgnoredMember(typeInfo.Properties[index].AttributeProvider, isDataContract))
                    typeInfo.Properties.RemoveAt(index);
            }
        }

        private static bool IsLegacyIgnoredMember(ICustomAttributeProvider member, bool isDataContract) {
            if (member == null)
                return false;

            return member.IsDefined(typeof(ExceptionlessIgnoreAttribute), inherit: true)
                || member.IsDefined(typeof(IgnoreDataMemberAttribute), inherit: true)
                || member is FieldInfo { IsNotSerialized: true }
                || (isDataContract && !member.IsDefined(typeof(DataMemberAttribute), inherit: true));
        }

        private static bool IsDataContract(Type type) {
            for (var current = type; current != null; current = current.BaseType) {
                if (current.IsDefined(typeof(DataContractAttribute), inherit: false))
                    return true;
            }

            return false;
        }

        public virtual void Serialize<T>(T data, Stream outputStream) {
            if (GetType() != typeof(DefaultJsonSerializer)) {
                using (var writer = new StreamWriter(outputStream, new UTF8Encoding(false, true), 1024, true)) {
                    writer.Write(Serialize(data));
                }

                return;
            }

            if (data == null)
                return;

            // Finish the JSON before touching the stream, so a serialization error can't leave a partial file behind.
            using (var buffer = new System.IO.MemoryStream()) {
                using (var writer = new Utf8JsonWriter(buffer)) {
                    WriteValue(writer, null, data, data.GetType(), null, false, 10, 0, true, new Stack<object>());
                }

                buffer.WriteTo(outputStream);
            }
        }

        public virtual T Deserialize<T>(Stream inputStream) {
            using (var reader = new StreamReader(inputStream, Encoding.UTF8, true, 1024, true)) {
                return (T)Deserialize(reader.ReadToEnd(), typeof(T));
            }
        }

        public virtual string Serialize(object model, string[] exclusions = null, int maxDepth = 10, bool continueOnSerializationError = true) {
            if (model == null)
                return null;

            if (maxDepth < 1 || maxDepth > MaxSupportedDepth)
                maxDepth = MaxSupportedDepth;

            bool hasExclusions = exclusions != null && exclusions.Length > 0;

            try {
                using (var stream = new System.IO.MemoryStream()) {
                    using (var writer = new Utf8JsonWriter(stream)) {
                        WriteValue(writer, null, model, model.GetType(), exclusions, hasExclusions, maxDepth, 0, continueOnSerializationError, new Stack<object>());
                    }

                    return Encoding.UTF8.GetString(stream.ToArray());
                }
            } catch (Exception) when (continueOnSerializationError) {
                return null;
            }
        }

        /// <summary>
        /// Writes a value, preceded by its property name when it has one. Everything that depends on the value's type runs
        /// before the first token is written, so a value that cannot be serialized leaves the JSON valid.
        /// </summary>
        private void WriteValue(Utf8JsonWriter writer, string name, object value, Type type, string[] exclusions, bool hasExclusions, int maxDepth, int currentDepth, bool continueOnSerializationError, Stack<object> ancestors) {
            if (value == null) {
                WriteName(writer, name);
                writer.WriteNullValue();
                return;
            }

            // For primitive-like types, serialize directly
            if (IsPrimitiveType(type)) {
                WriteName(writer, name);
                JsonSerializer.Serialize(writer, value, type, _serializerOptions);
                return;
            }

            if (value is JsonElement element) {
                if (IsStructuredJson(element) && currentDepth >= maxDepth)
                    return;

                WriteName(writer, name);
                WriteJsonElement(writer, element, exclusions, hasExclusions, maxDepth, currentDepth);
                return;
            }

            // Check if we're past max depth for complex types
            if (currentDepth >= maxDepth)
                return;

            ancestors.Push(value);
            try {
                WriteComplexValue(writer, name, value, type, exclusions, hasExclusions, maxDepth, currentDepth, continueOnSerializationError, ancestors);
            } finally {
                ancestors.Pop();
            }
        }

        /// <summary>
        /// Writes a nested value. When errors are ignored, a value that cannot be serialized is left out and its siblings are kept.
        /// </summary>
        private void WriteChild(Utf8JsonWriter writer, string name, object value, string[] exclusions, bool hasExclusions, int maxDepth, int currentDepth, bool continueOnSerializationError, Stack<object> ancestors) {
            int depth = writer.CurrentDepth;
            try {
                WriteValue(writer, name, value, value?.GetType(), exclusions, hasExclusions, maxDepth, currentDepth, continueOnSerializationError, ancestors);
            } catch (Exception) when (continueOnSerializationError && writer.CurrentDepth == depth) { }
        }

        private static void WriteName(Utf8JsonWriter writer, string name) {
            if (name != null)
                writer.WritePropertyName(name);
        }

        private void WriteComplexValue(Utf8JsonWriter writer, string name, object value, Type type, string[] exclusions, bool hasExclusions, int maxDepth, int currentDepth, bool continueOnSerializationError, Stack<object> ancestors) {
            // Write dictionary entries one at a time. ExpandoObject only implements the generic interface.
            if (value is IDictionary || value is IEnumerable<KeyValuePair<string, object>>) {
                var entries = value is IDictionary dictionary ? dictionary.GetEnumerator() : ((IEnumerable)value).GetEnumerator();
                try {
                    WriteName(writer, name);
                    writer.WriteStartObject();
                    while (TryReadNext(entries, continueOnSerializationError, out object entry)) {
                        string key;
                        object entryValue;
                        if (entries is IDictionaryEnumerator dictionaryEntries) {
                            key = dictionaryEntries.Key?.ToString() ?? "";
                            entryValue = dictionaryEntries.Value;
                        } else {
                            var pair = (KeyValuePair<string, object>)entry;
                            key = pair.Key ?? "";
                            entryValue = pair.Value;
                        }

                        if ((hasExclusions && key.AnyWildcardMatches(exclusions, ignoreCase: true)) || IsAncestor(entryValue, ancestors))
                            continue;

                        if (value is Models.DataDictionary data && data.IsRawJson(entryValue) && TryParseJson((string)entryValue, out var document)) {
                            using (document) {
                                WriteChild(writer, key, document.RootElement, exclusions, hasExclusions, maxDepth, currentDepth + 1, continueOnSerializationError, ancestors);
                            }

                            continue;
                        }

                        WriteChild(writer, key, entryValue, exclusions, hasExclusions, maxDepth, currentDepth + 1, continueOnSerializationError, ancestors);
                    }

                    writer.WriteEndObject();
                } finally {
                    (entries as IDisposable)?.Dispose();
                }

                return;
            }

            JsonTypeInfo typeInfo = _serializerOptions.GetTypeInfo(type);
            if (typeInfo.Kind is JsonTypeInfoKind.Dictionary or JsonTypeInfoKind.None) {
                // Preserve custom converters and generic dictionary shapes, then filter their JSON.
                var serializedValue = JsonSerializer.SerializeToElement(value, type, _serializerOptions);
                WriteName(writer, name);
                WriteJsonElement(writer, serializedValue, exclusions, hasExclusions, maxDepth, currentDepth);
                return;
            }

            // Apply the same exclusions and depth limits inside arrays and lists.
            if (typeInfo.Kind is JsonTypeInfoKind.Enumerable && value is IEnumerable values) {
                var enumerator = values.GetEnumerator();
                try {
                    WriteName(writer, name);
                    writer.WriteStartArray();
                    while (TryReadNext(enumerator, continueOnSerializationError, out object item)) {
                        if (!IsAncestor(item, ancestors))
                            WriteChild(writer, null, item, exclusions, hasExclusions, maxDepth, currentDepth + 1, continueOnSerializationError, ancestors);
                    }

                    writer.WriteEndArray();
                } finally {
                    (enumerator as IDisposable)?.Dispose();
                }

                return;
            }

            // Write object with property filtering
            WriteName(writer, name);
            writer.WriteStartObject();
            foreach (var prop in typeInfo.Properties) {
                if (prop.Get == null)
                    continue;

                string memberName = prop.AttributeProvider is MemberInfo mi ? mi.Name : prop.Name;

                if (hasExclusions && (memberName.AnyWildcardMatches(exclusions, ignoreCase: true) || prop.Name.AnyWildcardMatches(exclusions, ignoreCase: true)))
                    continue;

                object propValue = null;
                try {
                    propValue = prop.Get(value);
                } catch (Exception) when (continueOnSerializationError) {
                    continue;
                }

                if (IsAncestor(propValue, ancestors) || prop.ShouldSerialize?.Invoke(value, propValue) is false)
                    continue;

                // A null reference to a complex type is left out at the depth limit, like the object it stands for.
                if (propValue == null && currentDepth + 1 >= maxDepth && !IsPrimitiveType(prop.PropertyType))
                    continue;

                WriteChild(writer, prop.Name, propValue, exclusions, hasExclusions, maxDepth, currentDepth + 1, continueOnSerializationError, ancestors);
            }

            writer.WriteEndObject();
        }

        private static bool TryReadNext(IEnumerator enumerator, bool continueOnSerializationError, out object current) {
            current = null;
            try {
                if (!enumerator.MoveNext())
                    return false;

                current = enumerator.Current;
                return true;
            } catch (Exception) when (continueOnSerializationError) {
                return false;
            }
        }

        private static bool TryParseJson(string json, out JsonDocument document) {
            try {
                document = JsonDocument.Parse(json);
                return true;
            } catch (JsonException) {
                // A custom serializer or a serialization error can leave text that isn't JSON. Write it as a string.
                document = null;
                return false;
            }
        }

        private static bool IsAncestor(object value, Stack<object> ancestors) {
            if (value == null)
                return false;

            foreach (var ancestor in ancestors) {
                if (ReferenceEquals(value, ancestor))
                    return true;
            }

            return false;
        }

        private static void WriteJsonElement(Utf8JsonWriter writer, JsonElement element, string[] exclusions, bool hasExclusions, int maxDepth, int currentDepth) {
            if (element.ValueKind is JsonValueKind.Object) {
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject()) {
                    if (hasExclusions && property.Name.AnyWildcardMatches(exclusions, ignoreCase: true))
                        continue;

                    if (IsStructuredJson(property.Value) && currentDepth + 1 >= maxDepth)
                        continue;

                    writer.WritePropertyName(property.Name);
                    WriteJsonElement(writer, property.Value, exclusions, hasExclusions, maxDepth, currentDepth + 1);
                }

                writer.WriteEndObject();
            } else if (element.ValueKind is JsonValueKind.Array) {
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) {
                    if (IsStructuredJson(item) && currentDepth + 1 >= maxDepth)
                        continue;

                    WriteJsonElement(writer, item, exclusions, hasExclusions, maxDepth, currentDepth + 1);
                }

                writer.WriteEndArray();
            } else {
                element.WriteTo(writer);
            }
        }

        private static bool IsStructuredJson(JsonElement element) {
            return element.ValueKind is JsonValueKind.Object or JsonValueKind.Array;
        }

        private static bool IsPrimitiveType(Type type) {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return (type.IsPrimitive && type != typeof(IntPtr) && type != typeof(UIntPtr))
                || type == typeof(string)
                || type == typeof(byte[])
                || type == typeof(decimal)
                || type == typeof(DateTime)
                || type == typeof(DateTimeOffset)
                || type == typeof(Guid)
                || type == typeof(TimeSpan)
                || type.IsEnum;
        }

        public virtual object Deserialize(string json, Type type) {
            if (String.IsNullOrWhiteSpace(json))
                return null;

            return JsonSerializer.Deserialize(json, type, _serializerOptions);
        }

    }
}
