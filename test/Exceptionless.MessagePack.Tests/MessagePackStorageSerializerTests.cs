using System;
using System.IO;
using System.Runtime.InteropServices;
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

        [Fact]
        public override void CanSerializeEnvironmentInfo() {
            base.CanSerializeEnvironmentInfo();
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
        public void Deserialize_ProcessArchitectureIsString_ReturnsString() {
            // Arrange
            var info = new EnvironmentInfo { MachineName = "test" };
            info.Data["ProcessArchitecture"] = "X64";
            info.Data["RuntimeFramework"] = ".NETCoreApp,Version=v10.0";

            // Act
            var result = RoundTrip(info);

            // Assert
            Assert.Equal("X64", result.Data["ProcessArchitecture"]);
            Assert.Equal(".NETCoreApp,Version=v10.0", result.Data["RuntimeFramework"]);
            Assert.Equal("test", result.MachineName);
        }

        [Theory]
        [InlineData(Architecture.Arm64)]
        [InlineData((byte)Architecture.Arm64)]
        public void Deserialize_ProcessArchitectureIsInteger_ReturnsArchitecture(object value) {
            // Arrange
            // Older versions stored the enum value, which is written as an integer. Its size depends on the version.
            var info = new EnvironmentInfo { MachineName = "test" };
            info.Data["ProcessArchitecture"] = value;
            info.Data["RuntimeFramework"] = ".NETCoreApp,Version=v10.0";

            // Act
            var result = RoundTrip(info);

            // Assert
            Assert.Equal(Architecture.Arm64, result.Data["ProcessArchitecture"]);
            Assert.Equal(".NETCoreApp,Version=v10.0", result.Data["RuntimeFramework"]);
            Assert.Equal("test", result.MachineName);
        }

        [Fact]
        public void Deserialize_ProcessArchitectureIsTooLargeForEnum_ReturnsNumber() {
            // Arrange
            var info = new EnvironmentInfo { MachineName = "test" };
            info.Data["ProcessArchitecture"] = Int64.MaxValue;

            // Act
            var result = RoundTrip(info);

            // Assert
            Assert.Equal(Int64.MaxValue, result.Data["ProcessArchitecture"]);
            Assert.Equal("test", result.MachineName);
        }

        [Fact]
        public void Deserialize_DataIsNull_ReadsRemainingMembers() {
            // Arrange
            var ev = new Event {
                Type = Event.KnownTypes.Log,
                Message = "Testing",
                Data = null,
                ReferenceId = "1234567890"
            };

            // Act
            var result = RoundTrip(ev);

            // Assert
            Assert.Null(result.Data);
            Assert.Equal(Event.KnownTypes.Log, result.Type);
            Assert.Equal("Testing", result.Message);
            Assert.Equal("1234567890", result.ReferenceId);
        }

        private T RoundTrip<T>(T value) {
            var serializer = Resolver.Resolve<IStorageSerializer>();
            using (var stream = new MemoryStream()) {
                serializer.Serialize(value, stream);
                stream.Position = 0;
                return serializer.Deserialize<T>(stream);
            }
        }
    }
}
