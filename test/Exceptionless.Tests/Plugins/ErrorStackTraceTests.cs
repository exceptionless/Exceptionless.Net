using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Exceptionless.Extensions;
using Exceptionless.Models.Data;
using Xunit;

namespace Exceptionless.Tests.Plugins {
    /// <summary>
    /// Protects which stack frames are reported, because they come from the embedded Demystifier source.
    /// </summary>
    public class ErrorStackTraceTests : PluginTestBase {
        // Keeps every frame on the stack in optimized builds.
        private const MethodImplOptions KeepFrame = MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization;

        public ErrorStackTraceTests(ITestOutputHelper output) : base(output) { }

        [Fact]
        public void ToErrorModel_WithSynchronousCalls_ReportsEachMethodWithItsLocation() {
            // Arrange
            var exception = Capture(Outer);

            // Act
            var error = exception.ToErrorModel(CreateClient());

            // Assert
            Assert.Equal(new[] { $"{nameof(Inner)}(Int32, String)", $"{nameof(Outer)}()", $"{nameof(Capture)}(Action)" }, GetFrames(error));
            Assert.All(error.StackTrace, frame => {
                Assert.EndsWith($"{nameof(ErrorStackTraceTests)}.cs", frame.FileName);
                Assert.True(frame.LineNumber > 0);
            });
        }

        [Fact]
        public void ToErrorModel_WithRecursiveCalls_ReportsRepeatedFramesOnce() {
            // Arrange
            var exception = Capture(StartRecursion);

            // Act
            var error = exception.ToErrorModel(CreateClient());

            // Assert
            Assert.Equal(new[] { $"{nameof(Recurse)}(Int32)", $"{nameof(Recurse)}(Int32)", $"{nameof(StartRecursion)}()", $"{nameof(Capture)}(Action)" }, GetFrames(error));
            Assert.NotEqual(error.StackTrace[0].LineNumber, error.StackTrace[1].LineNumber);
        }

        [Fact]
        public void ToErrorModel_WithGenericMethod_ReportsGenericArguments() {
            // Arrange
            var exception = Capture(CallGeneric);

            // Act
            var error = exception.ToErrorModel(CreateClient());

            // Assert
            Assert.Equal(new[] { $"{nameof(GenericType<int>.Throw)}(TClass, TMethod)", $"{nameof(CallGeneric)}()", $"{nameof(Capture)}(Action)" }, GetFrames(error));
            Assert.Equal($"{nameof(ErrorStackTraceTests)}+{nameof(GenericType<int>)}`1", error.StackTrace[0].DeclaringType);
            Assert.Equal(new[] { "TMethod" }, error.StackTrace[0].GenericArguments);
        }

        [Fact]
        public void ToErrorModel_WithLambda_ReportsCompilerGeneratedMethod() {
            // Arrange
            var exception = Capture(() => throw new InvalidOperationException());

            // Act
            var error = exception.ToErrorModel(CreateClient());

            // Assert
            Assert.Equal(2, error.StackTrace.Count);
            Assert.StartsWith("<" + nameof(ToErrorModel_WithLambda_ReportsCompilerGeneratedMethod) + ">", error.StackTrace[0].Name);
            Assert.Equal(nameof(Capture), error.StackTrace[1].Name);
        }

        [Fact]
        public void ToErrorModel_WithIterator_ReportsIteratorFrame() {
            // Arrange
            var exception = Capture(EnumerateIterator);

            // Act
            var error = exception.ToErrorModel(CreateClient());

            // Assert
            Assert.Equal(new[] { $"<{nameof(Iterator)}>.MoveNext()", $"{nameof(EnumerateIterator)}()", $"{nameof(Capture)}(Action)" }, GetFrames(error));
        }

