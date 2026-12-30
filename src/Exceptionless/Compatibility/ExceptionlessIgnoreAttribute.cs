using System;

namespace Exceptionless.Json {
    /// <summary>
    /// Excludes a public field or property from Exceptionless JSON serialization.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = false)]
    public sealed class ExceptionlessIgnoreAttribute : Attribute { }
}
