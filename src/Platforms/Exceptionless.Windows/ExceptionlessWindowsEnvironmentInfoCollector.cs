using System;
using System.Diagnostics;
using Exceptionless.Logging;
using Exceptionless.Models.Data;
using Exceptionless.Services;

namespace Exceptionless {
    public class ExceptionlessWindowsEnvironmentInfoCollector : DefaultEnvironmentInfoCollector {
        protected override bool RequiresEnvironmentInfoSnapshot => true;

        public ExceptionlessWindowsEnvironmentInfoCollector(ExceptionlessConfiguration config, IExceptionlessLog log) : base(config, log) { }

        protected override void PopulateAdditionalInfo(EnvironmentInfo info, Process process) {
            try {
                info.Data["Handles"] = process.HandleCount;
                info.Data["UserObjects"] = User32NativeMethods.GetGuiResources(process.Handle, (int)User32NativeMethods.UIFlags.UserObjectCount);
                info.Data["GDIObjects"] = User32NativeMethods.GetGuiResources(process.Handle, (int)User32NativeMethods.UIFlags.GDIObjectCount);
                info.Data["UserObjectsPeak"] = User32NativeMethods.GetGuiResources(process.Handle, (int)User32NativeMethods.UIFlags.UserObjectsPeakCount);
                info.Data["GDIObjectsPeak"] = User32NativeMethods.GetGuiResources(process.Handle, (int)User32NativeMethods.UIFlags.GDIObjectsPeakCount);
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

        private static class User32NativeMethods {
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
            [System.Runtime.InteropServices.DllImport("User32.dll")]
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
