using System;
using System.Collections.Generic;
using System.Text.Json;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Serializer;
using MessagePack;
using MessagePack.Formatters;

namespace Exceptionless.MessagePack {
    internal class DataDictionaryFormatter : IMessagePackFormatter<DataDictionary?> {
        private const string LegacyRawJsonPrefix = "\u001Eexceptionless:raw-json:";

        public void Serialize(ref MessagePackWriter writer, DataDictionary? value, MessagePackSerializerOptions options) {
            if (value == null) {
                writer.WriteNil();
                return;
            }

            writer.WriteMapHeader(value.Count);
            foreach (var item in value) {
                writer.Write(item.Key);
                switch (item.Key) {
                    case Event.KnownDataKeys.EnvironmentInfo:
                        options.Resolver.GetFormatter<EnvironmentInfo>()
                            .Serialize(ref writer, (EnvironmentInfo)item.Value, options);
                        break;
                    case Event.KnownDataKeys.Error:
                        options.Resolver.GetFormatter<Error>()
                            .Serialize(ref writer, (Error)item.Value, options);
                        break;
                    case Event.KnownDataKeys.Level:
                        writer.Write((string)item.Value);
                        break;
                    case Event.KnownDataKeys.ManualStackingInfo:
                        options.Resolver.GetFormatter<ManualStackingInfo>()
                            .Serialize(ref writer, (ManualStackingInfo)item.Value, options);
                        break;
                    case Event.KnownDataKeys.RequestInfo:
                        options.Resolver.GetFormatter<RequestInfo>()
                            .Serialize(ref writer, (RequestInfo)item.Value, options);
                        break;
                    case Event.KnownDataKeys.SimpleError:
                        options.Resolver.GetFormatter<SimpleError>()
                            .Serialize(ref writer, (SimpleError)item.Value, options);
                        break;
                    case Event.KnownDataKeys.SubmissionMethod:
                        writer.Write((string)item.Value);
                        break;
                    case Event.KnownDataKeys.TraceLog:
                        options.Resolver.GetFormatter<List<string>>()
                            .Serialize(ref writer, (List<string>)item.Value, options);
                        break;
                    case Event.KnownDataKeys.UserDescription:
                        options.Resolver.GetFormatter<UserDescription>()
                            .Serialize(ref writer, (UserDescription)item.Value, options);
                        break;
                    case Event.KnownDataKeys.UserInfo:
                        options.Resolver.GetFormatter<UserInfo>()
                            .Serialize(ref writer, (UserInfo)item.Value, options);
                        break;
                    case Event.KnownDataKeys.Version:
                        writer.Write((string)item.Value);
                        break;
                    default:
                        object serializedValue = item.Value;
                        if (item.Value is string text) {
                            if (value.IsRawJson(item.Key, text))
                                serializedValue = ParseRawJson(text);
                            // Escape a literal marker so it cannot be read as structured data.
                            else if (text.StartsWith(LegacyRawJsonPrefix, StringComparison.Ordinal))
                                serializedValue = LegacyRawJsonPrefix + text;
                        }

                        options.Resolver.GetFormatter<object>()
                            .Serialize(ref writer, serializedValue, options);
                        break;
                }
            }
        }

        public DataDictionary? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options) {
            if (reader.IsNil)
                return null;
            
            var len = reader.ReadMapHeader();
            var dic = new DataDictionary();
            for (int i = 0; i < len; i++) {
                var key = reader.ReadString();
                switch (key) {
                    case Event.KnownDataKeys.EnvironmentInfo: {
                            var value = options.Resolver.GetFormatter<EnvironmentInfo>().Deserialize(ref reader, options);
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.Error: {
                            var value = options.Resolver.GetFormatter<Error>().Deserialize(ref reader, options);
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.Level: {
                            var value = reader.ReadString();
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.ManualStackingInfo: {
                            var value = options.Resolver.GetFormatter<ManualStackingInfo>().Deserialize(ref reader, options);
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.RequestInfo: {
                            var value = options.Resolver.GetFormatter<RequestInfo>().Deserialize(ref reader, options);
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.SimpleError: {
                            var value = options.Resolver.GetFormatter<SimpleError>().Deserialize(ref reader, options);
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.SubmissionMethod: {
                            var value = reader.ReadString();
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.TraceLog: {
                            var value = options.Resolver.GetFormatter<List<string>>().Deserialize(ref reader, options);
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.UserDescription: {
                            var value = options.Resolver.GetFormatter<UserDescription>().Deserialize(ref reader, options);
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.UserInfo: {
                            var value = options.Resolver.GetFormatter<UserInfo>().Deserialize(ref reader, options);
                            dic.Add(key, value);
                            break;
                        }
                    case Event.KnownDataKeys.Version: {
                            var value = reader.ReadString();
                            dic.Add(key, value);
                            break;
                        }
#if NETSTANDARD
                    case "ProcessArchitecture" when reader.NextMessagePackType == MessagePackType.Integer: {
                        var value = reader.ReadInt32();
                        dic.Add(key, (System.Runtime.InteropServices.Architecture)value);
                        break;
                    }
#endif
                    default: {
                            var value = options.Resolver.GetFormatter<object>().Deserialize(ref reader, options);
                            AddStoredValue(dic, key, value);
                            break;
                        }
                }
            }
            
            return dic;
        }

        private static void AddStoredValue(DataDictionary dictionary, string key, object value) {
            if (value is string text && text.StartsWith(LegacyRawJsonPrefix, StringComparison.Ordinal)) {
                string payload = text.Substring(LegacyRawJsonPrefix.Length);
                if (payload.StartsWith(LegacyRawJsonPrefix, StringComparison.Ordinal)) {
                    dictionary.Add(key, payload);
                    return;
                }

                if (IsStructuredLegacyJson(payload)) {
                    dictionary.SetRawJson(key, payload);
                    return;
                }
            }

            dictionary.Add(key, value);
        }

        private static bool IsStructuredLegacyJson(string payload) {
            if (payload.Length == 0 || (payload[0] != '{' && payload[0] != '['))
                return false;

            try {
                using var document = JsonDocument.Parse(payload);
                return true;
            } catch (JsonException) {
                return false;
            }
        }

        private static object ParseRawJson(string rawJson) {
            using var document = JsonDocument.Parse(rawJson);
            return JsonElementValueConverter.Convert(document.RootElement, parseDates: false);
        }
    }
}