        [Fact]
        public async Task ToErrorModel_WithAsyncCalls_HidesAsyncPlumbing() {
            // Arrange
            var exception = await CaptureAsync(OuterAsync);

            // Act
            var error = exception.ToErrorModel(CreateClient());

            // Assert
            Assert.Equal(new[] { $"<{nameof(InnerAsync)}>.MoveNext()", $"<{nameof(OuterAsync)}>.MoveNext()", $"<{nameof(CaptureAsync)}>.MoveNext()" }, GetFrames(error));
        }

        [Fact]
        public async Task ToErrorModel_WithAsyncIterator_HidesAsyncPlumbing() {
            // Arrange
            var exception = await CaptureAsync(EnumerateAsyncIterator);

            // Act
            var error = exception.ToErrorModel(CreateClient());

            // Assert
            Assert.Equal(new[] { $"<{nameof(AsyncIterator)}>.MoveNext()", $"<{nameof(EnumerateAsyncIterator)}>.MoveNext()", $"<{nameof(CaptureAsync)}>.MoveNext()" }, GetFrames(error));
        }

        [Fact]
        public async Task ToSimpleErrorModel_WithAsyncIterator_ReportsMoveNext() {
            // Arrange
            var exception = await CaptureAsync(EnumerateAsyncIterator);

            // Act
            var error = exception.ToSimpleErrorModel(CreateClient());

            // Assert
            Assert.Contains($"{nameof(ErrorStackTraceTests)}.{nameof(AsyncIterator)}()+MoveNext()", error.StackTrace);
        }

        /// <summary>
        /// Formats frames without the numbers that the compiler adds to state machine names.
        /// </summary>
        private static IEnumerable<string> GetFrames(Error error) {
            return error.StackTrace.Select(frame => {
                var stateMachine = Regex.Match(frame.DeclaringType, @"\+(<\w+>)d__");
                string prefix = stateMachine.Success ? stateMachine.Groups[1].Value + "." : null;
                return $"{prefix}{frame.Name}({String.Join(", ", frame.Parameters.Select(p => p.Type))})";
            });
        }

        [MethodImpl(KeepFrame)]
        private static Exception Capture(Action action) {
            try {
                action();
                return null;
            } catch (InvalidOperationException ex) {
                return ex;
            }
        }

        private static async Task<Exception> CaptureAsync(Func<Task> action) {
            try {
                await action();
                return null;
            } catch (InvalidOperationException ex) {
                return ex;
            }
        }

        [MethodImpl(KeepFrame)]
        private static void Outer() {
            Inner(1, "text");
        }

        [MethodImpl(KeepFrame)]
        private static void Inner(int number, string text) {
            throw new InvalidOperationException(text + number);
        }

        [MethodImpl(KeepFrame)]
        private static void StartRecursion() {
            Recurse(5);
        }

        [MethodImpl(KeepFrame)]
        private static void Recurse(int remaining) {
            if (remaining is 0)
                throw new InvalidOperationException();

            Recurse(remaining - 1);
        }

        [MethodImpl(KeepFrame)]
        private static void CallGeneric() {
            GenericType<int>.Throw(1, "text");
        }

        private static class GenericType<TClass> {
            [MethodImpl(KeepFrame)]
            public static void Throw<TMethod>(TClass first, TMethod second) {
                throw new InvalidOperationException($"{first}{second}");
            }
        }

        [MethodImpl(KeepFrame)]
        private static void EnumerateIterator() {
            foreach (int _ in Iterator()) { }
        }

        private static IEnumerable<int> Iterator() {
            yield return 1;
            throw new InvalidOperationException();
        }

        private static async Task OuterAsync() {
            await Task.Yield();
            await InnerAsync(1);
        }

        private static async Task InnerAsync(int number) {
            await Task.Yield();
            throw new InvalidOperationException(number.ToString());
        }

        private static async Task EnumerateAsyncIterator() {
            await foreach (int _ in AsyncIterator()) { }
        }

        private static async IAsyncEnumerable<int> AsyncIterator() {
            yield return 1;
            await Task.Yield();
            throw new InvalidOperationException();
        }
    }
}
