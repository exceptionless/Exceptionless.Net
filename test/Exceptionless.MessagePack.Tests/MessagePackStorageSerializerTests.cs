using System.IO;
using Exceptionless.Dependency;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Serializer;
using Exceptionless.Tests.Serializer;
using Xunit;

namespace Exceptionless.MessagePack.Tests {
    public class MessagePackStorageSerializerTests : StorageSerializerTestBase {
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
    }
}
