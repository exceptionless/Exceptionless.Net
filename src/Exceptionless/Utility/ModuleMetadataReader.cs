using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Reflection;
using Exceptionless.Extensions;
using Exceptionless.Logging;

namespace Exceptionless.Utility {
    /// <summary>
    /// Caches metadata and exclusions for one assembly scan without retaining assembly references.
    /// </summary>
    internal sealed class ModuleMetadataReader {
        private static readonly string[] _msPublicKeyTokens = {
            "b77a5c561934e089",
            "b03f5f7f11d50a3a",
            "31bf3856ad364e35"
        };

        private readonly Dictionary<string, Entry> _metadata;
        private readonly bool _includeSystem;

        public ModuleMetadataReader(int capacity = 0, bool includeSystem = false) {
            _metadata = new Dictionary<string, Entry>(capacity, StringComparer.Ordinal);
            _includeSystem = includeSystem;
        }

        public int FileCount => _metadata.Count;

        /// <summary>
        /// Reuses a file's metadata or exclusion only for the same module version and system filter.
        /// </summary>
        public ModuleMetadata Read(Assembly assembly, string path, IExceptionlessLog log, ModuleMetadataReader previous) {
            Guid versionId = Guid.Empty;
            if (!String.IsNullOrEmpty(path)) {
                try {
                    versionId = assembly.ManifestModule.ModuleVersionId;
                } catch {
                    // Restricted reflection can still provide the usual module metadata.
                }
            }

            if (versionId != Guid.Empty) {
                if (_metadata.TryGetValue(path, out var current) && current.VersionId == versionId)
                    return current.Metadata;

                if (previous._includeSystem == _includeSystem && previous._metadata.TryGetValue(path, out var cached) && cached.VersionId == versionId) {
                    _metadata[path] = cached;
                    return cached.Metadata;
                }
            }

            var name = assembly.GetAssemblyName();
            string publicKeyToken = name?.GetPublicKeyToken() is { Length: > 0 } token ? token.ToHex() : null;
            bool excluded = false;

            if (!_includeSystem) {
                try {
                    excluded = IsMicrosoftPublicKeyToken(publicKeyToken) || assembly.IsDefined(typeof(GeneratedCodeAttribute), inherit: false);
                } catch (Exception ex) {
                    versionId = Guid.Empty;
                    log?.Error(typeof(ExceptionlessClient), ex, $"Error checking whether to include assembly {name?.FullName ?? path}: {ex.Message}");
                }
            }

            var metadata = excluded ? null : new ModuleMetadata(assembly, name, publicKeyToken, path);

            if (versionId != Guid.Empty)
                _metadata[path] = new Entry(versionId, metadata);

            return metadata;
        }

        private static bool IsMicrosoftPublicKeyToken(string publicKeyToken) {
            if (publicKeyToken is null)
                return false;

            for (int i = 0; i < _msPublicKeyTokens.Length; i++) {
                if (String.Equals(_msPublicKeyTokens[i], publicKeyToken, StringComparison.Ordinal))
                    return true;
            }

            return false;
        }

        private sealed class Entry {
            public Entry(Guid versionId, ModuleMetadata metadata) {
                VersionId = versionId;
                Metadata = metadata;
            }

            public Guid VersionId { get; }

            /// <summary>
            /// A null value means the filter excluded this version of the file.
            /// </summary>
            public ModuleMetadata Metadata { get; }
        }
    }
}
