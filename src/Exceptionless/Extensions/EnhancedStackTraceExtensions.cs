using System.Collections.Generic;
using System.Reflection;

namespace System.Diagnostics {
    /// <summary>
    /// Keeps our additions out of the embedded Demystifier files, so those can be updated from upstream unchanged.
    /// </summary>
    internal partial class EnhancedStackTrace {
        /// <summary>
        /// Returns the frames that <see cref="GetFrames()"/> does, without resolving a display name for each one.
        /// </summary>
        internal static List<StackFrame> GetVisibleFrames(Exception exception) {
            var visibleFrames = new List<StackFrame>();
            var frames = new StackTrace(exception, true).GetFrames();
            if (frames is null)
                return visibleFrames;

            // Async stacks repeat the same few hidden methods for every await.
            var visibility = new Dictionary<MethodBase, bool>();
            StackFrame previous = null;
            for (int i = 0; i < frames.Length; i++) {
                var method = frames[i]?.GetMethod();
                if (method is null)
                    continue;

                if (!visibility.TryGetValue(method, out bool isVisible))
                    visibility[method] = isVisible = ShowInStackTrace(method);

                // The last frame is always shown.
                if (!isVisible && i < frames.Length - 1)
                    continue;

                if (previous is not null && IsRepeated(previous, frames[i]))
                    continue;

                visibleFrames.Add(previous = frames[i]);
            }

            return visibleFrames;
        }

        private static bool IsRepeated(StackFrame previous, StackFrame current) {
            if (previous.GetFileLineNumber() != current.GetFileLineNumber() ||
                previous.GetFileColumnNumber() != current.GetFileColumnNumber() ||
                !String.Equals(previous.GetFileName(), current.GetFileName()))
                return false;

            var first = previous.GetMethod();
            var second = current.GetMethod();
            return first == second || String.Equals(first.Name, second.Name) &&
                GetMethodDisplayString(first).IsSequentialEquivalent(GetMethodDisplayString(second));
        }
    }
}
