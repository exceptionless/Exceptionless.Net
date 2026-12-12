using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Exceptionless.Extensions;
using Exceptionless.Logging;

namespace Exceptionless.Utility {
    internal sealed class ModuleMetadataReader {
        private static readonly string[] _msPublicKeyTokens = {
            "b77a5c561934e089",
            "b03f5f7f11d50a3a",
            "31bf3856ad364e35"
        };

        private readonly Dictionary<string, ModuleMetadata> _metadata;
        private readonly bool _includeSystem;

        public ModuleMetadataReader(int capacity = 0, bool includeSystem = false) {
            _metadata = new Dictionary<string, ModuleMetadata>(capacity, StringComparer.Ordinal);
            _includeSystem = includeSystem;
        }

        public ModuleMetadata Read(Assembly assembly, string path, IExceptionlessLog log, ModuleMetadataReader previous) {
            Guid versionId = Guid.Empty;
            if (!String.IsNullOrEmpty(path)) {
                try {
                    versionId = assembly.ManifestModule.ModuleVersionId;
                }
                catch {
                    // Restricted reflection can still provide the usual module metadata.
                }
            }

            if (versionId != Guid.Empty) {
                // Several load contexts can share one file. Only reuse a prior scan with the same filter.
                if (_metadata.TryGetValue(path, out var current) && current.VersionId == versionId)
                    return current;

                if (previous._includeSystem == _includeSystem && previous._metadata.TryGetValue(path, out var cached) && cached.VersionId == versionId) {
                    _metadata[path] = cached;
                    return cached;
                }
            }

            var name = assembly.GetAssemblyName();
            string publicKeyToken = name?.GetPublicKeyToken() is { Length: > 0 } token ? token.ToHex() : null;

            if (!_includeSystem) {
                try {
                    if (_msPublicKeyTokens.Contains(publicKeyToken) || assembly.IsDefined(typeof(GeneratedCodeAttribute), inherit: false))
                        return null;
                }
                catch (Exception ex) {
                    versionId = Guid.Empty;
                    log?.Error(typeof(ExceptionlessClient), ex, $"Error checking whether to include assembly {assembly.FullName}: {ex.Message}");
                }
            }

            var metadata = new ModuleMetadata(assembly, name, publicKeyToken, path, versionId);

            if (versionId != Guid.Empty)
                _metadata[path] = metadata;

            return metadata;
        }
    }
}
