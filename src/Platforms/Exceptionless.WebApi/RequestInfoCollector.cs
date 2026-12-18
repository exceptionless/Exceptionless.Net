using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.ServiceModel.Channels;
using System.Web.Http.Controllers;
using Exceptionless.Extensions;
using Exceptionless.Models.Data;

namespace Exceptionless.ExtendedData {
    internal static class RequestInfoCollector {
        private const int MAX_DATA_ITEM_LENGTH = 1000;

        public static RequestInfo Collect(HttpActionContext context, ExceptionlessConfiguration config, bool isUnhandledError = false) {
            if (context == null)
                return null;

            var info = new RequestInfo {
                HttpMethod = context.Request.Method.Method
            };

            if (config.IncludeIpAddress)
                info.ClientIpAddress = context.Request.GetClientIpAddress();

            if (context.Request.Headers.UserAgent != null)
                info.UserAgent = context.Request.Headers.UserAgent.ToString();

            if (context.Request.RequestUri != null) {
                info.Host = context.Request.RequestUri.Host;
                info.IsSecure = context.Request.RequestUri.Scheme == "https";
                info.Path = String.IsNullOrEmpty(context.Request.RequestUri.LocalPath) ? "/" : context.Request.RequestUri.LocalPath;
                info.Port = context.Request.RequestUri.Port;
            }

            if (context.Request.Headers.Referrer != null)
                info.Referrer = context.Request.Headers.Referrer.ToString();

            var exclusionList = config.DataExclusions as string[] ?? config.DataExclusions.ToArray();
            if (config.IncludeHeaders)
                info.Headers = context.Request.Headers.ToDictionary(exclusionList);

            if (config.IncludeCookies)
                info.Cookies = context.Request.Headers.GetCookies().ToDictionary(exclusionList);

            if (config.IncludeQueryString)
                info.QueryString = context.Request.RequestUri.ParseQueryString().ToDictionary(exclusionList);

            // POST data collection is not implemented for WebApi due to async complexities and
            // the difficulty of reading the request body without interfering with model binding.
            // Other platforms (AspNetCore, Web) now only collect POST data for unhandled errors.
            // TODO: support getting post data asynchronously.
            //if (config.IncludePostData && isUnhandledError && context.Request.Method != HttpMethod.Get)
            //    info.PostData = GetPostData(context, config, exclusionList);

            return info;
        }

        private static readonly HashSet<string> _ignoredHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "Authorization",
            "Cookie",
            "Host",
            "Method",
            "Path",
            "Proxy-Authorization",
            "Referer",
            "User-Agent"
        };

        private static readonly List<string> _ignoredCookies = new List<string> {
            ".ASPX*",
            "__*",
            "*SessionId*"
        };

        private static readonly List<string> _ignoredFormFields = new List<string> {
            "__*"
        };

        private static Dictionary<string, string[]> ToDictionary(this HttpRequestHeaders headers, string[] exclusions) {
            var d = new Dictionary<string, string[]>();

            foreach (var header in headers) {
                if (String.IsNullOrEmpty(header.Key) || _ignoredHeaders.Contains(header.Key) || header.Key.AnyWildcardMatches(exclusions))
                    continue;

                string[] values = header.Value.Where(hv => hv != null && hv.Length < MAX_DATA_ITEM_LENGTH).ToArray();
                if (values.Length == 0)
                    continue;

                d[header.Key] = values;
            }

            return d;
        }

        private static Dictionary<string, string> ToDictionary(this IEnumerable<CookieHeaderValue> cookies, string[] exclusions) {
            var d = new Dictionary<string, string>();

            foreach (var cookie in cookies) {
                foreach (var innerCookie in cookie.Cookies) {
                    if (innerCookie == null || String.IsNullOrEmpty(innerCookie.Name) || innerCookie.Name.AnyWildcardMatches(_ignoredCookies) || innerCookie.Name.AnyWildcardMatches(exclusions))
                        continue;

                    if (d.ContainsKey(innerCookie.Name))
                        continue;

                    if (innerCookie.Value == null || innerCookie.Value.Length >= MAX_DATA_ITEM_LENGTH)
                        continue;

                    d.Add(innerCookie.Name, innerCookie.Value);
                }
            }

            return d;
        }

        private static Dictionary<string, string> ToDictionary(this NameValueCollection values, string[] exclusions) {
            var d = new Dictionary<string, string>();

            foreach (string key in values.AllKeys) {
                if (String.IsNullOrEmpty(key) || key.AnyWildcardMatches(_ignoredFormFields) || key.AnyWildcardMatches(exclusions))
                    continue;

                try {
                    string value = values.Get(key);
                    if (value == null || value.Length >= MAX_DATA_ITEM_LENGTH)
                        continue;

                    d[key] = value;
                } catch (Exception ex) {
                    d[key] = $"EXCEPTION: {ex.Message}";
                }
            }

            return d;
        }

        public static string GetClientIpAddress(this HttpRequestMessage request) {
            try {
                if (request.Properties.ContainsKey("MS_HttpContext")) {
                    object context = request.Properties["MS_HttpContext"];
                    if (context != null) {
                        PropertyInfo webRequestProperty = context.GetType().GetProperty("Request");
                        if (webRequestProperty != null) {
                            object webRequest = webRequestProperty.GetValue(context, null);
                            PropertyInfo userHostAddressProperty = webRequestProperty.PropertyType.GetProperty("UserHostAddress");
                            if (userHostAddressProperty != null)
                                return userHostAddressProperty.GetValue(webRequest, null) as string;
                        }
                    }
                }

                if (request.Properties.ContainsKey(RemoteEndpointMessageProperty.Name))
                    return ((RemoteEndpointMessageProperty)request.Properties[RemoteEndpointMessageProperty.Name]).Address;
            } catch {}

            return String.Empty;
        }
    }
}