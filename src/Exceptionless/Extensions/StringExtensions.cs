using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Exceptionless.Extensions {
    public static class StringExtensions {
        public static bool AnyWildcardMatches(this string value, IEnumerable<string> patternsToMatch, bool ignoreCase = true) {
            if (patternsToMatch == null || value == null)
                return false;

            return patternsToMatch.Any(pattern => IsPatternMatch(value, pattern, ignoreCase));
        }

        internal static bool IsPatternMatch(this string value, string pattern, bool ignoreCase = true) {
            if (pattern == null)
                return value == null;

            if (pattern.Equals("*"))
                return true;

            if (value == null)
                return false;

            bool startsWithWildcard = pattern.StartsWith("*");
            if (startsWithWildcard)
                pattern = pattern.Substring(1);

            bool endsWithWildcard = pattern.EndsWith("*");
            if (endsWithWildcard)
                pattern = pattern.Substring(0, pattern.Length - 1);
            
            var comparison = ignoreCase ? StringComparison.InvariantCultureIgnoreCase : StringComparison.InvariantCulture;
            if (startsWithWildcard && endsWithWildcard)
                return value.IndexOf(pattern ?? "", comparison) >= 0;

            if (startsWithWildcard)
                return value.EndsWith(pattern, comparison);

            if (endsWithWildcard)
                return value.StartsWith(pattern, comparison);

            return String.Equals(value, pattern, comparison);
        }

        internal static string[] SplitAndTrim(this string input, params char[] separator) {
            if (String.IsNullOrEmpty(input))
                return new string[0];

            var result = input.Split(separator, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < result.Length; i++)
                result[i] = result[i].Trim();

            return result;
        }

        internal static bool ToBoolean(this string input, bool @default = false) {
            if (String.IsNullOrWhiteSpace(input))
                return @default;

            string trimmed = input.Trim();
            if (bool.TryParse(trimmed, out bool value))
                return value;

            if (String.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase) || String.Equals(trimmed, "1", StringComparison.Ordinal))
                return true;

            if (String.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase) || String.Equals(trimmed, "0", StringComparison.Ordinal))
                return false;

            return @default;
        }

        internal static string ToHex(this IEnumerable<byte> bytes) {
            var sb = new StringBuilder();
            foreach (byte b in bytes)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        internal static bool IsValidIdentifier(this string value) {
            if (value == null)
                return false;

            for (int index = 0; index < value.Length; index++) {
                if (!Char.IsLetterOrDigit(value[index]) && value[index] != '-')
                    return false;
            }

            return true;
        }

        /// <summary>Compute hash on input string</summary>
        /// <param name="input">The string to compute hash on.</param>
        /// <param name="algorithm"> </param>
        /// <returns>The hash as a hexadecimal String.</returns>
        internal static string ComputeHash(this string input, HashAlgorithm algorithm) {
            if (String.IsNullOrEmpty(input))
                throw new ArgumentNullException(nameof(input));

            byte[] data = algorithm.ComputeHash(Encoding.Unicode.GetBytes(input));

            return ToHex(data);
        }

        /// <summary>Compute SHA256 hash on input string</summary>
        /// <param name="input">The string to compute hash on.</param>
        /// <returns>The hash as a hexadecimal String.</returns>
        internal static string ToSHA256(this string input) {
            return ComputeHash(input, SHA256.Create());
        }
    }
}
