using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Exceptionless.Json;
using Exceptionless.Json.Converters;
using Exceptionless.Json.Serialization;

namespace Exceptionless.Serializer {
    public class DefaultJsonSerializer : IJsonSerializer, IStorageSerializer {
        private static readonly Encoding _utf8NoBom = new UTF8Encoding(false, true);
        private static readonly EventHandler<Json.Serialization.ErrorEventArgs> _ignoreErrorHandler = (sender, args) => { args.ErrorContext.Handled = true; };
        private static readonly CharArrayPool _charArrayPool = new CharArrayPool();

        private readonly JsonSerializerSettings _serializerSettings;
        private readonly JsonSerializerSettings _serializerSettingsIgnoreErrors;

        public DefaultJsonSerializer() {
            var contractResolver = new ExceptionlessContractResolver();
            var converters = new JsonConverter[] {
                new StringEnumConverter(),
                new DataDictionaryConverter(),
                new RequestInfoConverter()
            };

            _serializerSettings = new JsonSerializerSettings {
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                PreserveReferencesHandling = PreserveReferencesHandling.None,
                FloatParseHandling = FloatParseHandling.Decimal,
                ContractResolver = contractResolver
            };

            _serializerSettingsIgnoreErrors = new JsonSerializerSettings {
                ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                PreserveReferencesHandling = PreserveReferencesHandling.None,
                FloatParseHandling = FloatParseHandling.Decimal,
                ContractResolver = contractResolver,
                Error = _ignoreErrorHandler
            };

            foreach (var converter in converters) {
                _serializerSettings.Converters.Add(converter);
                _serializerSettingsIgnoreErrors.Converters.Add(converter);
            }
        }

        public virtual void Serialize<T>(T data, Stream outputStream) {
            if (data == null)
                return;

            SerializeToStream(data, outputStream);
        }

        internal void SerializeToStream(object model, Stream outputStream, string[] exclusions = null, int maxDepth = 10, bool continueOnSerializationError = true) {
            if (model == null)
                return;

            using (var writer = new StreamWriter(outputStream, _utf8NoBom, 1024, true)) {
                SerializeToWriter(model, writer, exclusions, maxDepth, continueOnSerializationError);
            }
        }

        public virtual T Deserialize<T>(Stream inputStream) {
            using (var reader = new StreamReader(inputStream, Encoding.UTF8, true, 1024, true))
            using (var jsonReader = new JsonTextReader(reader) { ArrayPool = _charArrayPool }) {
                var serializer = JsonSerializer.Create(_serializerSettings);
                return serializer.Deserialize<T>(jsonReader);
            }
        }

        public virtual string Serialize(object model, string[] exclusions = null, int maxDepth = 10, bool continueOnSerializationError = true) {
            if (model == null)
                return null;

            using (var sw = new StringWriter(new StringBuilder(256))) {
                SerializeToWriter(model, sw, exclusions, maxDepth, continueOnSerializationError);
                return sw.ToString();
            }
        }

        private void SerializeToWriter(object model, TextWriter textWriter, string[] exclusions, int maxDepth, bool continueOnSerializationError) {
            var serializer = JsonSerializer.Create(continueOnSerializationError ? _serializerSettingsIgnoreErrors : _serializerSettings);
            using (var jw = new JsonTextWriterWithExclusions(textWriter, exclusions, maxDepth) { ArrayPool = _charArrayPool }) {
                serializer.Serialize(jw, model);
            }
        }

        public virtual object Deserialize(string json, Type type) {
            if (String.IsNullOrWhiteSpace(json))
                return null;

            using (var sr = new StringReader(json))
            using (var jsonReader = new JsonTextReader(sr) { ArrayPool = _charArrayPool }) {
                var serializer = JsonSerializer.Create(_serializerSettings);
                serializer.CheckAdditionalContent = true;
                return serializer.Deserialize(jsonReader, type);
            }
        }

        private sealed class CharArrayPool : IArrayPool<char> {
            private const int MaxPooledArraySize = 16384;
            private const int MaxPoolCount = 32;
            private readonly ConcurrentBag<char[]> _pool = new ConcurrentBag<char[]>();

            public char[] Rent(int minimumLength) {
                if (minimumLength <= MaxPooledArraySize && _pool.TryTake(out var buffer)) {
                    if (buffer.Length >= minimumLength)
                        return buffer;

                    // Return too-small buffer and allocate right-sized one
                    if (_pool.Count < MaxPoolCount)
                        _pool.Add(buffer);
                }

                return new char[Math.Max(minimumLength, 1024)];
            }

            public void Return(char[] array) {
                if (array != null && array.Length <= MaxPooledArraySize && _pool.Count < MaxPoolCount)
                    _pool.Add(array);
            }
        }
    }
}