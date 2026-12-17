using System;
using System.IO;
using Exceptionless.Extensions;
using Exceptionless.Json.Serialization;

namespace Exceptionless.Serializer {
    internal sealed class JsonTextWriterWithExclusions : JsonTextWriterWithDepth {
        private readonly string[] _excludedPropertyNames;
        private readonly int _maxDepth;

        public JsonTextWriterWithExclusions(TextWriter textWriter, string[] excludedPropertyNames, int maxDepth) : base(textWriter) {
            _excludedPropertyNames = excludedPropertyNames;
            _maxDepth = maxDepth < 1 ? Int32.MaxValue : maxDepth;
        }

        public override bool ShouldWriteProperty(JsonProperty property) {
            if (CurrentDepth > _maxDepth ||
                (CurrentDepth == _maxDepth && !DefaultContractResolver.IsJsonPrimitiveType(property.PropertyType)))
                return false;

            if (_excludedPropertyNames == null)
                return true;

            return ShouldWriteProperty(property.UnderlyingName)
                && (property.PropertyName == property.UnderlyingName || ShouldWriteProperty(property.PropertyName));
        }

        public override bool ShouldWriteProperty(string name) {
            var exclusions = _excludedPropertyNames;
            return exclusions == null || exclusions.Length == 0 || !name.AnyWildcardMatches(exclusions, ignoreCase: true);
        }
    }
}