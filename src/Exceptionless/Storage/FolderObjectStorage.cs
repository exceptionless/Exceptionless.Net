using System;
using System.Collections.Generic;
using System.IO;
using Exceptionless.Dependency;
using Exceptionless.Utility;

namespace Exceptionless.Storage {
    public class FolderObjectStorage : IObjectStorage {
        private readonly object _lockObject = new object();
        private readonly IDependencyResolver _resolver;

        public FolderObjectStorage(IDependencyResolver resolver, string folder) {
            _resolver = resolver;

            folder = PathHelper.ExpandPath(folder);

            if (!Path.IsPathRooted(folder))
                folder = Path.GetFullPath(folder);
            if (!folder.EndsWith(Path.DirectorySeparatorChar.ToString()) && !folder.EndsWith(Path.AltDirectorySeparatorChar.ToString()))
                folder += Path.DirectorySeparatorChar;

            Folder = folder;

            if (!Directory.Exists(folder))
                Directory.CreateDirectory(folder);
        }

        public string Folder { get; set; }

        public T GetObject<T>(string path) where T : class {
            if (String.IsNullOrEmpty(path))
                throw new ArgumentNullException(nameof(path));

            try {
                using (var reader = File.OpenRead(Path.Combine(Folder, path))) {
                    return _resolver.GetStorageSerializer().Deserialize<T>(reader);
                }
            } catch (Exception ex) {
                _resolver.GetLog().Error(ex.Message, exception: ex);
                return null;
            }
        }

        public ObjectInfo GetObjectInfo(string path) {
            var info = new System.IO.FileInfo(path);
            if (!info.Exists)
                return null;

            return new ObjectInfo {
                Path = path.Replace(Folder, String.Empty),
                Created = info.CreationTime,
                Modified = info.LastWriteTime
            };
        }

        public bool Exists(string path) {
            return File.Exists(Path.Combine(Folder, path));
        }

        public bool SaveObject<T>(string path, T value) where T : class {
            return SaveObject(path, value, publishNewQueueFile: false);
        }

        internal bool SaveNewQueueObject<T>(string path, T value) where T : class {
            return SaveObject(path, value, publishNewQueueFile: true);
        }

        private bool SaveObject<T>(string path, T value, bool publishNewQueueFile) where T : class {
            if (String.IsNullOrEmpty(path))
                throw new ArgumentNullException(nameof(path));

            string tempPath = null;
            try {
                string fullPath = Path.Combine(Folder, path);
                string directory = Path.GetDirectoryName(fullPath);
                Directory.CreateDirectory(directory);
                var serializer = _resolver.GetStorageSerializer();
                if (publishNewQueueFile) {
                    // Queue paths are new GUIDs. Do not expose incomplete JSON to the queue.
                    string pendingPath = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
                    using (var pendingWriter = File.Open(pendingPath, FileMode.CreateNew)) {
                        tempPath = pendingPath;
                        serializer.Serialize(value, pendingWriter);
                    }

                    try {
                        File.Move(pendingPath, fullPath);
                        tempPath = null;
                        return true;
                    } catch (Exception ex) {
                        // On Windows, another process such as a virus scanner can hold the new file open and block the move.
                        // Save directly instead of losing the event.
                        _resolver.GetLog().Warn($"Unable to move the new queue file, saving it directly: {ex.Message}");
                    }
                }

                // Preserve the existing file's permissions and link behavior. Only
                // serialization is staged; an I/O failure during overwrite can still truncate.
                using var buffer = new MemoryStream();
                serializer.Serialize(value, buffer);
                // The default MemoryStream exposes its buffer even if the serializer closed it.
                buffer.TryGetBuffer(out var bytes);
                using var writer = File.Open(fullPath, FileMode.Create);
                writer.Write(bytes.Array, bytes.Offset, bytes.Count);
                return true;
            } catch (Exception ex) {
                _resolver.GetLog().Error(ex.Message, exception: ex);
                return false;
            } finally {
                if (tempPath != null) {
                    try {
                        File.Delete(tempPath);
                    } catch (IOException) {
                    } catch (UnauthorizedAccessException) {
                    }
                }
            }
        }

        public bool RenameObject(string oldpath, string newpath) {
            if (String.IsNullOrEmpty(oldpath))
                throw new ArgumentNullException(nameof(oldpath));
            if (String.IsNullOrEmpty(newpath))
                throw new ArgumentNullException(nameof(newpath));

            try {
                lock (_lockObject) {
                    File.Move(Path.Combine(Folder, oldpath), Path.Combine(Folder, newpath));
                }
            } catch (Exception ex) {
                _resolver.GetLog().Error(ex.Message, exception: ex);
                return false;
            }

            return true;
        }

        public bool DeleteObject(string path) {
            if (String.IsNullOrEmpty(path))
                throw new ArgumentNullException(nameof(path));

            try {
                File.Delete(Path.Combine(Folder, path));
            } catch (Exception ex) {
                _resolver.GetLog().Error(ex.Message, exception: ex);
                return false;
            }

            return true;
        }

        public IEnumerable<ObjectInfo> GetObjectList(string searchPattern = null, int? limit = null, DateTime? maxCreatedDate = null) {
            if (String.IsNullOrEmpty(searchPattern))
                searchPattern = "*";

            if (!maxCreatedDate.HasValue)
                maxCreatedDate = DateTime.MaxValue;

            var list = new List<ObjectInfo>();

            try {
                foreach (var path in Directory.EnumerateFiles(Folder, searchPattern, SearchOption.AllDirectories)) {
                    var info = new System.IO.FileInfo(path);
                    if (!info.Exists || info.CreationTime > maxCreatedDate)
                        continue;

                    list.Add(new ObjectInfo {
                        Path = path.Replace(Folder, String.Empty),
                        Created = info.CreationTime,
                        Modified = info.LastWriteTime
                    });

                    if (list.Count == limit)
                        break;
                }
            } catch (DirectoryNotFoundException) {
            } catch (Exception ex) {
                _resolver.GetLog().Error(ex.Message, exception: ex);
            }

            return list;
        }

        public void Dispose() {}
    }
}