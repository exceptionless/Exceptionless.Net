using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Exceptionless.Dependency;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Serializer;
using Exceptionless.Tests.Serializer;
using Xunit;

namespace Exceptionless.MessagePack.Tests {
    public class MessagePackStorageSerializerTests : StorageSerializerTestBase {
        private const string LegacyRawJsonPrefix = "\u001Eexceptionless:raw-json:";

        public MessagePackStorageSerializerTests() {
            Resolver.Register<IStorageSerializer>(new MessagePackStorageSerializer(Resolver));
        }

        [Fact]
        public override void CanSerializeTraceLogEntries() {
            base.CanSerializeTraceLogEntries();
        }

        [Fact(Skip = "This test is flakey cross platform")]
        public override void CanSerializeEnvironmentInfo() {
            base.CanSerializeEnvironmentInfo();
        }

        [Fact]
        public void Serialize_WithStringProcessArchitecture_RoundTripsEnvironmentInfo() {
            // Arrange
            var environment = new EnvironmentInfo();
            environment.Data["ProcessArchitecture"] = "Arm64";
            var original = new Event { Data = { [Event.KnownDataKeys.EnvironmentInfo] = environment } };
            var serializer = Resolver.GetStorageSerializer();
            using var stream = new MemoryStream();

            // Act
            serializer.Serialize(original, stream);
            stream.Position = 0;
            var roundTripped = serializer.Deserialize<Event>(stream);

            // Assert
            var result = Assert.IsType<EnvironmentInfo>(roundTripped.Data[Event.KnownDataKeys.EnvironmentInfo]);
            Assert.Equal("Arm64", result.Data["ProcessArchitecture"]);
        }

        [Fact]
        public override void CanSerializeError() {
            base.CanSerializeError();
        }

        [Fact]
        public override void CanSerializeManualStackingInfo() {
            base.CanSerializeManualStackingInfo();
        }

        [Fact]
        public override void CanSerializeRequestInfo() {
            base.CanSerializeRequestInfo();
        }

        [Fact]
        public override void CanSerializeSimpleDataValues() {
            base.CanSerializeSimpleDataValues();
        }

        [Fact]
        public override void CanSerializeSimpleError() {
            base.CanSerializeSimpleError();
        }

        [Fact]
        public override void CanSerializeSimpleEvent() {
            base.CanSerializeSimpleEvent();
        }

        [Fact]
        public override void CanSerializeTags() {
            base.CanSerializeTags();
        }

        [Fact]
        public override void CanSerializeUserDescription() {
            base.CanSerializeUserDescription();
        }

        [Fact]
        public override void CanSerializeUserInfo() {
            base.CanSerializeUserInfo();
        }

        [Fact]
        public void Serialize_WithFailedObjectSerialization_PreservesErrorStringAcrossStorageRoundTrip() {
            // Arrange
            using var client = new ExceptionlessClient(new ExceptionlessConfiguration(Resolver));
            var original = new Event { Type = Event.KnownTypes.Log };
            original.AddObject(typeof(Event), "failed", client: client);
            string expected = Assert.IsType<string>(original.Data["failed"]);

            // Act
            Event roundTripped;
            using (var stream = new MemoryStream()) {
                Resolver.GetStorageSerializer().Serialize(original, stream);
                stream.Position = 0;
                roundTripped = Resolver.GetStorageSerializer().Deserialize<Event>(stream);
            }

            using var document = JsonDocument.Parse(Resolver.GetJsonSerializer().Serialize(roundTripped));

            // Assert
            Assert.Equal(expected, roundTripped.Data["failed"]);
            Assert.Equal(JsonValueKind.String, document.RootElement.GetProperty("data").GetProperty("failed").ValueKind);
        }

        [Theory]
        [InlineData("{\"value\":true}")]
        [InlineData(LegacyRawJsonPrefix + "{\"value\":true}")]
        public void Serialize_WithLiteralJsonString_PreservesStringAcrossStorageRoundTrip(string text) {
            // Arrange
            var original = new Event {
                Type = Event.KnownTypes.Log,
                Data = { ["literal"] = text }
            };

            // Act
            Event roundTripped;
            using (var stream = new MemoryStream()) {
                Resolver.GetStorageSerializer().Serialize(original, stream);
                stream.Position = 0;
                roundTripped = Resolver.GetStorageSerializer().Deserialize<Event>(stream);
            }

            using var document = JsonDocument.Parse(Resolver.GetJsonSerializer().Serialize(roundTripped));

            // Assert
            Assert.Equal(text, roundTripped.Data["literal"]);
            Assert.Equal(JsonValueKind.String, document.RootElement.GetProperty("data").GetProperty("literal").ValueKind);
        }

        [Fact]
        public void Deserialize_WithLegacyRawJsonMarker_RestoresStructuredValues() {
            // Arrange
            var stored = new Dictionary<string, string> {
                ["object"] = LegacyRawJsonPrefix + "{\"value\":true}",
                ["array"] = LegacyRawJsonPrefix + "[1,null]",
                ["scalar"] = LegacyRawJsonPrefix + "true",
                ["invalid"] = LegacyRawJsonPrefix + "{invalid"
            };
            using var stream = new MemoryStream(global::MessagePack.MessagePackSerializer.Serialize(stored, cancellationToken: TestContext.Current.CancellationToken));

            // Act
            var data = Resolver.GetStorageSerializer().Deserialize<DataDictionary>(stream);
            using var document = JsonDocument.Parse(Resolver.GetJsonSerializer().Serialize(new Event { Data = data }));
            var result = document.RootElement.GetProperty("data");

            // Assert
            Assert.True(result.GetProperty("object").GetProperty("value").GetBoolean());
            Assert.Equal(JsonValueKind.Null, result.GetProperty("array")[1].ValueKind);
            Assert.Equal(stored["scalar"], result.GetProperty("scalar").GetString());
            Assert.Equal(stored["invalid"], result.GetProperty("invalid").GetString());
        }

