using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Exceptionless.Logging;
using Exceptionless.Models.Data;
using Exceptionless.Services;

namespace Exceptionless {
    public class ExceptionlessWindowsEnvironmentInfoCollector : DefaultEnvironmentInfoCollector {
        protected override bool RequiresEnvironmentInfoSnapshot => true;

        public ExceptionlessWindowsEnvironmentInfoCollector(ExceptionlessConfiguration config, IExceptionlessLog log) : base(config, log) { }

        // Reading PrivateMemorySize64 or HandleCount can trigger a system-wide process query on Windows.
        protected override long GetProcessMemorySize(Process process) {
            return NativeMethods.GetPrivateBytes() ?? base.GetProcessMemorySize(process);
        }

        protected override void PopulateAdditionalInfo(EnvironmentInfo info, Process process) {
            try {
                info.Data["Handles"] = NativeMethods.GetHandleCount() ?? process.HandleCount;
                if (NativeMethods.CurrentProcess is IntPtr handle) {
                    info.Data["UserObjects"] = NativeMethods.GetGuiResources(handle, (int)NativeMethods.UIFlags.UserObjectCount);
                    info.Data["GDIObjects"] = NativeMethods.GetGuiResources(handle, (int)NativeMethods.UIFlags.GDIObjectCount);
                    info.Data["UserObjectsPeak"] = NativeMethods.GetGuiResources(handle, (int)NativeMethods.UIFlags.UserObjectsPeakCount);
                    info.Data["GDIObjectsPeak"] = NativeMethods.GetGuiResources(handle, (int)NativeMethods.UIFlags.GDIObjectsPeakCount);
                }
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(ExceptionlessWindowsEnvironmentInfoCollector), "Unable to get process handles, User objects, or GDI objects. Error message: {0}", ex.Message);
            }

            try {
#if WINFORMS
                info.Data["OpenFormCount"] = System.Windows.Forms.Application.OpenForms.Count;
#elif WPF
                // Never wait for the dispatcher while reporting a background error.
                System.Windows.Application app = System.Windows.Application.Current;
                if (app is not null && app.Dispatcher.CheckAccess())
                    info.Data["OpenWindowCount"] = app.Windows.Count;
#endif
            } catch (Exception ex) {
                Log.FormattedWarn(typeof(ExceptionlessWindowsEnvironmentInfoCollector), "Unable to get the open window count. Error message: {0}", ex.Message);
            }
        }

        private static class NativeMethods {
            // The Windows pseudo handle stays valid without opening or closing a handle for each report.
            public static readonly IntPtr? CurrentProcess = Environment.OSVersion.Platform is PlatformID.Win32NT ? GetCurrentProcess() : null;
            private static readonly uint _memoryCountersSize = (uint)Marshal.SizeOf<ProcessMemoryCountersEx>();

            public static long? GetPrivateBytes() {
                if (CurrentProcess is IntPtr handle && GetProcessMemoryInfo(handle, out ProcessMemoryCountersEx counters, _memoryCountersSize))
                    return (long)counters.PrivateUsage;

                return null;
            }

            public static int? GetHandleCount() {
                if (CurrentProcess is IntPtr handle && GetProcessHandleCount(handle, out uint count))
                    return (int)count;

                return null;
            }

            [DllImport("Kernel32.dll")]
            private static extern IntPtr GetCurrentProcess();

            [DllImport("Kernel32.dll")]
            private static extern bool GetProcessHandleCount(IntPtr process, out uint count);

            [DllImport("Psapi.dll")]
            private static extern bool GetProcessMemoryInfo(IntPtr process, out ProcessMemoryCountersEx counters, uint size);

            [StructLayout(LayoutKind.Sequential)]
            private struct ProcessMemoryCountersEx {
                public uint Size;
                public uint PageFaultCount;
                public nuint PeakWorkingSetSize;
                public nuint WorkingSetSize;
                public nuint QuotaPeakPagedPoolUsage;
                public nuint QuotaPagedPoolUsage;
                public nuint QuotaPeakNonPagedPoolUsage;
                public nuint QuotaNonPagedPoolUsage;
                public nuint PagefileUsage;
                public nuint PeakPagefileUsage;
                public nuint PrivateUsage;
            }

            #region User32

            /// <summary>
            /// <para>
            /// Retrieves the count of handles to graphical user interface
            /// (GUI) objects in use by the specified process.
            /// </para>
            /// API reference: <see href="https://docs.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getguiresources"/>
            /// </summary>
            /// <param name="hProcess"></param>
            /// <param name="uiFlags"></param>
            /// <returns></returns>
            [DllImport("User32.dll")]
            public static extern int GetGuiResources(IntPtr hProcess, uint uiFlags);

            #endregion

            /// <summary>
            /// Enum representing the possible values to pass to <see cref="GetGuiResources(IntPtr, UInt32)"/>.
            /// </summary>
            public enum UIFlags {
                /// <summary>
                /// Return the count of GDI objects.
                /// </summary>
                GDIObjectCount = 0,
                /// <summary>
                /// Return the count of USER objects.
                /// </summary>
                UserObjectCount = 1,
                /// <summary>
                /// Return the peak count of GDI objects.
                /// </summary>
                GDIObjectsPeakCount = 2,
                /// <summary>
                /// Return the peak count of USER objects.
                /// </summary>
                UserObjectsPeakCount = 4,
            }

        }
    }
}
