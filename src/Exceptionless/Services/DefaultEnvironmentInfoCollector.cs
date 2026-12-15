using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using Exceptionless.Logging;
using Exceptionless.Models.Data;
using Exceptionless.Utility;

namespace Exceptionless.Services {
    public class DefaultEnvironmentInfoCollector : IEnvironmentInfoCollector {
        private static readonly object _environmentInfoLock = new object();
        private static EnvironmentInfo _environmentInfo;
        protected ExceptionlessConfiguration Config { get; }
        protected IExceptionlessLog Log { get; }

        /// <summary>
        /// Override this to isolate report-specific data from the cached environment and earlier reports.
        /// </summary>
        protected virtual bool RequiresEnvironmentInfoSnapshot => false;

        public DefaultEnvironmentInfoCollector(ExceptionlessConfiguration config, IExceptionlessLog log) {
            Config = config;
            Log = log;
        }

        public virtual EnvironmentInfo GetEnvironmentInfo() {
            using Process? process = GetCurrentProcess();
            EnvironmentInfo info;
            lock (_environmentInfoLock) {
                info = _environmentInfo;
                if (info is null) {
                    info = new EnvironmentInfo();
                    PopulateApplicationInfo(info);
                    PopulateRuntimeInfo(info);
                    PopulateProcessInfo(info, process);
                    _environmentInfo = info;
                }
            }

            // Queued events retain this object, so take the snapshot before adding per-report values.
            if (RequiresEnvironmentInfoSnapshot)
                info = info.Clone();

            PopulateThreadInfo(info);
            PopulateMemoryInfo(info, process);
            if (process is not null)
                PopulateAdditionalInfo(info, process);

            return info;
        }

        /// <summary>
        /// Populates platform-specific environment information for this report.
        /// </summary>
        /// <param name="info">The environment information for the event.</param>
        /// <param name="process">The caller owns this process. Do not dispose it or retain it after this call.</param>
        protected virtual void PopulateAdditionalInfo(EnvironmentInfo info, Process process) { }

        private Process? GetCurrentProcess() {
            try {
                return Process.GetCurrentProcess();
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get current process. Error message: {0}", ex.Message);
                return null;
            }
        }

