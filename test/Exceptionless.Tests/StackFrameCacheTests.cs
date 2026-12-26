using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace Exceptionless.Tests {
    public class StackFrameCacheTests {
        private sealed class Trace : StackTrace {
            private readonly StackFrame[] _frames;
            public Trace(params StackFrame[] frames) => _frames = frames;
            public override StackFrame[] GetFrames() => _frames;
        }

        private sealed class Frame : StackFrame {
            private readonly MethodBase _method;
            public Frame(string name) => _method = typeof(StackFrameCacheTests).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
            public override MethodBase GetMethod() => _method;
            public override string GetFileName() => "capture.cs";
            public override int GetFileLineNumber() => 42;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Hidden() { }
        private static void Visible(string value) { }

        [Fact]
        public void GetFrames_WithHiddenMethod_ShowsItOnlyAsTheLastFrame() {
            // Arrange
            var hidden = new Frame(nameof(Hidden));
            var visible = new Frame(nameof(Visible));

            // Act
            var frames = EnhancedStackTrace.GetFrames(new Trace(hidden, visible, hidden));
            var framesWithoutTrailingHidden = EnhancedStackTrace.GetFrames(new Trace(hidden, visible));

            // Assert
            Assert.Equal(2, frames.Count);
            Assert.Equal(nameof(Visible), frames[0].MethodInfo.Name);
            Assert.Equal(nameof(Hidden), frames[1].MethodInfo.Name);
            Assert.Single(framesWithoutTrailingHidden);
        }

        [Fact]
        public void GetFrames_WithConcurrentTraces_KeepsRecursionCountsSeparate() {
            // Arrange
            var frame = new Frame(nameof(Visible));

            // Act & Assert
            Parallel.For(0, 100, i => {
                var trace = i % 2 == 0 ? new Trace(frame, frame, frame) : new Trace(frame);
                var result = Assert.Single(EnhancedStackTrace.GetFrames(trace));
                Assert.Equal(i % 2 == 0 ? 2 : 0, result.MethodInfo.RecurseCount);
                Assert.Equal(42, result.GetFileLineNumber());
                Assert.Contains("value", result.ToString());
            });
        }
    }
}
