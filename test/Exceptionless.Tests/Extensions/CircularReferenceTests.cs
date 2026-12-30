using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Exceptionless.Dependency;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Submission;
using Exceptionless.Tests.Utility;
using Xunit;

namespace Exceptionless.Tests.Extensions {
    // Without cycle protection these tests don't fail individually: the stack overflow ends the whole test process.
    public class CircularReferenceTests {
        [Theory]
        [InlineData("self")]
        [InlineData("two models")]
        [InlineData("inner error")]
        [InlineData("tuple")]
        [InlineData("own inner error")]
        [InlineData("own simple inner error")]
        [InlineData("inner errors")]
        public void GetHashCode_CircularData_OnlyGroupsEqualEvents(string kind) {
            // Arrange
            var events = new[] { "a", "a", "b" }.Select(message => CreateCircularEvent(kind, message)).ToArray();

            // Act
            int[] hashes = events.Select(e => e.GetHashCode()).ToArray();

            // Assert
            Assert.Equal(hashes[0], events[0].GetHashCode());
            Assert.Equal(hashes[0], hashes[1]);
            Assert.NotEqual(hashes[0], hashes[2]);
        }

        [Fact]
        public void GetHashCode_CircularEventWithDifferentData_ReturnsDifferentHash() {
            // Arrange
            var first = CreateCircularEvent("self", "test");
            first.Data["id"] = 1;
            var second = CreateCircularEvent("self", "test");
            second.Data["id"] = 2;

            // Act
            int firstHash = first.GetHashCode();
            int secondHash = second.GetHashCode();

            // Assert
            Assert.NotEqual(firstHash, secondHash);
        }

        [Fact]
        public void GetHashCode_ManyEventsReferringToEachOther_StopsAtLimit() {
            // Arrange
            var values = Enumerable.Range(0, 12).Select(id => new CountingValue()).ToArray();
            var events = values.Select(value => new Event { Data = { ["value"] = value } }).ToArray();
            foreach (var ev in events) {
                for (int index = 0; index < events.Length; index++)
                    ev.Data["event" + index] = events[index];
            }

            // Act
            _ = events[0].GetHashCode();

            // Assert
            Assert.InRange(values.Sum(value => value.HashCount), events.Length, 30000);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(6)]
        [InlineData(7)]
        [InlineData(12)]
        public void GetHashCode_EventsReferringToEachOtherInDifferentKeyOrder_ReturnsSameHash(int count) {
            // Arrange
            var first = CreateConnectedEvent(Enumerable.Range(0, count).ToArray());
            var second = CreateConnectedEvent(Enumerable.Range(0, count).Reverse().ToArray());

            // Act
            int firstHash = first.GetHashCode();
            int secondHash = second.GetHashCode();

            // Assert
            Assert.Equal(firstHash, secondHash);
        }

        [Fact]
        public void GetHashCode_SameModelUnderTwoKeys_HashesBothByContent() {
            // Arrange
            var shared = new Error { Message = "test", Data = { ["id"] = 1 } };
            var first = new Event { Data = { ["a"] = shared, ["b"] = shared } };
            var second = new Event {
                Data = {
                    ["a"] = new Error { Message = "test", Data = { ["id"] = 1 } },
                    ["b"] = new Error { Message = "test", Data = { ["id"] = 1 } }
                }
            };

            // Act
            int firstHash = first.GetHashCode();
            int secondHash = second.GetHashCode();

            // Assert
            Assert.Equal(firstHash, secondHash);
        }

        [Fact]
        public void GetHashCode_ErrorAndRequestInData_HashesByContent() {
            // Arrange
            var events = new[] { 1, 1, 2 }.Select(id => new Event {
                Data = {
                    [Event.KnownDataKeys.Error] = new Error { Message = "test", Data = { ["id"] = id } },
                    [Event.KnownDataKeys.RequestInfo] = new RequestInfo { Path = "/test", Data = { ["id"] = id } }
                }
            }).ToArray();

            // Act
            int[] hashes = events.Select(e => e.GetHashCode()).ToArray();

            // Assert
            Assert.Equal(hashes[0], hashes[1]);
            Assert.NotEqual(hashes[0], hashes[2]);
        }

        [Fact]
        public void GetHashCode_AfterValueThrows_ReturnsSameHash() {
            // Arrange
            var value = new ThrowingValue();
            var ev = new Event { Data = { ["value"] = value } };
            int expected = ev.GetHashCode();

            // Act
            value.Throw = true;
            Assert.Throws<InvalidOperationException>(() => ev.GetHashCode());
            value.Throw = false;
            int actual = ev.GetHashCode();

            // Assert
            Assert.Equal(expected, actual);
        }

        [Fact]
        public void CollectionEquals_CircularData_ComparesByContent() {
            // Arrange
            var first = new Node(1);
            first.Data["loop"] = first;
            var second = new Node(1);
            second.Data["loop"] = second;
            var different = new Node(2);
            different.Data["loop"] = different;

            // Act
            bool equalNodes = first.Equals(second);
            bool differentNodes = first.Equals(different);

            // Assert
            Assert.True(equalNodes);
            Assert.False(differentNodes);
        }