        private void PopulateApplicationInfo(EnvironmentInfo info) {
            try {
                info.Data.Add("AppDomainName", AppDomain.CurrentDomain.FriendlyName);
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get AppDomain friendly name. Error message: {0}", ex.Message);
            }

            if (Config.IncludeIpAddress) {
                try {
                    var hostEntry = Dns.GetHostEntry(Dns.GetHostName());
                    if (hostEntry != null && hostEntry.AddressList.Any())
                        info.IpAddress = String.Join(", ", hostEntry.AddressList.Where(x => x.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToArray());
                } catch (Exception ex) {
                    Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get ip address. Error message: {0}", ex.Message);
                }
            }
        }

        private void PopulateProcessInfo(EnvironmentInfo info, Process? process) {
            try {
                info.ProcessorCount = Environment.ProcessorCount;
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get processor count. Error message: {0}", ex.Message);
            }

            try {
                if (process is not null) {
                    info.ProcessName = process.ProcessName;
                    info.ProcessId = process.Id.ToString(NumberFormatInfo.InvariantInfo);
                }
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get process name or id. Error message: {0}", ex.Message);
            }

            try {
                info.CommandLine = Environment.CommandLine;
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get command line. Error message: {0}", ex.Message);
            }
        }

        private void PopulateThreadInfo(EnvironmentInfo info) {
            try {
                info.ThreadId = Thread.CurrentThread.ManagedThreadId.ToString(NumberFormatInfo.InvariantInfo);
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get thread id. Error message: {0}", ex.Message);
            }

            try {
                info.ThreadName = Thread.CurrentThread.Name;
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get current thread name. Error message: {0}", ex.Message);
            }
        }

        /// <summary>
        /// Gets the number of private bytes committed to this process.
        /// </summary>
        protected virtual long GetProcessMemorySize(Process process) => process.PrivateMemorySize64;

        private void PopulateMemoryInfo(EnvironmentInfo info, Process? process) {
            try {
                if (process is not null)
                    info.ProcessMemorySize = GetProcessMemorySize(process);
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get process memory size. Error message: {0}", ex.Message);
            }

#if NET45
            try {
                if (IsMonoRuntime) {
                    if (PerformanceCounterCategory.Exists("Mono Memory")) {
                        var totalPhysicalMemory = new PerformanceCounter("Mono Memory", "Total Physical Memory");
                        info.TotalPhysicalMemory = Convert.ToInt64(totalPhysicalMemory.RawValue);

                        var availablePhysicalMemory = new PerformanceCounter("Mono Memory", "Available Physical Memory"); //mono 4.0+
                        info.AvailablePhysicalMemory = Convert.ToInt64(availablePhysicalMemory.RawValue);
                    }
                } else {
                    var computerInfo = new Microsoft.VisualBasic.Devices.ComputerInfo();
                    info.TotalPhysicalMemory = Convert.ToInt64(computerInfo.TotalPhysicalMemory);
                    info.AvailablePhysicalMemory = Convert.ToInt64(computerInfo.AvailablePhysicalMemory);
                }
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get physical memory. Error message: {0}", ex.Message);
            }
#endif
        }

#if NET45
        private bool IsMonoRuntime {
            get {
                try {
                    return Type.GetType("Mono.Runtime") != null;
                } catch (Exception) {
                    return false;
                }
            }
        }
#endif

        private void PopulateRuntimeInfo(EnvironmentInfo info) {
            // TODO: Look into supporting RuntimeInformation once .NET 4.6.2 is deprecated.
#if NETSTANDARD
            info.OSName = GetOSName(RuntimeInformation.OSDescription);
            info.OSVersion = GetVersion(RuntimeInformation.OSDescription)?.ToString();
            info.Architecture = RuntimeInformation.OSArchitecture.ToString();
            info.Data["FrameworkDescription"] = RuntimeInformation.FrameworkDescription;
            info.Data["ProcessArchitecture"] = RuntimeInformation.ProcessArchitecture.ToString();
#endif

            if (Config.IncludeMachineName) {
                try {
                    info.MachineName = Environment.MachineName;
                } catch (Exception ex) {
                    Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get machine name. Error message: {0}", ex.Message);
                }
            }

#if NET45
            Microsoft.VisualBasic.Devices.ComputerInfo computerInfo = null;

            try {
                computerInfo = new Microsoft.VisualBasic.Devices.ComputerInfo();
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get computer info. Error message: {0}", ex.Message);
            }

            if (computerInfo == null)
                return;
#endif

            try {
#if NETSTANDARD
                info.RuntimeVersion = Environment.Version.ToString();
                info.Data["ApplicationBasePath"] = AppContext.BaseDirectory ?? AppDomain.CurrentDomain.BaseDirectory;


                var entryAssembly = AssemblyHelper.GetEntryAssembly(Log);
                if (entryAssembly != null) {
                    info.Data["ApplicationName"] = entryAssembly.GetName().Name;
                    info.Data["RuntimeFramework"] = entryAssembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;
                }
#elif NET45
                info.OSName = computerInfo.OSFullName;
                info.OSVersion = computerInfo.OSVersion;
                info.RuntimeVersion = Environment.Version.ToString();
                info.Architecture = Is64BitOperatingSystem() ? "x64" : "x86";
#endif
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get populate runtime info. Error message: {0}", ex.Message);
            }
        }

#if NETSTANDARD
        private string GetOSName(string osDescription) {
            if (String.IsNullOrEmpty(osDescription))
                return null;

            var version = GetVersion(osDescription);
            if (version != null)
                return osDescription.Replace(version.ToString(), version.ToString(version.Minor == 0 ? 1 : 2));

            return osDescription;
        }

        private Version GetVersion(string description) {
            if (String.IsNullOrEmpty(description))
                return null;

            var parts = description.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0) {
                if (Version.TryParse(parts[parts.Length - 1], out var version))
                    return version;
            }

            return null;
        }
#endif

#if NET45
        private bool Is64BitOperatingSystem() {
            if (IntPtr.Size == 8) // 64-bit programs run only on Win64
                return true;

            try {
                // Detect whether the current process is a 32-bit process running on a 64-bit system.
                bool methodExist = KernelNativeMethods.MethodExists("kernel32.dll", "IsWow64Process");

                return ((methodExist && KernelNativeMethods.IsWow64Process(KernelNativeMethods.GetCurrentProcess(), out bool is64)) && is64);
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(DefaultEnvironmentInfoCollector), "Unable to get CPU architecture. Error message: {0}", ex.Message);
            }

            return false;
        }

        private static class KernelNativeMethods {
        #region Kernel32

            [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr GetProcAddress(IntPtr hModule, [MarshalAs(UnmanagedType.LPStr)] string procName);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool IsWow64Process(IntPtr hProcess, out bool wow64Process);

            [DllImport("kernel32.dll")]
            public static extern IntPtr GetCurrentProcess();

            [DllImport("kernel32.dll")]
            public static extern int GetCurrentProcessId();

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            [PreserveSig]
            public static extern int GetModuleFileName([In] IntPtr hModule, [Out] StringBuilder lpFilename, [In] [MarshalAs(UnmanagedType.U4)] int nSize);

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
            public static extern IntPtr GetModuleHandle(string moduleName);

            [DllImport("kernel32.dll")]
            public static extern int GetCurrentThreadId();

        #endregion

            public static bool MethodExists(string moduleName, string methodName) {
                IntPtr moduleHandle = GetModuleHandle(moduleName);
                if (moduleHandle == IntPtr.Zero)
                    return false;

                return (GetProcAddress(moduleHandle, methodName) != IntPtr.Zero);
            }
        }
#endif
    }
}
