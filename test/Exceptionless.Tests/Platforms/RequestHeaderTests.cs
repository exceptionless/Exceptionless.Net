using Exceptionless.Dependency;
using Exceptionless.Models.Data;
using Xunit;
#if NET45
using System.Collections.Specialized;
using System.Net.Http;
using System.Web;
using System.Web.Http.Controllers;
using Moq;
#else
using Microsoft.AspNetCore.Http;
#endif

namespace Exceptionless.Tests.Platforms {
    public class RequestHeaderTests {
        public static TheoryData<string, string, string> HeaderNames => new() {
            { "Authorization", "Cookie", "Proxy-Authorization" },
            { "authorization", "cookie", "proxy-authorization" },
            { "aUtHoRiZaTiOn", "CoOkIe", "pRoXy-AuThOrIzAtIoN" }
        };

        private readonly ExceptionlessConfiguration _config = new(DependencyResolver.CreateDefault()) {
            IncludePrivateInformation = false,
            IncludeHeaders = true
        };

#if NET45
        [Theory]
        [MemberData(nameof(HeaderNames))]
        public void WebGetRequestInfo_WithAnyHeaderCasing_OmitsSensitiveHeaders(string authorization, string cookie, string proxyAuthorization) {
            // Arrange
            var headers = new NameValueCollection {
                { authorization, "Bearer secret" },
                { cookie, "session=secret" },
                { proxyAuthorization, "Basic c2VjcmV0" },
                { "X-Trace-Id", "trace-id" }
            };
            var context = new Mock<HttpContextBase>();
            context.SetupGet(c => c.Request.Headers).Returns(headers);

            // Act
            var info = context.Object.GetRequestInfo(_config);

            // Assert
            AssertOnlyTraceHeader(info);
        }

        [Theory]
        [MemberData(nameof(HeaderNames))]
        public void WebApiGetRequestInfo_WithAnyHeaderCasing_OmitsSensitiveHeaders(string authorization, string cookie, string proxyAuthorization) {
            // Arrange
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/");
            request.Headers.Add(authorization, "Bearer secret");
            request.Headers.Add(cookie, "session=secret");
            request.Headers.Add(proxyAuthorization, "Basic c2VjcmV0");
            request.Headers.Add("X-Trace-Id", "trace-id");
            var context = new HttpActionContext {
                ControllerContext = new HttpControllerContext { Request = request }
            };

            // Act
            var info = context.GetRequestInfo(_config);

            // Assert
            AssertOnlyTraceHeader(info);
        }
#else
        [Theory]
        [MemberData(nameof(HeaderNames))]
        public void AspNetCoreGetRequestInfo_WithAnyHeaderCasing_OmitsSensitiveHeaders(string authorization, string cookie, string proxyAuthorization) {
            // Arrange
            var context = new DefaultHttpContext();
            context.Request.Headers[authorization] = "Bearer secret";
            context.Request.Headers[cookie] = "session=secret";
            context.Request.Headers[proxyAuthorization] = "Basic c2VjcmV0";
            context.Request.Headers["X-Trace-Id"] = "trace-id";

            // Act
            var info = context.GetRequestInfo(_config);

            // Assert
            AssertOnlyTraceHeader(info);
        }
#endif

        private static void AssertOnlyTraceHeader(RequestInfo info) {
            var header = Assert.Single(info.Headers);
            Assert.Equal("X-Trace-Id", header.Key);
            Assert.Equal("trace-id", Assert.Single(header.Value));
        }
    }
}
