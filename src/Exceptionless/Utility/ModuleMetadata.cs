using System;
using System.IO;
using System.Reflection;
using Module = Exceptionless.Models.Data.Module;

namespace Exceptionless.Utility {
    /// <summary>
    /// Stores strings and values that can safely outlive the assembly's load context.
    /// </summary>
    internal sealed class ModuleMetadata {
        private readonly string _name;
        private readonly string _version;
        private readonly string _assemblyVersion;
        private readonly string _productVersion;
        private readonly string _fileVersion;
        private readonly string _publicKeyToken;
        private readonly DateTime _createdDate;
        private readonly DateTime _modifiedDate;

        public ModuleMetadata(Assembly assembly, AssemblyName name, string publicKeyToken, string path) {
            _publicKeyToken = publicKeyToken;
            _name = name?.Name;

            string assemblyVersion = name?.Version?.ToString();
            string infoVersion = assembly.GetInformationalVersion();
            string fileVersion = assembly.GetFileVersion();

            if (name is not null)
                _version = infoVersion ?? fileVersion ?? assemblyVersion;

            // Module.Data carries only versions that differ from the displayed version.
            if (!String.IsNullOrEmpty(assemblyVersion) && !String.Equals(assemblyVersion, _version, StringComparison.Ordinal))
                _assemblyVersion = assemblyVersion;

            if (!String.IsNullOrEmpty(infoVersion) && !String.Equals(infoVersion, _version, StringComparison.Ordinal))
                _productVersion = infoVersion;

            if (!String.IsNullOrEmpty(fileVersion) && !String.Equals(fileVersion, _version, StringComparison.Ordinal))
                _fileVersion = fileVersion;

            if (!String.IsNullOrEmpty(path)) {
                try {
                    var file = new FileInfo(path);
                    _createdDate = file.CreationTimeUtc;
                    _modifiedDate = file.LastWriteTimeUtc;
                    return;
                }
                catch {
                    // Try each timestamp independently on restricted or unavailable files.
                }
            }

            _createdDate = assembly.GetCreationTime().GetValueOrDefault();
            _modifiedDate = assembly.GetLastWriteTime().GetValueOrDefault();
        }

        /// <summary>
        /// Creates a separate module and data dictionary for each event.
        /// </summary>
        public Module CreateModule(bool isEntry) {
            var module = new Module {
                Name = _name,
                Version = _version,
                IsEntry = isEntry,
                CreatedDate = _createdDate,
                ModifiedDate = _modifiedDate
            };

            if (_publicKeyToken is not null)
                module.Data["PublicKeyToken"] = _publicKeyToken;

            if (_assemblyVersion is not null)
                module.Data["Version"] = _assemblyVersion;

            if (_productVersion is not null)
                module.Data["ProductVersion"] = _productVersion;

            if (_fileVersion is not null)
                module.Data["FileVersion"] = _fileVersion;

            return module;
        }
    }
}
