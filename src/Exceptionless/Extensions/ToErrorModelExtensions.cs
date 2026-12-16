using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Security;
using System.Threading;
using Exceptionless.Dependency;
using Exceptionless.Extensions;
using Exceptionless.Logging;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Utility;
using Module = Exceptionless.Models.Data.Module;
using StackFrame = System.Diagnostics.StackFrame;

namespace Exceptionless {
    internal static class ToErrorModelExtensions {
        private static ModuleMetadataReader _lastScan = new();
        private static readonly ConcurrentDictionary<Type, PropertyInfo[]> _extraPropertiesCache = new ConcurrentDictionary<Type, PropertyInfo[]>();

        private static readonly string[] _exceptionExclusions = {
            "@exceptionless", "Data", "HelpLink", "ExceptionContext", "InnerExceptions", "InnerException", "Errors", "Types",
            "Message", "Source", "StackTrace", "TargetSite", "HResult",
            "Entries", "StateEntries",  "PersistedState", "Results"
        };

        /// <summary>
        /// Sets the properties from an exception.
        /// </summary>
        /// <param name="exception">The exception to populate properties from.</param>
        /// <param name="client">
        /// The ExceptionlessClient instance used for configuration. If a client is not specified, it will use
        /// ExceptionlessClient.Default.
        /// </param>
        public static Error ToErrorModel(this Exception exception, ExceptionlessClient client = null) {
            if (client is null)
                client = ExceptionlessClient.Default;

            return ToErrorModelInternal(exception, client);
        }

        private static Error ToErrorModelInternal(Exception exception, ExceptionlessClient client, List<Assembly> moduleAssemblies = null, bool isInner = false) {
            var log = client.Configuration.Resolver.GetLog();
            Type type = exception.GetType();
            string typeName = type.GetTypeDisplayName();

            var error = new Error {
                Message = exception.GetMessage(typeName),
                Type = typeName
            };

            if (!isInner && client.Configuration.IncludeModules) {
                moduleAssemblies = new List<Assembly>();
                error.Modules = GetLoadedModules(log, moduleAssemblies: moduleAssemblies);
            }

            error.PopulateStackTrace(moduleAssemblies, exception, log);

            try {
                error.Code = exception.HResult.ToString();
            } catch (Exception ex) {
                log.Error(typeof(ExceptionlessClient), ex, $"Error populating HResult Code: {ex.Message}");
            }

#if NET45
            try {
                if (exception.TargetSite is not null) {
                    error.TargetMethod = new Method();
                    error.TargetMethod.PopulateMethod(moduleAssemblies, exception.TargetSite);
                }
            } catch (Exception ex) {
                log.Error(typeof(ExceptionlessClient), ex, $"Error populating TargetMethod: {ex.Message}");
            }
#endif

            try {
                if (exception.Data is not null && exception.Data.Count > 0) {
                    var exclusions = _exceptionExclusions.Union(client.Configuration.DataExclusions).ToList();
                    foreach (object k in exception.Data.Keys) {
                        string key = k is not null ? k.ToString() : null;
                        if (String.IsNullOrEmpty(key) || key.AnyWildcardMatches(exclusions, true))
                            continue;

                        var item = exception.Data[k];
                        if (item is null)
                            continue;

                        error.Data[key] = item;
                    }
                }
            } catch (Exception ex) {
                log.Error(typeof(ExceptionlessClient), ex, $"Error populating Data: {ex.Message}");
            }

            try {
                var candidateProperties = GetCachedExtraProperties(type);
                if (candidateProperties.Length > 0 && !error.Data.ContainsKey(Error.KnownDataKeys.ExtraProperties)) {
                    var configExclusions = client.Configuration.DataExclusions.ToList();
                    Dictionary<string, object> extraProperties = null;

                    for (int i = 0; i < candidateProperties.Length; i++) {
                        var property = candidateProperties[i];
                        if (configExclusions.Count > 0 && property.Name.AnyWildcardMatches(configExclusions, true))
                            continue;

                        object value = null;
                        try {
                            value = property.GetValue(exception, null);
                        } catch (Exception ex) {
                            log.Error(typeof(ExceptionlessClient), ex, $"Error getting extra exception property {property.Name} value: {ex.Message}");
                        }

                        if (ValueIsEmpty(value))
                            continue;

                        if (extraProperties is null)
                            extraProperties = new Dictionary<string, object>();

                        extraProperties[property.Name] = value;
                    }

                    if (extraProperties is not null && extraProperties.Count > 0) {
                        error.AddObject(new ExtendedDataInfo {
                            Data = extraProperties,
                            Name = Error.KnownDataKeys.ExtraProperties,
                            IgnoreSerializationErrors = true,
                            MaxDepthToSerialize = 5
                        }, client);
                    }
                }
            } catch (Exception ex) {
                log.Error(typeof(ExceptionlessClient), ex, $"Error populating extra exception properties: {ex.Message}");
            }

            if (exception.InnerException is not null)
                error.Inner = ToErrorModelInternal(exception.InnerException, client, moduleAssemblies, isInner: true);

            return error;
        }

