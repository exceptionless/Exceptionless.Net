using System;
using System.Collections.Generic;
using System.IO;
using Exceptionless.Dependency;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Serializer;
using Xunit;

namespace Exceptionless.MessagePack.Tests {
    // Without cycle protection these tests don't fail individually: the stack overflow ends the whole test process.
    public class CircularReferenceTests {
        private readonly MessagePackStorageSerializer _serializer = new MessagePackStorageSerializer(new DefaultDependencyResolver());

        [Theory]
        [InlineData("self")]
        [InlineData("two models")]
        [InlineData("inner error")]
        [InlineData("tuple")]
        [InlineData("list")]
        public void Serialize_CircularData_KeepsRemainingEvent(string kind) {
            // Arrange
            var ev = CreateCircularEvent(kind);

            // Act
            var actual = RoundTrip(ev);
            string json = new DefaultJsonSerializer().Serialize(actual);

            // Assert
            Assert.Equal("test", actual.Message);
            Assert.Equal("reference", actual.ReferenceId);
            Assert.Equal("last", actual.Data["z"]);
            Assert.True(actual.Data.ContainsKey("a"));
            Assert.Contains("reference", json);
        }

        [Fact]
        public void Serialize_CircularData_WritesEmptyDataWhereLoopCloses() {
            // Arrange
            var ev = CreateCircularEvent("two models");

            // Act
            var actual = RoundTrip(ev);

            // Assert
            var error = Assert.IsType<Dictionary<object, object>>(actual.Data["a"]);
            Assert.Equal("error", error["Message"]);
            var errorData = Assert.IsType<Dictionary<object, object>>(error["Data"]);
            var loop = Assert.IsType<Dictionary<object, object>>(errorData["b"]);
            Assert.Equal("test", loop["Message"]);
            Assert.Empty(Assert.IsType<Dictionary<object, object>>(loop["Data"]));
        }

        [Fact]
        public void Serialize_SameModelUnderTwoKeys_WritesBothInFull() {
            // Arrange
            var shared = new Error { Message = "error", Data = { ["id"] = "1" } };
            var ev = new Event { Data = { ["a"] = shared, ["b"] = shared } };

            // Act
            var actual = RoundTrip(ev);

            // Assert
            foreach (string key in new[] { "a", "b" }) {
                var error = Assert.IsType<Dictionary<object, object>>(actual.Data[key]);
                var data = Assert.IsType<Dictionary<object, object>>(error["Data"]);
                Assert.Equal("1", data["id"]);
            }
        }

        [Fact]
        public void Serialize_AfterValueThrows_WritesDataAgain() {
            // Arrange
            var ev = new Event { Data = { [Event.KnownDataKeys.Level] = 1 } };
            Assert.ThrowsAny<Exception>(() => RoundTrip(ev));
            ev.Data[Event.KnownDataKeys.Level] = "Warn";

            // Act
            var actual = RoundTrip(ev);

            // Assert
            Assert.Equal("Warn", actual.Data[Event.KnownDataKeys.Level]);
        }

        private Event RoundTrip(Event ev) {
            using (var stream = new MemoryStream()) {
                _serializer.Serialize(ev, stream);
                stream.Position = 0;
                return _serializer.Deserialize<Event>(stream);
            }
        }

        private static Event CreateCircularEvent(string kind) {
            var ev = new Event { Type = Event.KnownTypes.Log, Message = "test", ReferenceId = "reference" };
            var error = new Error { Message = "error" };
            switch (kind) {
                case "self":
                    ev.Data["a"] = ev;
                    break;
                case "two models":
                    ev.Data["a"] = error;
                    error.Data["b"] = ev;
                    break;
                case "inner error":
                    ev.Data["a"] = error;
                    error.Inner = new InnerError { Data = { ["b"] = error } };
                    break;
                case "tuple":
                    ev.Data["a"] = Tuple.Create(1, ev);
                    break;
                case "list":
                    ev.Data["a"] = new List<object> { ev };
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }

            ev.Data["z"] = "last";
            return ev;
        }
    }
}
