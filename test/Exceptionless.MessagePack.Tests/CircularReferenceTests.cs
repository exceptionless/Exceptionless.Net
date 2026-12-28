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
        [InlineData("own inner error")]
        [InlineData("shared data")]
        [InlineData("custom object")]
        [InlineData("custom parent and child")]
        [InlineData("list in itself")]
        [InlineData("dictionary in itself")]
        [InlineData("array in itself")]
        [InlineData("long chain")]
        [InlineData("dense graph")]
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
        public void Serialize_CircularData_WritesNullWhereLoopCloses() {
            // Arrange
            var ev = CreateCircularEvent("two models");

            // Act
            var actual = RoundTrip(ev);

            // Assert
            var error = Assert.IsType<Dictionary<object, object>>(actual.Data["a"]);
            Assert.Equal("error", error["Message"]);
            var errorData = Assert.IsType<Dictionary<object, object>>(error["Data"]);
            Assert.Null(errorData["b"]);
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

        [Fact]
        public void Serialize_CustomObjectLoop_KeepsObjectsOutsideLoop() {
            // Arrange
            var shared = new Node { Name = "shared" };
            var parent = new Node { Name = "parent" };
            parent.Links.Add(new Node { Name = "first", Parent = parent, Owner = shared });
            parent.Links.Add(new Node { Name = "second", Parent = parent, Owner = shared });
            var ev = new Event { Data = { ["a"] = parent, ["b"] = shared, ["c"] = parent } };

            // Act
            var actual = RoundTrip(ev);

            // Assert
            Assert.Equal("shared", Assert.IsType<Dictionary<object, object>>(actual.Data["b"])["Name"]);
            foreach (string key in new[] { "a", "c" }) {
                var links = Assert.IsType<object[]>(Assert.IsType<Dictionary<object, object>>(actual.Data[key])["Links"]);
                Assert.Equal(2, links.Length);
                foreach (object link in links) {
                    var child = Assert.IsType<Dictionary<object, object>>(link);
                    Assert.Null(child["Parent"]);
                    Assert.Equal("shared", Assert.IsType<Dictionary<object, object>>(child["Owner"])["Name"]);
                }
            }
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
                case "own inner error":
                    ev.Data["a"] = error;
                    error.Inner = error;
                    break;
                case "shared data":
                    ev.Data["a"] = "a";
                    ev.Data[Event.KnownDataKeys.Error] = error;
                    error.Data = ev.Data;
                    break;
                case "custom object":
                    var node = new Node { Name = "node" };
                    node.Links.Add(node);
                    ev.Data["a"] = node;
                    break;
                case "custom parent and child":
                    var parent = new Node { Name = "parent" };
                    parent.Links.Add(new Node { Name = "child", Parent = parent });
                    ev.Data["a"] = parent;
                    break;
                case "list in itself":
                    var list = new List<object>();
                    list.Add(list);
                    ev.Data["a"] = list;
                    break;
                case "dictionary in itself":
                    var dictionary = new Dictionary<string, object>();
                    dictionary["self"] = dictionary;
                    ev.Data["a"] = dictionary;
                    break;
                case "array in itself":
                    var array = new object[1];
                    array[0] = array;
                    ev.Data["a"] = array;
                    break;
                case "long chain":
                    var last = new Node { Name = "0" };
                    for (int index = 1; index < 50000; index++)
                        last = new Node { Name = "n", Parent = last };
                    ev.Data["a"] = last;
                    break;
                case "dense graph":
                    // Following every path through these would never finish.
                    var nodes = new List<Node>();
                    for (int index = 0; index < 100; index++)
                        nodes.Add(new Node { Name = "n" });
                    foreach (var item in nodes)
                        item.Links.AddRange(nodes);
                    ev.Data["a"] = nodes[0];
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }

            ev.Data["z"] = "last";
            return ev;
        }

        public class Node {
            public string Name { get; set; }
            public Node Owner { get; set; }
            public Node Parent { get; set; }
            public List<Node> Links { get; set; } = new List<Node>();
        }
    }
}
