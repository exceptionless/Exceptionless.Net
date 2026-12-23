using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Exceptionless.Extensions;
using Exceptionless.Json;

namespace Exceptionless.Serializer {
    public class DefaultJsonSerializer : IJsonSerializer, IStorageSerializer {
        private readonly JsonSerializerOptions _serializerOptions;

        public DefaultJsonSerializer() {
            var typeInfoResolver = new DefaultJsonTypeInfoResolver();
            typeInfoResolver.Modifiers.Add(RemoveLegacyIgnoredMembers);

            _serializerOptions = new JsonSerializerOptions {
                DefaultIgnoreCondition = JsonIgnoreCondition.Never,
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                PropertyNameCaseInsensitive = true,
                IncludeFields = true,
                NumberHandling = JsonNumberHandling.AllowReadingFromString,
                TypeInfoResolver = typeInfoResolver
            };

            _serializerOptions.Converters.Add(new JsonStringEnumConverter());
            _serializerOptions.Converters.Add(new DataDictionaryConverter());
            _serializerOptions.Converters.Add(new SettingsDictionaryConverter());
        }

        private static void RemoveLegacyIgnoredMembers(JsonTypeInfo typeInfo) {
            if (typeInfo.Kind != JsonTypeInfoKind.Object)
                return;

            for (int index = typeInfo.Properties.Count - 1; index >= 0; index--) {
                var property = typeInfo.Properties[index];
                if (property.AttributeProvider?.IsDefined(typeof(ExceptionlessIgnoreAttribute), inherit: true) == true)
                    typeInfo.Properties.RemoveAt(index);
            }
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

            using (var writer = new Utf8JsonWriter(outputStream)) {
                WriteValue(writer, data, data.GetType(), null, false, 10, 0, true, new Stack<object>());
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

            if (maxDepth < 1)
                maxDepth = Int32.MaxValue;

            bool hasExclusions = exclusions != null && exclusions.Length > 0;

            try {
                using (var stream = new System.IO.MemoryStream()) {
                    using (var writer = new Utf8JsonWriter(stream)) {
                        WriteValue(writer, model, model.GetType(), exclusions, hasExclusions, maxDepth, 0, continueOnSerializationError, new Stack<object>());
                    }
                    return Encoding.UTF8.GetString(stream.ToArray());
                }
            } catch (Exception) when (continueOnSerializationError) {
                return null;
            }
        }

        private void WriteValue(Utf8JsonWriter writer, object value, Type type, string[] exclusions, bool hasExclusions, int maxDepth, int currentDepth, bool continueOnSerializationError, Stack<object> ancestors) {
            if (value == null) {
                writer.WriteNullValue();
                return;
            }

            // For primitive-like types, serialize directly
            if (IsPrimitiveType(type)) {
                JsonSerializer.Serialize(writer, value, type, _serializerOptions);
                return;
            }

            if (value is JsonElement element) {
                WriteJsonElement(writer, element, exclusions, hasExclusions, maxDepth, currentDepth);
                return;
            }

            // Check if we're past max depth for complex types
            if (currentDepth >= maxDepth) {
                return;
            }

            ancestors.Push(value);
            try {
                WriteComplexValue(writer, value, type, exclusions, hasExclusions, maxDepth, currentDepth, continueOnSerializationError, ancestors);
            } finally {
                ancestors.Pop();
            }
        }

        private void WriteComplexValue(Utf8JsonWriter writer, object value, Type type, string[] exclusions, bool hasExclusions, int maxDepth, int currentDepth, bool continueOnSerializationError, Stack<object> ancestors) {
            // Handle dictionaries (non-generic IDictionary)
            if (value is IDictionary dict) {
                writer.WriteStartObject();
                foreach (DictionaryEntry entry in dict) {
                    string key = entry.Key?.ToString() ?? "";
                    if ((hasExclusions && key.AnyWildcardMatches(exclusions, ignoreCase: true)) || IsAncestor(entry.Value, ancestors))
                        continue;

                    if (dict is Models.DataDictionary dataDictionary && dataDictionary.IsRawJson(entry.Value) && entry.Value is string rawJson) {
                        if (currentDepth + 1 >= maxDepth)
                            continue;

                        using (var document = JsonDocument.Parse(rawJson)) {
                            writer.WritePropertyName(key);
                            WriteJsonElement(writer, document.RootElement, exclusions, hasExclusions, maxDepth, currentDepth + 1);
                        }

                        continue;
                    }

                    if (entry.Value == null) {
                        writer.WritePropertyName(key);
                        writer.WriteNullValue();
                    } else {
                        Type entryType = entry.Value.GetType();
                        // Skip complex values that would exceed max depth
                        if (!IsPrimitiveType(entryType) && currentDepth + 1 >= maxDepth)
                            continue;

                        writer.WritePropertyName(key);
                        WriteValue(writer, entry.Value, entryType, exclusions, hasExclusions, maxDepth, currentDepth + 1, continueOnSerializationError, ancestors);
                    }
                }
                writer.WriteEndObject();
                return;
            }

            JsonTypeInfo typeInfo = _serializerOptions.GetTypeInfo(type);
            if (typeInfo.Kind == JsonTypeInfoKind.Dictionary || typeInfo.Kind == JsonTypeInfoKind.None) {
                // Preserve custom converters and generic dictionary shapes, then filter their JSON.
                var serializedValue = JsonSerializer.SerializeToElement(value, type, _serializerOptions);
                WriteJsonElement(writer, serializedValue, exclusions, hasExclusions, maxDepth, currentDepth);
                return;
            }

            // Apply the same exclusions and depth limits inside arrays and lists.
            if (typeInfo.Kind == JsonTypeInfoKind.Enumerable && value is IEnumerable values) {
                writer.WriteStartArray();
                foreach (object item in values) {
                    if (IsAncestor(item, ancestors))
                        continue;

                    Type itemType = item?.GetType();
                    if (itemType != null && !IsPrimitiveType(itemType) && currentDepth + 1 >= maxDepth)
                        continue;

                    WriteValue(writer, item, itemType, exclusions, hasExclusions, maxDepth, currentDepth + 1, continueOnSerializationError, ancestors);
                }

                writer.WriteEndArray();
                return;
            }

            // Write object with property filtering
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

                if (IsAncestor(propValue, ancestors))
                    continue;

                Type propType = propValue?.GetType() ?? prop.PropertyType;
                bool isPrimitive = IsPrimitiveType(propType);

                // Depth check: primitives at <= maxDepth, complex at < maxDepth
                if (isPrimitive) {
                    if (currentDepth + 1 > maxDepth)
                        continue;
                } else {
                    if (currentDepth + 1 >= maxDepth)
                        continue;
                }

                writer.WritePropertyName(prop.Name);
                if (propValue == null) {
                    writer.WriteNullValue();
                } else if (isPrimitive) {
                    JsonSerializer.Serialize(writer, propValue, propType, _serializerOptions);
                } else {
                    WriteValue(writer, propValue, propType, exclusions, hasExclusions, maxDepth, currentDepth + 1, continueOnSerializationError, ancestors);
                }
            }
            writer.WriteEndObject();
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
            if (element.ValueKind == JsonValueKind.Object) {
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
            } else if (element.ValueKind == JsonValueKind.Array) {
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
            return element.ValueKind == JsonValueKind.Object || element.ValueKind == JsonValueKind.Array;
        }

        private static bool IsPrimitiveType(Type type) {
            type = Nullable.GetUnderlyingType(type) ?? type;
            return type.IsPrimitive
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