        [Fact]
        public void CollectionEquals_LoopsOfDifferentLength_ReturnsFalse() {
            // Arrange
            var single = new Node(1);
            single.Data["loop"] = single;
            var outer = new Node(1);
            var inner = new Node(1);
            outer.Data["loop"] = inner;
            inner.Data["loop"] = outer;

            // Act
            bool areEqual = single.Equals(outer);
            bool areEqualReversed = outer.Equals(single);

            // Assert
            Assert.False(areEqual);
            Assert.False(areEqualReversed);
            Assert.NotEqual(single.GetHashCode(), outer.GetHashCode());
        }

        [Fact]
        public void Equals_CircularInnerErrors_ComparesByContent() {
            // Arrange
            var data = new DataDictionary();
            var errors = new[] { "a", "a", "b" }.Select(message => {
                var error = new InnerError { Message = message, Data = data };
                error.Inner = error;
                return error;
            }).ToArray();
            var simpleErrors = new[] { "a", "a", "b" }.Select(message => {
                var error = new SimpleInnerError { Message = message, Data = data };
                error.Inner = error;
                return error;
            }).ToArray();

            // Act
            int distinctErrors = errors.Distinct().Count();
            bool equalErrors = errors[0].Equals(errors[1]);
            bool equalSimpleErrors = simpleErrors[0].Equals(simpleErrors[1]);
            bool differentSimpleErrors = simpleErrors[0].Equals(simpleErrors[2]);

            // Assert
            Assert.Equal(2, distinctErrors);
            Assert.True(equalErrors);
            Assert.True(equalSimpleErrors);
            Assert.False(differentSimpleErrors);
        }

        [Theory]
        [InlineData("self")]
        [InlineData("two models")]
        [InlineData("own inner error")]
        public async Task SubmitEvent_CircularData_SendsEvent(string kind) {
            // Arrange
            var submissionClient = new InMemorySubmissionClient();
            using var client = new ExceptionlessClient(c => {
                c.ApiKey = "UNIT_TEST_API_KEY";
                c.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
                c.UseInMemoryStorage();
                c.Resolver.Register<ISubmissionClient>(submissionClient);
            });

            // Act
            client.SubmitEvent(CreateCircularEvent(kind, "test"));
            await client.ProcessQueueAsync();

            // Assert
            var sent = Assert.Single(submissionClient.Events);
            Assert.Equal("test", sent.Message);
            string json = client.Configuration.Resolver.GetJsonSerializer().Serialize(CreateCircularEvent(kind, "test"));
            Assert.Contains("test", json);
        }

        private static Event CreateCircularEvent(string kind, string message) {
            var ev = new Event { Type = Event.KnownTypes.Log, Message = message };
            var error = new Error { Message = message };
            switch (kind) {
                case "self":
                    ev.Data["loop"] = ev;
                    break;
                case "two models":
                    ev.Data["a"] = error;
                    error.Data["b"] = ev;
                    break;
                case "inner error":
                    ev.Data["a"] = error;
                    error.Inner = new InnerError { Data = { ["b"] = error } };
                    break;
                case "own inner error":
                    ev.Data[Event.KnownDataKeys.Error] = error;
                    error.Inner = error;
                    break;
                case "own simple inner error":
                    var simpleError = new SimpleError { Message = message };
                    ev.Data[Event.KnownDataKeys.SimpleError] = simpleError;
                    simpleError.Inner = simpleError;
                    break;
                case "inner errors":
                    ev.Data[Event.KnownDataKeys.Error] = error;
                    error.Inner = new InnerError { Message = "inner", Inner = error };
                    break;
                case "tuple":
                    ev.Data["a"] = Tuple.Create(1, ev);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }

            return ev;
        }

        private class ThrowingValue {
            public bool Throw { get; set; }

            public override int GetHashCode() => Throw ? throw new InvalidOperationException() : 1;

            public override bool Equals(object obj) => ReferenceEquals(this, obj);
        }

        private static Event CreateConnectedEvent(int[] keyOrder) {
            var events = Enumerable.Range(0, keyOrder.Length).Select(id => new Event { Message = "event" + id }).ToArray();
            foreach (var ev in events) {
                foreach (int index in keyOrder)
                    ev.Data["event" + index] = events[index];
            }

            return events[0];
        }

        private class CountingValue {
            public int HashCount { get; private set; }

            // Every path through the events would be hashed without the limit, which never ends.
            public override int GetHashCode() => ++HashCount > 100000 ? throw new InvalidOperationException("Too many events were hashed.") : 1;

            public override bool Equals(object obj) => ReferenceEquals(this, obj);
        }

        // The models still compare Data by reference, so this stands in for one that compares it by content.
        private class Node {
            private readonly int _id;

            public Node(int id) {
                _id = id;
            }

            public DataDictionary Data { get; } = new DataDictionary();

            public override int GetHashCode() => _id ^ Data.GetCollectionHashCode();

            public override bool Equals(object obj) => obj is Node other && _id == other._id && Data.CollectionEquals(other.Data);
        }
    }
}