        [Fact]
        public void Serialize_WithRawJsonValue_PreservesStructureAcrossStorageRoundTrip() {
            // Arrange
            const string json = "{\"type\":\"log\",\"data\":{\"payload\":{"
                + "\"timestamp\":\"2026-07-25T12:34:56.0000000+00:00\","
                + "\"count\":42,\"amount\":1.25,\"enabled\":true,\"items\":[1,null,\"value\"]}}}";
            var jsonSerializer = Resolver.GetJsonSerializer();
            var original = (Event)jsonSerializer.Deserialize(json, typeof(Event));
            object originalPayload = original.Data["payload"];

            // Act
            Event roundTripped;
            using (var stream = new MemoryStream()) {
                Resolver.GetStorageSerializer().Serialize(original, stream);
                stream.Position = 0;
                roundTripped = Resolver.GetStorageSerializer().Deserialize<Event>(stream);
            }

            using var document = JsonDocument.Parse(jsonSerializer.Serialize(roundTripped));
            JsonElement payload = document.RootElement.GetProperty("data").GetProperty("payload");

            // Assert
            Assert.IsType<string>(originalPayload);
            Assert.Equal(JsonValueKind.Object, payload.ValueKind);
            Assert.Equal("2026-07-25T12:34:56.0000000+00:00", payload.GetProperty("timestamp").GetString());
            Assert.Equal(42, payload.GetProperty("count").GetInt32());
            Assert.Equal(1.25m, payload.GetProperty("amount").GetDecimal());
            Assert.True(payload.GetProperty("enabled").GetBoolean());
            Assert.Equal(JsonValueKind.Null, payload.GetProperty("items")[1].ValueKind);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Serialize_WithStructuredExtendedData_PreservesTypedGetters(bool useNativeCollections) {
            // Arrange
            using var client = new ExceptionlessClient(new ExceptionlessConfiguration(Resolver));
            var original = new Event { Type = Event.KnownTypes.Log };
            var payload = new TypedPayload { Count = 7 };
            if (useNativeCollections) {
                var map = new Dictionary<string, object> { ["count"] = 7 };
                original.Data["payload"] = map;
                original.Data["payloads"] = new[] { map };
            } else {
                original.AddObject(payload, "payload", client: client);
                original.AddObject(new[] { payload }, "payloads", client: client);
            }
            var storageSerializer = Resolver.GetStorageSerializer();
            var jsonSerializer = Resolver.GetJsonSerializer();
            using var stream = new MemoryStream();

            // Act
            storageSerializer.Serialize(original, stream);
            stream.Position = 0;
            var restored = storageSerializer.Deserialize<Event>(stream);
            var item = restored.GetDataValue<TypedPayload>("payload", jsonSerializer);
            var items = restored.GetDataValue<TypedPayload[]>("payloads", jsonSerializer);

            // Assert
            Assert.NotNull(item);
            Assert.Equal(7, item.Count);
            Assert.NotNull(items);
            Assert.Equal(7, Assert.Single(items).Count);
        }

        [Fact]
        public void Serialize_WithCaseDistinctNestedRawJsonKeys_PreservesBothKeys() {
            // Arrange
            const string json = /* lang=json */ "{\"type\":\"log\",\"data\":{\"payload\":{\"A\":1,\"a\":2}}}";
            var jsonSerializer = Resolver.GetJsonSerializer();
            var original = (Event)jsonSerializer.Deserialize(json, typeof(Event));

            // Act
            Event roundTripped;
            using (var stream = new MemoryStream()) {
                Resolver.GetStorageSerializer().Serialize(original, stream);
                stream.Position = 0;
                roundTripped = Resolver.GetStorageSerializer().Deserialize<Event>(stream);
            }

            using var document = JsonDocument.Parse(jsonSerializer.Serialize(roundTripped));
            JsonElement payload = document.RootElement.GetProperty("data").GetProperty("payload");

            // Assert
            Assert.Equal(2, payload.EnumerateObject().Count());
            Assert.Equal(1, payload.GetProperty("A").GetInt32());
            Assert.Equal(2, payload.GetProperty("a").GetInt32());
        }

        [Fact]
        public void Serialize_WithRoundTrippedStructuredData_AppliesNestedExclusionsAndDepth() {
            // Arrange
            const string json = /* lang=json */ "{\"type\":\"log\",\"data\":{\"payload\":{\"visible\":\"kept\",\"secret\":\"hidden\",\"nested\":{\"too_deep\":true}}}}";
            var jsonSerializer = Resolver.GetJsonSerializer();
            var original = (Event)jsonSerializer.Deserialize(json, typeof(Event));

            // Act
            Event roundTripped;
            using (var stream = new MemoryStream()) {
                Resolver.GetStorageSerializer().Serialize(original, stream);
                stream.Position = 0;
                roundTripped = Resolver.GetStorageSerializer().Deserialize<Event>(stream);
            }

            using var document = JsonDocument.Parse(jsonSerializer.Serialize(roundTripped, new[] { "secret" }, maxDepth: 3));
            JsonElement payload = document.RootElement.GetProperty("data").GetProperty("payload");

            // Assert
            Assert.Equal("kept", payload.GetProperty("visible").GetString());
            Assert.False(payload.TryGetProperty("secret", out _));
            Assert.False(payload.TryGetProperty("nested", out _));
        }

        public sealed class TypedPayload {
            public int Count { get; set; }
        }
    }
}
