using System;
using System.IO;
using Exceptionless.Extensions;
using Exceptionless.Json.Serialization;

namespace Exceptionless.Serializer
{
    internal sealed class JsonTextWriterWithExclusions : JsonTextWriterWithDepth {
        private readonly string[] _excludedPropertyNames;
        private readonly int _maxDepth;
        
        public JsonTextWriterWithExclusions(TextWriter textWriter, string[] excludedPropertyNames, int maxDepth) : base(textWriter) {
            _excludedPropertyNames = excludedPropertyNames;
            _maxDepth = maxDepth;
        }
        
        public override bool ShouldWriteProperty(string name) {
            var exclusions = _excludedPropertyNames;
            return exclusions == null || exclusions.Length == 0 || !name.AnyWildcardMatches(exclusions, ignoreCase: true);
        }

        public override bool ShouldWriteProperty(JsonProperty property) {
            try {
                var exclusions = _excludedPropertyNames;
                if (exclusions != null && exclusions.Length > 0 && (property.UnderlyingName.AnyWildcardMatches(exclusions, ignoreCase: true) || property.PropertyName.AnyWildcardMatches(exclusions, ignoreCase: true)))
                    return false;

                bool isPrimitiveType = DefaultContractResolver.IsJsonPrimitiveType(property.PropertyType);
                bool isPastMaxDepth = !(isPrimitiveType ? CurrentDepth <= _maxDepth : CurrentDepth < _maxDepth);
                if (isPastMaxDepth)
                    return false;
            } catch (Exception) {
                // Write the property if the check itself fails, serialization must not fail because of it.
            }

            return true;
        }
    }
}