        private static PropertyInfo[] GetCachedExtraProperties(Type type) {
            return _extraPropertiesCache.GetOrAdd(type, t =>
                t.GetPublicProperties()
                    .Where(p => !p.Name.AnyWildcardMatches(_exceptionExclusions, true))
                    .ToArray());
        }

        private static bool ValueIsEmpty(object value) {
            if (value is null)
                return true;

            if (value is string s)
                return s.Length == 0;

            if (value is ICollection collection)
                return collection.Count == 0;

            if (value is IEnumerable enumerable) {
                var enumerator = enumerable.GetEnumerator();
                try {
                    return !enumerator.MoveNext();
                } finally {
                    (enumerator as IDisposable)?.Dispose();
                }
            }

            return false;
        }

        private static string GetMessage(this Exception exception, string typeName) {
            string defaultMessage = $"Exception of type '{typeName}' was thrown.";
            string message = !String.IsNullOrEmpty(exception.Message) ? exception.Message.Trim() : null;

            return !String.IsNullOrEmpty(message) ? message : defaultMessage;
        }

        /// <summary>
        /// Assigns event-local module IDs and optionally records the matching assemblies in the same order.
        /// </summary>
        internal static ModuleCollection GetLoadedModules(IExceptionlessLog log, bool includeSystem = false, bool includeDynamic = false, List<Assembly> moduleAssemblies = null) {
            var modules = new ModuleCollection();
            try {
                var previous = Volatile.Read(ref _lastScan);
                var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                int capacity = previous.FileCount > 0 ? Math.Min(previous.FileCount, assemblies.Length) : assemblies.Length;
                var current = new ModuleMetadataReader(capacity, includeSystem);
                var entryAssembly = Assembly.GetEntryAssembly();

                if (moduleAssemblies is not null && moduleAssemblies.Capacity < assemblies.Length)
                    moduleAssemblies.Capacity = assemblies.Length;

                foreach (Assembly assembly in assemblies) {
                    var module = TryGetModuleInfo(assembly, entryAssembly, log, includeDynamic, current, previous);
                    if (module is null)
                        continue;

                    module.ModuleId = modules.Count + 1;
                    modules.Add(module);
                    moduleAssemblies?.Add(assembly);
                }

                // A published scan is read-only. Discard ours if another capture already replaced it.
                Interlocked.CompareExchange(ref _lastScan, current, previous);
            } catch (Exception ex) {
                log?.Error(typeof(ExceptionlessClient), ex, $"Error loading modules: {ex.Message}");
            }

            return modules;
        }

        private static void PopulateStackTrace(this Error error, List<Assembly> moduleAssemblies, Exception exception, IExceptionlessLog log) {
            StackFrame[] frames = null;
            try {
                var st = new EnhancedStackTrace(exception);
                frames = st.GetFrames();
            } catch (Exception ex) {
                log.Error(typeof(ExceptionlessClient), ex, $"Error getting stack frames: {ex.Message}");
            }

            if (frames is null || frames.Length is 0) {
                log.Debug(typeof(ExceptionlessClient), $"Error {error.Message} contained no stack frames");
                return;
            }

            foreach (StackFrame frame in frames) {
                var stackFrame = new Models.Data.StackFrame {
                    LineNumber = frame.GetFileLineNumber(),
                    Column = frame.GetFileColumnNumber(),
                    FileName = frame.GetFileName()
                };

                try {
                    stackFrame.Data["ILOffset"] = frame.GetILOffset();
#if NET45
                    stackFrame.Data["NativeOffset"] = frame.GetNativeOffset();
#endif
                } catch (Exception ex) {
                    log.Error(typeof(ExceptionlessClient), ex, $"Error populating StackFrame offset info: {ex.Message}");
                }

                try {
                    stackFrame.PopulateMethod(moduleAssemblies, frame.GetMethod());
                } catch (Exception ex) {
                    log.Error(typeof(ExceptionlessClient), ex, $"Error populating StackFrame method info: {ex.Message}");
                }

                error.StackTrace.Add(stackFrame);
            }
        }

