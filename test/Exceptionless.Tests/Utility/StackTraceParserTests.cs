using System;
using System.Linq;
using System.Runtime.CompilerServices;
using Exceptionless.Utility;
using Xunit;

namespace Exceptionless.Tests.Utility {
    public class StackTraceParserTests {
        [Theory]
        [InlineData("GlobalType.Run()", null, "GlobalType", "Run")]
        [InlineData("Acme.Orders.Service.Run()", "Acme.Orders", "Service", "Run")]
        [InlineData("Acme.Orders.Service..ctor()", "Acme.Orders", "Service", ".ctor")]
        [InlineData("Acme.Orders.Service..cctor()", "Acme.Orders", "Service", ".cctor")]
        [InlineData("Acme.Orders.Service.<RunAsync>d__5.MoveNext()", "Acme.Orders", "Service+<RunAsync>d__5", "MoveNext")]
        [InlineData("Program.<>c__DisplayClass2_0.<<Main>b__6>d.MoveNext()", null, "Program+<>c__DisplayClass2_0+<<Main>b__6>d", "MoveNext")]
        [InlineData("Acme.Orders.Service.<Run>g__Local|12_0()", "Acme.Orders", "Service", "<Run>g__Local|12_0")]
        [InlineData("Acme.Orders.Repo`2.Get()", "Acme.Orders", "Repo`2", "Get")]
        [InlineData("Acme.Orders.Repo`2.Nested`1.Get()", "Acme.Orders", "Repo`2+Nested`1", "Get")]
        [InlineData("Acme.Orders.Service.Nested.Run()", "Acme.Orders.Service", "Nested", "Run")]
        public void Parse_WithMethod_SplitsNamespaceTypeAndName(string method, string? expectedNamespace, string expectedType, string expectedName) {
            // Act
            var frame = Assert.Single(StackTraceParser.Parse($"   at {method} + 0x1f"));

            // Assert
            Assert.Equal(expectedNamespace, frame.DeclaringNamespace);
            Assert.Equal(expectedType, frame.DeclaringType);
            Assert.Equal(expectedName, frame.Name);
            Assert.Equal(0x1fL, frame.Data["NativeOffset"]);
            Assert.Equal(-1, frame.ModuleId);
        }

        [Fact]
        public void Parse_WithGenericMethodAndParameters_ReadsTypes() {
            // Act
            var frame = Assert.Single(StackTraceParser.Parse("   at Acme.Service.Run[T,U](T, Int32[,], List`1, String&) + 0x27"));

            // Assert
            Assert.Equal("Run", frame.Name);
            Assert.Equal(new[] { "T", "U" }, frame.GenericArguments);
            Assert.Equal(new[] { "T", "Int32[,]", "List`1", "String&" }, frame.Parameters.Select(p => p.Type));
            Assert.All(frame.Parameters, p => Assert.Null(p.Name));
        }

        [Fact]
        public void Parse_WithFileInfo_ReadsFileLineAndParameterNames() {
            // Act
            var frame = Assert.Single(StackTraceParser.Parse(@"   at Acme.Service.Run(Int32 id, String name) in C:\src in use\Service.cs:line 42"));

            // Assert
            Assert.Equal(@"C:\src in use\Service.cs", frame.FileName);
            Assert.Equal(42, frame.LineNumber);
            Assert.Equal(new[] { "Int32 id", "String name" }, frame.Parameters.Select(p => $"{p.Type} {p.Name}"));
        }

        [Theory]
        [InlineData("app!<BaseAddress>+0xd62f7")]
        [InlineData("callback (https://localhost/app.js:1:23)")]
        public void Parse_WithUnknownFrameFormat_KeepsText(string text) {
            // Act
            var frame = Assert.Single(StackTraceParser.Parse("   at " + text));

            // Assert
            Assert.Equal(text, frame.Name);
            Assert.Null(frame.DeclaringType);
            Assert.Empty(frame.Parameters);
        }

        [Fact]
        public void Parse_WithSeparators_ReturnsOnlyFrames() {
            // Act
            var frames = StackTraceParser.Parse("   at A.B()\r\n--- End of stack trace from previous location ---\r\n   at C.D()\r\n");

            // Assert
            Assert.Equal(new[] { "A.B", "C.D" }, frames.Select(f => $"{f.DeclaringType}.{f.Name}"));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not a stack trace")]
        [InlineData("at ")]
        public void Parse_WithoutFrames_ReturnsEmpty(string? stackTrace) {
            // Act
            var frames = StackTraceParser.Parse(stackTrace);

            // Assert
            Assert.Empty(frames);
        }

        [Fact]
        public void Parse_WithTextFromTheRuntime_MatchesTheException() {
            // Arrange
            var exception = Assert.Throws<InvalidOperationException>(() => Throw(1, "value"));

            // Act
            var frame = StackTraceParser.Parse(exception.StackTrace)[0];

            // Assert
            Assert.Equal(typeof(StackTraceParserTests).Namespace, frame.DeclaringNamespace);
            Assert.Equal(nameof(StackTraceParserTests), frame.DeclaringType);
            Assert.Equal(nameof(Throw), frame.Name);
            Assert.Equal(new[] { "id", "name" }, frame.Parameters.Select(p => p.Name));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Throw(int id, string name) {
            throw new InvalidOperationException(name + id);
        }
    }
}
