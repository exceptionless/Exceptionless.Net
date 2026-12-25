using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Exceptionless.Models;
using Exceptionless.Models.Data;

namespace Exceptionless.Utility {
    /// <summary>
    /// Builds stack frames from the text of a stack trace, for runtimes such as Native AOT where a frame has no method metadata.
    /// </summary>
    internal static class StackTraceParser {
        // at Namespace.Type.Method[T](Type name, ...) + 0x1f in file:line 1
        private static readonly Regex _frameRegex = new Regex(
            @"^(?<method>[^(]*[^(\s])\((?<parameters>.*?)\)(\s\+\s0x(?<offset>[0-9a-f]{1,8}))?(\sin\s(?<file>.+):line\s(?<line>\d{1,9}))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static StackFrameCollection Parse(string stackTrace) {
            var frames = new StackFrameCollection();
            if (String.IsNullOrEmpty(stackTrace))
                return frames;

            foreach (string line in stackTrace.Split('\n')) {
                string text = line.Trim();

                // Skips separators such as "--- End of stack trace from previous location ---".
                if (text.StartsWith("at ", StringComparison.Ordinal))
                    frames.Add(ParseFrame(text.Substring(3).TrimStart()));
            }

            return frames;
        }

        private static StackFrame ParseFrame(string text) {
            var frame = new StackFrame { ModuleId = -1 };

            var match = _frameRegex.Match(text);
            if (!match.Success) {
                // Keep what we can't parse, like the bare addresses of an app published without stack trace support.
                frame.Name = text;
                return frame;
            }

            PopulateMethod(frame, match.Groups["method"].Value);

            foreach (string parameter in Split(match.Groups["parameters"].Value, ',')) {
                string[] parts = parameter.Trim().Split(' ');
                frame.Parameters.Add(new Parameter { Type = parts[0], Name = parts.Length > 1 ? parts[parts.Length - 1] : null });
            }

            if (match.Groups["offset"].Success)
                frame.Data["NativeOffset"] = Int64.Parse(match.Groups["offset"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

            if (match.Groups["file"].Success) {
                frame.FileName = match.Groups["file"].Value;
                frame.LineNumber = Int32.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture);
            }

            return frame;
        }

        private static void PopulateMethod(Method method, string fullName) {
            int genericStart = fullName.EndsWith("]", StringComparison.Ordinal) ? fullName.IndexOf('[') : -1;
            if (genericStart > 0) {
                foreach (string argument in Split(fullName.Substring(genericStart + 1, fullName.Length - genericStart - 2), ','))
                    method.GenericArguments.Add(argument.Trim());

                fullName = fullName.Substring(0, genericStart);
            }

            var names = Split(fullName, '.');
            int last = names.Count - 1;
            method.Name = names[last];

            // Constructors are named ".ctor" and ".cctor", which leaves an empty name in front of the last one.
            int typeEnd = last;
            if (typeEnd > 0 && names[typeEnd - 1].Length == 0) {
                method.Name = "." + method.Name;
                typeEnd--;
            }

            if (typeEnd == 0)
                return;

            // The text separates nested types with a dot as well. Only compiler generated types and types nested in a generic type
            // can be told apart from a namespace, so any other outer type ends up in the namespace.
            int typeStart = typeEnd - 1;
            while (typeStart > 0 && (names[typeStart].StartsWith("<", StringComparison.Ordinal) || names[typeStart - 1].IndexOf('`') >= 0))
                typeStart--;

            method.DeclaringType = String.Join("+", names.GetRange(typeStart, typeEnd - typeStart));
            if (typeStart > 0)
                method.DeclaringNamespace = String.Join(".", names.GetRange(0, typeStart));
        }

        /// <summary>
        /// Splits on separators that are not inside brackets, such as the comma in "Int32[,]" or a dot in "&lt;A.B&gt;d__1".
        /// </summary>
        private static List<string> Split(string value, char separator) {
            var parts = new List<string>();
            if (value.Length == 0)
                return parts;

            int depth = 0;
            int start = 0;
            for (int i = 0; i < value.Length; i++) {
                char c = value[i];
                if (c == '<' || c == '[')
                    depth++;
                else if (c == '>' || c == ']')
                    depth--;
                else if (c == separator && depth == 0) {
                    parts.Add(value.Substring(start, i - start));
                    start = i + 1;
                }
            }

            parts.Add(value.Substring(start));
            return parts;
        }
    }
}