        private static void PopulateMethod(this Method method, List<Assembly> moduleAssemblies, MethodBase methodBase) {
            if (methodBase is null)
                return;

            method.Name = methodBase.Name;

            if (methodBase.DeclaringType is not null) {
                method.DeclaringNamespace = methodBase.DeclaringType.Namespace;

                if (methodBase.DeclaringType.GetTypeInfo().MemberType is MemberTypes.NestedType && methodBase.DeclaringType.DeclaringType is not null)
                    method.DeclaringType = $"{methodBase.DeclaringType.DeclaringType.Name}+{methodBase.DeclaringType.Name}";
                else
                    method.DeclaringType = methodBase.DeclaringType.Name;
            }

            if (methodBase.IsGenericMethod) {
                foreach (Type type in methodBase.GetGenericArguments())
                    method.GenericArguments.Add(type.Name);
            }

            foreach (ParameterInfo parameter in methodBase.GetParameters()) {
                var parm = new Parameter {
                    Name = parameter.Name,
                    Type = parameter.ParameterType.Name,
                    TypeNamespace = parameter.ParameterType.Namespace
                };

                parm.Data["IsIn"] = parameter.IsIn;
                parm.Data["IsOut"] = parameter.IsOut;
                parm.Data["IsOptional"] = parameter.IsOptional;

                if (parameter.ParameterType.IsGenericParameter) {
                    foreach (Type type in parameter.ParameterType.GetGenericArguments())
                        parm.GenericArguments.Add(type.Name);
                }

                method.Parameters.Add(parm);
            }

            method.ModuleId = GetModuleId(moduleAssemblies, methodBase);
        }

        /// <summary>
        /// Matches the exact assembly instance because different load contexts can share the same DLL.
        /// </summary>
        private static int GetModuleId(List<Assembly> moduleAssemblies, MethodBase method) {
            if (moduleAssemblies is null)
                return -1;

            var assembly = method.Module?.Assembly;
            if (assembly is null)
                return -1;

            for (int i = 0; i < moduleAssemblies.Count; i++) {
                if (ReferenceEquals(moduleAssemblies[i], assembly))
                    return i + 1;
            }

            return -1;
        }

        public static Module ToModuleInfo(this System.Reflection.Module module) {
            return module is null ? null : ToModuleInfo(module.Assembly);
        }

        public static Module ToModuleInfo(this Assembly assembly) {
            if (assembly is null)
                return null;

            return TryGetModuleInfo(assembly, Assembly.GetEntryAssembly(), log: null, includeDynamic: true,
                new ModuleMetadataReader(includeSystem: true), Volatile.Read(ref _lastScan));
        }

        internal static Module TryGetModuleInfo(Assembly assembly, Assembly entryAssembly, IExceptionlessLog log,
            bool includeDynamic, ModuleMetadataReader current, ModuleMetadataReader previous) {
            try {
                string path = null;
                try {
                    if (!assembly.IsDynamic)
                        path = assembly.Location;

                    if (!includeDynamic && String.IsNullOrEmpty(path))
                        return null;
                } catch (Exception ex) when (includeDynamic || ex is SecurityException) {
                    log?.Error(typeof(ExceptionlessClient), ex, "Assembly location is unavailable.");
                }

                var metadata = current.Read(assembly, path, log, previous);
                return metadata?.CreateModule(isEntry: ReferenceEquals(assembly, entryAssembly));
            } catch (Exception ex) {
                log?.Error(typeof(ExceptionlessClient), ex, "Error reading module metadata.");
                return null;
            }
        }
    }
}
