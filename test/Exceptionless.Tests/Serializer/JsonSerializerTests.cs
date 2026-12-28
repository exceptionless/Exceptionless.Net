using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using Xunit;
using Exceptionless.Extensions;
using Exceptionless.Json;
using Exceptionless.Models;
using Exceptionless.Models.Data;
using Exceptionless.Serializer;
using Exceptionless.Tests.Log;
using Exceptionless.Tests.Utility;
using LogLevel = Exceptionless.Logging.LogLevel;
using Module = Exceptionless.Models.Data.Module;

namespace Exceptionless.Tests.Serializer {
    public class JsonSerializerTests {
        private readonly TestOutputWriter _writer;
        public JsonSerializerTests(ITestOutputHelper output) {
            _writer = new TestOutputWriter(output);
        }

        protected virtual IJsonSerializer GetSerializer() {
            return new DefaultJsonSerializer();
        }

        [Theory]
        [InlineData(0)]
        [InlineData(10)]
        public void Serialize_CyclicGraph_OmitsBackReferenceAndPreservesSharedChildren(int maxDepth) {
            // Arrange
            var child = new CycleFixtureChild();
            var parent = new { Name = "root", Child = child, Alias = child };
            child.Parent = parent;

            // Act
            using var document = JsonDocument.Parse(GetSerializer().Serialize(parent, maxDepth: maxDepth, continueOnSerializationError: false));

            // Assert
            JsonElement GetProperty(JsonElement value, string name) =>
                value.EnumerateObject().Single(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;

            Assert.Equal("root", GetProperty(document.RootElement, "name").GetString());
            foreach (string property in new[] { "child", "alias" }) {
                var value = GetProperty(document.RootElement, property);
                Assert.Equal("child", GetProperty(value, "name").GetString());
                Assert.DoesNotContain(value.EnumerateObject(), p => p.Name.Equals("parent", StringComparison.OrdinalIgnoreCase));
                Assert.Equal(JsonValueKind.Null, GetProperty(value, "note").ValueKind);
            }
        }

        private sealed class CycleFixtureChild {
            public string Name { get; set; } = "child";
            public object Parent { get; set; }
            public string Note { get; set; }
        }

        [Theory]
        [InlineData(0, false)]
        [InlineData(10, false)]
        [InlineData(0, true)]
        [InlineData(10, true)]
        public void Serialize_CyclicCollections_OmitsOnlyBackReferences(int maxDepth, bool eventData) {
            // Arrange
            var values = new List<object>();
            IDictionary<string, object> data = eventData ? new DataDictionary() : new Dictionary<string, object>();
            data["items"] = values;
            data["name"] = "root";
            data["self"] = data;
            values.Add(values);
            values.Add(data);
            values.Add("kept");

            // Act
            using var document = JsonDocument.Parse(GetSerializer().Serialize(data, maxDepth: maxDepth, continueOnSerializationError: false));

            // Assert
            Assert.Equal("root", document.RootElement.GetProperty("name").GetString());
            Assert.False(document.RootElement.TryGetProperty("self", out _));
            var items = document.RootElement.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal("kept", items[0].GetString());
        }

        [Theory]
        [InlineData(0)]
        [InlineData(10)]
        public void Serialize_WithLegacyIgnoreAttribute_OmitsDecoratedMembers(int maxDepth) {
            // Arrange
            var serializer = GetSerializer();
            var value = new LegacyIgnoreFixture();

            // Act
            using var document = JsonDocument.Parse(serializer.Serialize(value, maxDepth: maxDepth));

            // Assert
            Assert.Equal("visible", document.RootElement.GetProperty("public_field").GetString());
            Assert.False(document.RootElement.TryGetProperty("ignored_field", out _));
            Assert.False(document.RootElement.TryGetProperty("ignored_property", out _));
            Assert.False(document.RootElement.TryGetProperty("ignored_data_member", out _));
            Assert.False(document.RootElement.TryGetProperty("non_serialized_field", out _));
        }

        private sealed class LegacyIgnoreFixture {
            public string PublicField = "visible";

            [ExceptionlessIgnore]
            public string IgnoredField = "synthetic field";

            [ExceptionlessIgnore]
            public string IgnoredProperty { get; set; } = "synthetic property";

            [IgnoreDataMember]
            public string IgnoredDataMember { get; set; } = "synthetic data member";

            [NonSerialized]
            public string NonSerializedField = "synthetic non-serialized field";
        }

        [Fact]
        public void Serialize_DataContract_OmitsMembersWithoutDataMember() {
            // Arrange
            var value = new DataContractFixture();

            // Act
            string json = GetSerializer().Serialize(value);

            // Assert
            Assert.Equal("{\"visible\":\"visible\"}", json);
        }

        [DataContract]
        private sealed class DataContractFixture {
            [DataMember]
            public string Visible { get; set; } = "visible";

            public string NotAMember { get; set; } = "synthetic secret";
        }

        public static TheoryData<string> UnsupportedValues => new TheoryData<string> { "type", "pointer", "grid", "ambiguous names" };

        [Theory]
        [MemberData(nameof(UnsupportedValues))]
        public void Serialize_EventsWithUnsupportedValue_OmitsOnlyThatValue(string kind) {
            // Arrange
            object unsupported = kind switch {
                "type" => typeof(string),
                "pointer" => new IntPtr(5),
                "grid" => new[,] { { 1, 2 } },
                _ => new { Name = "a", name = "b" }
            };

            var events = new List<Event> {
                new Event { Message = "first", Data = { ["direct"] = unsupported, ["model"] = new { Value = unsupported, Kept = 1 }, ["last"] = "kept" } },
                new Event { Message = "second" }
            };

            // Act
            string json = GetSerializer().Serialize(events);

            // Assert
            using var document = JsonDocument.Parse(json);
            var data = document.RootElement[0].GetProperty("data");
            Assert.Equal("{\"model\":{\"kept\":1},\"last\":\"kept\"}", data.GetRawText());
            Assert.Equal("second", document.RootElement[1].GetProperty("message").GetString());
        }

        [Fact]
        public void Serialize_ConditionalJsonIgnore_OmitsOnlyMatchingValues() {
            // Arrange
            var values = new[] { new ConditionalIgnoreFixture(), new ConditionalIgnoreFixture { Optional = "set" } };

            // Act
            string json = GetSerializer().Serialize(values);

            // Assert
            Assert.Equal("[{\"always\":null},{\"optional\":\"set\",\"always\":null}]", json);
        }

        private sealed class ConditionalIgnoreFixture {
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string Optional { get; set; }

            public string Always { get; set; }
        }

        [Fact]
        public void Serialize_NonFiniteNumbers_WritesNamedLiterals() {
            // Arrange
            var data = new DataDictionary { ["ratio"] = Double.NaN, ["limit"] = Single.PositiveInfinity };

            // Act
            string json = GetSerializer().Serialize(data);

            // Assert
            Assert.Equal("{\"ratio\":\"NaN\",\"limit\":\"Infinity\"}", json);
        }

        [Fact]
        public void Serialize_EnumerableThatThrows_KeepsItemsReadBeforeTheError() {
            // Arrange
            static IEnumerable<int> GetValues() {
                yield return 1;
                throw new InvalidOperationException("Synthetic enumeration failure.");
            }

            // Act
            string json = GetSerializer().Serialize(new { Values = GetValues(), Last = "kept" });

            // Assert
            Assert.Equal("{\"values\":[1],\"last\":\"kept\"}", json);
        }

        [Fact]
        public void Serialize_ExpandoObjectWithCycle_OmitsOnlyBackReference() {
            // Arrange
            IDictionary<string, object> value = new System.Dynamic.ExpandoObject();
            value["Name"] = "root";
            value["Self"] = value;
            value["Last"] = "kept";

            // Act
            string json = GetSerializer().Serialize(new { Value = value });

            // Assert
            Assert.Equal("{\"value\":{\"Name\":\"root\",\"Last\":\"kept\"}}", json);
        }

        [Fact]
        public void Serialize_UnlimitedDepth_TruncatesWhereTheWriterStops() {
            // Arrange
            var root = new NestedModel { Message = "root" };
            var current = root;
            for (int index = 0; index < 100; index++)
                current = current.Nested = new NestedModel { Message = "nested" };

            // Act
            string json = GetSerializer().Serialize(root, maxDepth: 0);

            // Assert
            using var document = JsonDocument.Parse(json);
            Assert.Equal("root", document.RootElement.GetProperty("message").GetString());
        }

        [Fact]
        public void Serialize_Event_IsValidJSON() {
            // Arrange
            var ev = new Event {
                Type = Event.KnownTypes.Log,
                Source = "SampleApp",
                Date = new DateTimeOffset(2023, 5, 2, 14, 30, 0, TimeSpan.Zero),
                Tags = { Event.KnownTags.Critical, "tag2" },
                Message = "An error occurred",
                Geo = "40.7128,-74.0060",
                Value = 42.0m,
                Count = 2,
                Data = {
                    ["FirstName"] = "Blake",
                    [Event.KnownDataKeys.Level] = "Warn",
                    [Event.KnownDataKeys.TraceLog] = new List<string> { "log 1" },
                    [Event.KnownDataKeys.UserDescription] = new UserDescription {
                        EmailAddress = "test@example.com",
                        Description = "Test user description"
                    }
                },
                ReferenceId = "ref123"
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(ev);

            // Assert
            Assert.Equal("{\"type\":\"log\",\"source\":\"SampleApp\",\"date\":\"2023-05-02T14:30:00+00:00\",\"tags\":[\"Critical\",\"tag2\"],\"message\":\"An error occurred\",\"geo\":\"40.7128,-74.0060\",\"value\":42.0,\"count\":2,\"data\":{\"FirstName\":\"Blake\",\"@level\":\"Warn\",\"@trace\":[\"log 1\"],\"@user_description\":{\"email_address\":\"test@example.com\",\"description\":\"Test user description\",\"data\":{}}},\"reference_id\":\"ref123\"}", json);
        }

        [Fact]
        public void Serialize_EnvironmentInfo_IsValidJSON() {
            // Arrange
            var environmentInfo = new EnvironmentInfo {
                ProcessorCount = 4,
                TotalPhysicalMemory = 8192,
                AvailablePhysicalMemory = 4096,
                CommandLine = "TestCommandLine",
                ProcessName = "TestProcess",
                ProcessId = "12345",
                ProcessMemorySize = 2048,
                ThreadName = "Thread",
                ThreadId = "67890",
                Architecture = "x64",
                OSName = "Windows",
                OSVersion = "10.0.19042",
                IpAddress = "192.168.1.1",
                MachineName = "Machine",
                InstallId = "InstallId",
                RuntimeVersion = "5.0.0",
                Data = { ["FrameworkDescription"] = "Test" }
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(environmentInfo);

            // Assert
            Assert.Equal("{\"processor_count\":4,\"total_physical_memory\":8192,\"available_physical_memory\":4096,\"command_line\":\"TestCommandLine\",\"process_name\":\"TestProcess\",\"process_id\":\"12345\",\"process_memory_size\":2048,\"thread_name\":\"Thread\",\"thread_id\":\"67890\",\"architecture\":\"x64\",\"o_s_name\":\"Windows\",\"o_s_version\":\"10.0.19042\",\"ip_address\":\"192.168.1.1\",\"machine_name\":\"Machine\",\"install_id\":\"InstallId\",\"runtime_version\":\"5.0.0\",\"data\":{\"FrameworkDescription\":\"Test\"}}", json);
        }

        [Fact]
        public void Serialize_Error_IsValidJSON() {
            // Arrange
            var error = new Error {
                Message = "Test error message",
                Type = "System.Exception",
                Code = "1001",
                Data = {
                    [Error.KnownDataKeys.ExtraProperties] = new { OrderNumber = 10 }
                },
                Inner = new InnerError {
                    Message = "Inner error message",
                    Type = "System.ArgumentException",
                    Code = "2002",
                    StackTrace = new StackFrameCollection
                    {
                        new StackFrame { Name = "InnerMethodName", LineNumber = 20 }
                    }
                },
                StackTrace = new StackFrameCollection
                {
                    new StackFrame
                    {
                        FileName = "TestFile.cs",
                        LineNumber = 20,
                        Column = 5,
                        IsSignatureTarget = true,
                        DeclaringNamespace = "TestNamespace",
                        DeclaringType = "TestClass",
                        Name = "InnerMethodName",
                        ModuleId = 1,
                        Data = { ["StackFrameKey"] = "StackFrameValue" },
                        GenericArguments = new GenericArguments { "T" },
                        Parameters = new ParameterCollection
                        {
                            new Parameter
                            {
                                Name = "param1",
                                Type = "System.String",
                                TypeNamespace = "System",
                                Data = { ["ParameterKey"] = "ParameterValue" },
                                GenericArguments = new GenericArguments { "U" }
                            }
                        }
                    }
                },
                Modules = new ModuleCollection
                {
                    new Module
                    {
                        ModuleId = 1,
                        Name = "TestModule",
                        Version = "1.0.0",
                        IsEntry = true,
                        CreatedDate = new DateTime(2023, 5, 1, 12, 0, 0, DateTimeKind.Utc),
                        ModifiedDate = new DateTime(2023, 5, 2, 12, 0, 0, DateTimeKind.Utc),
                        Data = { ["PublicKeyToken"] = "b03f5f7f11d50a3a" }
                    }
                }
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(error);

            // Assert
            Assert.Equal("{\"modules\":[{\"module_id\":1,\"name\":\"TestModule\",\"version\":\"1.0.0\",\"is_entry\":true,\"created_date\":\"2023-05-01T12:00:00Z\",\"modified_date\":\"2023-05-02T12:00:00Z\",\"data\":{\"PublicKeyToken\":\"b03f5f7f11d50a3a\"}}],\"message\":\"Test error message\",\"type\":\"System.Exception\",\"code\":\"1001\",\"data\":{\"@ext\":{\"order_number\":10}},\"inner\":{\"message\":\"Inner error message\",\"type\":\"System.ArgumentException\",\"code\":\"2002\",\"data\":{},\"inner\":null,\"stack_trace\":[{\"file_name\":null,\"line_number\":20,\"column\":0,\"is_signature_target\":false,\"declaring_namespace\":null,\"declaring_type\":null,\"name\":\"InnerMethodName\",\"module_id\":0,\"data\":{},\"generic_arguments\":[],\"parameters\":[]}],\"target_method\":null},\"stack_trace\":[{\"file_name\":\"TestFile.cs\",\"line_number\":20,\"column\":5,\"is_signature_target\":true,\"declaring_namespace\":\"TestNamespace\",\"declaring_type\":\"TestClass\",\"name\":\"InnerMethodName\",\"module_id\":1,\"data\":{\"StackFrameKey\":\"StackFrameValue\"},\"generic_arguments\":[\"T\"],\"parameters\":[{\"name\":\"param1\",\"type\":\"System.String\",\"type_namespace\":\"System\",\"data\":{\"ParameterKey\":\"ParameterValue\"},\"generic_arguments\":[\"U\"]}]}],\"target_method\":null}", json);
        }

        [Fact]
        public void Serialize_ManualStackingInfo_IsValidJSON() {
            // Arrange
            var manualStackingInfo = new ManualStackingInfo {
                Title = "Test Title",
                SignatureData = new Dictionary<string, string>
                {
                    { "Key1", "Value1" },
                    { "Key2", "Value2" }
                }
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(manualStackingInfo);

            // Assert
            Assert.Equal("{\"title\":\"Test Title\",\"signature_data\":{\"Key1\":\"Value1\",\"Key2\":\"Value2\"}}", json);
        }

        [Fact]
        public void Serialize_RequestInfo_IsValidJSON() {
            // Arrange
            var requestInfo = new RequestInfo {
                UserAgent = "Mozilla/5.0",
                HttpMethod = "GET",
                IsSecure = true,
                Host = "www.example.com",
                Port = 443,
                Path = "/test",
                Referrer = "https://www.google.com",
                ClientIpAddress = "192.168.1.1",
                Headers = new Dictionary<string, string[]>
                {
                    { "Content-Type", new[] { "application/json" } }
                },
                Cookies = new Dictionary<string, string>
                {
                    { "session", "abc123" }
                },
                QueryString = new Dictionary<string, string>
                {
                    { "q", "test" }
                },
                Data =
                {
                    [RequestInfo.KnownDataKeys.Browser] = "Mozilla Firefox",
                    [RequestInfo.KnownDataKeys.BrowserVersion] = "97.0",
                    [RequestInfo.KnownDataKeys.BrowserMajorVersion] = "97",
                    [RequestInfo.KnownDataKeys.Device] = "Desktop",
                    [RequestInfo.KnownDataKeys.OS] = "Windows",
                    [RequestInfo.KnownDataKeys.OSVersion] = "10.0",
                    [RequestInfo.KnownDataKeys.OSMajorVersion] = "10",
                    [RequestInfo.KnownDataKeys.IsBot] = "False"
                }
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(requestInfo);

            // Assert
            Assert.Equal("{\"user_agent\":\"Mozilla/5.0\",\"http_method\":\"GET\",\"is_secure\":true,\"host\":\"www.example.com\",\"port\":443,\"path\":\"/test\",\"referrer\":\"https://www.google.com\",\"client_ip_address\":\"192.168.1.1\",\"headers\":{\"Content-Type\":[\"application/json\"]},\"cookies\":{\"session\":\"abc123\"},\"post_data\":null,\"query_string\":{\"q\":\"test\"},\"data\":{\"@browser\":\"Mozilla Firefox\",\"@browser_version\":\"97.0\",\"@browser_major_version\":\"97\",\"@device\":\"Desktop\",\"@os\":\"Windows\",\"@os_version\":\"10.0\",\"@os_major_version\":\"10\",\"@is_bot\":\"False\"}}", json);
        }

        [Fact]
        public void Serialize_SimpleError_IsValidJSON() {
            // Arrange
            var simpleError = new SimpleError {
                Message = "Test error message",
                Type = "System.Exception",
                StackTrace = "at TestClass.TestMethod()",
                Data =
                {
                    [SimpleError.KnownDataKeys.ExtraProperties] = new { OrderNumber = 10 }
                },
                Inner = new SimpleInnerError {
                    Message = "Inner error message",
                    Type = "System.NullReferenceException",
                    StackTrace = "at InnerTestClass.InnerTestMethod()"
                },
                Modules = new ModuleCollection
                {
                    new Module
                    {
                        ModuleId = 1,
                        Name = "TestModule",
                        Version = "1.0.0",
                        IsEntry = true,
                        CreatedDate = new DateTime(2023, 5, 1, 12, 0, 0, DateTimeKind.Utc),
                        ModifiedDate = new DateTime(2023, 5, 2, 12, 0, 0, DateTimeKind.Utc),
                        Data = { ["PublicKeyToken"] = "b77a5c561934e089" }
                    }
                }
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(simpleError);

            // Assert
            Assert.Equal("{\"modules\":[{\"module_id\":1,\"name\":\"TestModule\",\"version\":\"1.0.0\",\"is_entry\":true,\"created_date\":\"2023-05-01T12:00:00Z\",\"modified_date\":\"2023-05-02T12:00:00Z\",\"data\":{\"PublicKeyToken\":\"b77a5c561934e089\"}}],\"message\":\"Test error message\",\"type\":\"System.Exception\",\"stack_trace\":\"at TestClass.TestMethod()\",\"data\":{\"@ext\":{\"order_number\":10}},\"inner\":{\"message\":\"Inner error message\",\"type\":\"System.NullReferenceException\",\"stack_trace\":\"at InnerTestClass.InnerTestMethod()\",\"data\":{},\"inner\":null}}", json);
        }

        [Fact]
        public void Serialize_UserDescription_IsValidJSON() {
            // Arrange
            var userDescription = new UserDescription {
                EmailAddress = "test@example.com",
                Description = "Test user description"
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(userDescription);

            // Assert
            Assert.Equal("{\"email_address\":\"test@example.com\",\"description\":\"Test user description\",\"data\":{}}", json);
        }

        [Fact]
        public void Serialize_UserInfo_IsValidJSON() {
            // Arrange
            var userInfo = new UserInfo("123", "John Doe") {
                Data = {
                    { "Age", 30 },
                    { "City", "New York" }
                }
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(userInfo);

            // Assert
            Assert.Equal("{\"identity\":\"123\",\"name\":\"John Doe\",\"data\":{\"Age\":30,\"City\":\"New York\"}}", json);
        }


        [Fact]
        public void Serialize_ClientConfiguration_IsValidJSON() {
            // Arrange
            var clientConfiguration = new ClientConfiguration {
                Version = 1,
                Settings =
                {
                    { "@@log:*", "Off" }
                }
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(clientConfiguration);

            // Assert
            Assert.Equal("{\"version\":1,\"settings\":{\"@@log:*\":\"Off\"}}", json);
        }


        [Fact]
        public void Serialize_ModelWithExclusions_ShouldExcludeProperties() {
            // Arrange
            var data = new SampleModel {
                Date = DateTime.Now,
                Message = "Testing"
            };
            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(data, new[] { nameof(SampleModel.Date), nameof(SampleModel.Number), nameof(SampleModel.Rating), nameof(SampleModel.Bool), nameof(SampleModel.DateOffset), nameof(SampleModel.Direction), nameof(SampleModel.Collection), nameof(SampleModel.Dictionary), nameof(SampleModel.Nested) });

            // Assert
            Assert.Equal("{\"message\":\"Testing\"}", json);
        }

        [Fact]
        public void Serialize_ModelWithNestedExclusions_WillExcludeNestedProperties() {
            // Arrange
            var data = new NestedModel {
                Number = 1,
                Message = "Testing",
                Nested = new NestedModel {
                    Message = "Nested",
                    Number = 2
                }
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(data, new[] { nameof(NestedModel.Number) });

            // Assert
            Assert.Equal("{\"message\":\"Testing\",\"nested\":{\"message\":\"Nested\",\"nested\":null}}", json);
        }

        [Fact]
        public void Serialize_ModelWithNullValues_ShouldIncludeNullObjects() {
            // Arrange
            var data = new DefaultsModel();
            var serializer = GetSerializer();
            
            // Act
            string json = serializer.Serialize(data);

            // Assert
            Assert.Equal("{\"number\":0,\"bool\":false,\"message\":null,\"collection\":null,\"dictionary\":null,\"data_dictionary\":null}", json);
        }

        [Fact]
        public void Serialize_ModelWithComplexPropertyNames_ShouldExcludeMultiWordProperties() {
            // Arrange
            var user = new User {
                FirstName = "John",
                LastName = "Doe",
                PasswordHash = "1234567890",
                Billing = new BillingInfo {
                    ExpirationMonth = 10,
                    ExpirationYear = 2020,
                    CardNumberRedacted = "1xxxxxxxx89",
                    EncryptedCardNumber = "9876543210"
                }
            };

            string[] exclusions = new[] { nameof(user.PasswordHash), nameof(user.Billing.CardNumberRedacted), nameof(user.Billing.EncryptedCardNumber) };
            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(user, exclusions, maxDepth: 2);

            // Assert
            Assert.Equal("{\"first_name\":\"John\",\"last_name\":\"Doe\",\"billing\":{\"expiration_month\":10,\"expiration_year\":2020}}", json);
        }

        [Fact]
        public void Serialize_ModelWithDefaultValues_ShouldIncludeDefaultValues() {
            // Arrange
            var data = new SampleModel();
            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(data, new []{ nameof(SampleModel.Date), nameof(SampleModel.DateOffset) });

            // Assert
            Assert.Equal("{\"number\":0,\"rating\":0,\"bool\":false,\"direction\":\"North\",\"message\":null,\"dictionary\":null,\"collection\":null,\"nested\":null}", json);
            
            var model = serializer.Deserialize<SampleModel>(json);
            Assert.Equal(data.Number, model.Number);
            Assert.Equal(data.Bool, model.Bool);
            Assert.Equal(data.Message, model.Message);
            Assert.Equal(data.Collection, model.Collection);
            Assert.Equal(data.Dictionary, model.Dictionary);
            Assert.Equal(data.Nested, model.Nested);
        }

        [Fact]
        public void Serialize_ModelWithDataTypes_ShouldSerializeValues() {
            // Arrange
            var data = new SampleModel {
                Number = 1,
                Rating = 4.50m,
                Bool = true,
                Message = "test",
                Collection = new List<string> { "one" },
                Dictionary = new Dictionary<string, string> { { "key", "value" } },
                Date = DateTime.MaxValue,
                DateOffset = DateTimeOffset.MaxValue
            };

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(data);

            // Assert
            Assert.Equal("{\"number\":1,\"rating\":4.50,\"bool\":true,\"direction\":\"North\",\"date\":\"9999-12-31T23:59:59.9999999\",\"message\":\"test\",\"date_offset\":\"9999-12-31T23:59:59.9999999+00:00\",\"dictionary\":{\"key\":\"value\"},\"collection\":[\"one\"],\"nested\":null}", json);
            
            var model = serializer.Deserialize<SampleModel>(json);
            Assert.Equal(data.Number, model.Number);
            Assert.Equal(data.Bool, model.Bool);
            Assert.Equal(data.Message, model.Message);
            Assert.Equal(data.Collection, model.Collection);
            Assert.Equal(data.Dictionary, model.Dictionary);
            Assert.Equal(data.Nested, model.Nested);
        }

        [Fact]
        public void Serialize_NestedModel_ShouldRespectSetMaxDepth() {
            // Arrange
            var data = new NestedModel {
                Message = "Level 1",
                Nested = new NestedModel {
                    Message = "Level 2",
                    Nested = new NestedModel {
                        Message = "Level 3"
                    }
                }
            };
            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(data, new[] { nameof(NestedModel.Number) }, maxDepth: 2);

            // Assert
            Assert.Equal("{\"message\":\"Level 1\",\"nested\":{\"message\":\"Level 2\"}}", json);
        }

        [Fact]
        public void Serialize_ModelWithNullCollections_ShouldBeSerialized() {
            // Arrange
            var data = new DefaultsModel {
                Collection = null,
                Dictionary = null,
                DataDictionary = null
            };
            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(data, new[] { nameof(DefaultsModel.Message), nameof(DefaultsModel.Bool), nameof(DefaultsModel.Number) });

            // Assert
            Assert.Equal("{\"collection\":null,\"dictionary\":null,\"data_dictionary\":null}", json);
        }

        [Fact]
        public void Serialize_ModelWithEmptyCollections_ShouldBeSerialized() {
            // Arrange
            var data = new DefaultsModel {
                Collection = new Collection<string>(),
                Dictionary = new Dictionary<string, string>(),
                DataDictionary = new DataDictionary()
            };
            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(data, new[] { nameof(DefaultsModel.Message), nameof(DefaultsModel.Bool), nameof(DefaultsModel.Number) });

            // Assert
            Assert.Equal("{\"collection\":[],\"dictionary\":{},\"data_dictionary\":{}}", json);
        }

        [Fact]
        public void Serialize_ModelWithDictionaryValues_ShouldRespectDictionaryKeyNames() {
            // Arrange
            var data = new DefaultsModel {
                Collection = new Collection<string>() { "Collection" },
                Dictionary = new Dictionary<string, string>() { { "ItEm", "Value" } },
                DataDictionary = new DataDictionary() { { "ItEm", "Value" } }
            };
            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(data, new[] { nameof(DefaultsModel.Message), nameof(DefaultsModel.Bool), nameof(DefaultsModel.Number) });

            // Assert
            Assert.Equal("{\"collection\":[\"Collection\"],\"dictionary\":{\"ItEm\":\"Value\"},\"data_dictionary\":{\"ItEm\":\"Value\"}}", json);
        }

        [Fact]
        public void Serialize_ExceptionWithInnerException_ShouldSerializeDeepExceptionWithStackInformation() {
            // Arrange
            try {
                try {
                    try {
                        throw new ArgumentException("This is the innermost argument exception", "wrongArg");
                    }
                    catch (Exception e1) {
                        throw new TargetInvocationException("Target invocation exception.", e1);
                    }
                }
                catch (Exception e2) {
                    throw new TargetInvocationException("Outer Exception. This is some text of the outer exception.", e2);
                }
            }
            catch (Exception ex) {
                var client = CreateClient();
                var error = ex.ToErrorModel(client);
                var ev = new Event {
                    Data = {
                        [Event.KnownDataKeys.Error] = error
                    }
                };

                var serializer = GetSerializer();

                // Act
                string json = serializer.Serialize(ev);

                // Assert
                Assert.Contains($"\"line_number\":{error.Inner.Inner.StackTrace.Single().LineNumber}", json);
            }
        }

        [Fact]
        public void Serialize_PostDataConverter_ShouldHandleRequestInfoConverterPostDataAsJSON() {
            // Arrange
            var requestInfo = new RequestInfo {
                PostData = new { Age = 21 }
            };
            
            string[] propertiesToExclude = typeof(RequestInfo).GetProperties().Select(p => p.Name)
                .Except(new []{ nameof(RequestInfo.PostData) })
                .ToArray();

            var serializer = GetSerializer();

            // Act
            string json = serializer.Serialize(requestInfo, propertiesToExclude);

            // Assert
            Assert.Equal("{\"post_data\":{\"age\":21}}", json);
        }

        [Fact]
        public void Serialize_DerivedTypeWithCycleToStream_PreservesRuntimeTypeAndOmitsBackReference() {
            // Arrange
            IStorageSerializer serializer = new DefaultJsonSerializer();
            using var stream = new MemoryStream();
            StorageBase data = new StorageDerived { Extra = "derived" };
            data.Self = data;

            // Act
            serializer.Serialize(data, stream);

            // Assert
            using var document = JsonDocument.Parse(stream.ToArray());
            Assert.Equal("derived", document.RootElement.EnumerateObject().Single(p => p.Name.Equals("extra", StringComparison.OrdinalIgnoreCase)).Value.GetString());
            Assert.DoesNotContain(document.RootElement.EnumerateObject(), p => p.Name.Equals("self", StringComparison.OrdinalIgnoreCase));
            Assert.True(stream.CanWrite);
        }

        [Fact]
        public void Serialize_DerivedTypeToStream_UsesRuntimeType() {
            // Arrange
            IStorageSerializer serializer = new DefaultJsonSerializer();
            using var stream = new MemoryStream();

            // Act
            serializer.Serialize<StorageBase>(new StorageDerived { Extra = "derived" }, stream);

            // Assert
            using var document = JsonDocument.Parse(stream.ToArray());
            Assert.Equal("derived", document.RootElement.EnumerateObject().Single(p => p.Name.Equals("extra", StringComparison.OrdinalIgnoreCase)).Value.GetString());
        }

        [Fact]
        public void Serialize_NullToStream_WritesNoBytes() {
            // Arrange
            IStorageSerializer serializer = new DefaultJsonSerializer();
            using var stream = new MemoryStream();

            // Act
            serializer.Serialize<Event>(null, stream);

            // Assert
            Assert.Empty(stream.ToArray());
            Assert.True(stream.CanWrite);
        }

        [Theory]
        [InlineData("")]
        [InlineData(" \r\n")]
        public void Deserialize_EmptyOrWhitespaceStream_ReturnsNull(string input) {
            // Arrange
            IStorageSerializer serializer = new DefaultJsonSerializer();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));

            // Act
            var result = serializer.Deserialize<Event>(stream);

            // Assert
            Assert.Null(result);
            Assert.True(stream.CanRead);
        }

        [Fact]
        public void Serialize_NestedBeyondDepthLimitToStream_OmitsNestedObject() {
            // Arrange
            IStorageSerializer serializer = new DefaultJsonSerializer();
            var root = new NestedModel { Message = "visible" };
            var current = root;
            for (int i = 0; i < 14; i++) {
                current.Nested = new NestedModel { Message = "too deep" };
                current = current.Nested;
            }

            using var stream = new MemoryStream();

            // Act
            serializer.Serialize(root, stream);

            // Assert
            using var document = JsonDocument.Parse(stream.ToArray());
            var node = document.RootElement;
            int nested = 0;
            while (node.EnumerateObject().Any(p => p.Name.Equals("nested", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind is JsonValueKind.Object)) {
                node = node.EnumerateObject().Single(p => p.Name.Equals("nested", StringComparison.OrdinalIgnoreCase)).Value;
                nested++;
            }

            Assert.InRange(nested, 1, 10);
        }

        [Fact]
        public void Serialize_StreamWriteFails_ThrowsIOException() {
            // Arrange
            IStorageSerializer serializer = new DefaultJsonSerializer();
            using var stream = new FailFirstWriteStream();

            // Act & Assert
            Assert.Throws<IOException>(() => serializer.Serialize(new Event { Message = new string('x', 4096) }, stream));
        }

        private sealed class FailFirstWriteStream : MemoryStream {
            private bool _failed;

            public override void Write(byte[] buffer, int offset, int count) {
                if (!_failed) {
                    _failed = true;
                    throw new IOException("Simulated write failure.");
                }

                base.Write(buffer, offset, count);
            }
        }

        private class StorageBase {
            public StorageBase Self { get; set; }
        }

        private sealed class StorageDerived : StorageBase {
            public string Extra { get; set; }
        }

        [Fact]
        public void Serialize_SubclassOverridesStringSerialize_WritesCustomFormat() {
            // Arrange
            var serializer = new CustomStorageSerializer();
            using var stream = new MemoryStream();

            // Act
            serializer.Serialize(new Event { Message = "not the stored representation" }, stream);

            // Assert
            Assert.Equal("custom-disk-format", Encoding.UTF8.GetString(stream.ToArray()));
            Assert.True(stream.CanRead);
        }

        [Fact]
        public void Deserialize_SubclassOverridesStringDeserialize_ReadsCustomFormat() {
            // Arrange
            var serializer = new CustomStorageSerializer();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes("custom-disk-format"));

            // Act
            var restored = serializer.Deserialize<Event>(stream);

            // Assert
            Assert.Equal("custom-disk-format", restored.Message);
            Assert.True(stream.CanRead);
        }

        private sealed class CustomStorageSerializer : DefaultJsonSerializer {
            public override string Serialize(object model, string[] exclusions = null, int maxDepth = 10, bool continueOnSerializationError = true) {
                return "custom-disk-format";
            }

            public override object Deserialize(string json, Type type) {
                return new Event { Message = json };
            }
        }

        [Fact]
        public void Serialize_RoundTrippedEventData_PreservesObjectStructure() {
            // Regression test: After roundtripping through storage (serialize → deserialize),
            // complex objects in Data become JSON strings. When re-serialized for API submission,
            // they must be emitted as JSON objects (not escaped strings).

            // Arrange
            var serializer = GetSerializer();

            // Simulate what plugins do: store an object directly in Data
            var ev = new Event {
                Type = Event.KnownTypes.Error,
                Data = {
                    [Event.KnownDataKeys.Error] = new Error {
                        Message = "Test error",
                        Type = "System.Exception"
                    },
                    [Event.KnownDataKeys.EnvironmentInfo] = new EnvironmentInfo {
                        ProcessorCount = 8,
                        OSName = "Windows",
                        OSVersion = "10.0"
                    }
                }
            };

            // Act
            // First serialize (to storage) - uses Serialize<T> stream path via string overload
            string storageJson = serializer.Serialize(ev);

            // Assert
            // Verify first serialization produces JSON objects for data values
            Assert.Contains("\"@error\":", storageJson);
            Assert.DoesNotContain("\"@error\":\"", storageJson); // should NOT be a string

            // Act
            // Roundtrip through storage (deserialize then re-serialize, simulating queue)
            var deserialized = (Event)serializer.Deserialize(storageJson, typeof(Event));

            // Assert
            // After deserialization, complex Data values become strings (DataDictionaryConverter behavior)
            Assert.IsType<string>(deserialized.Data[Event.KnownDataKeys.Error]);
            Assert.IsType<string>(deserialized.Data[Event.KnownDataKeys.EnvironmentInfo]);

            // Act
            // Re-serialize for API submission - JSON strings must be emitted as raw JSON objects
            string apiJson = serializer.Serialize(deserialized);

            // Assert
            Assert.DoesNotContain("\"@error\":\"", apiJson); // Must NOT be an escaped string
            Assert.DoesNotContain("\"@environment\":\"", apiJson);
            // Verify roundtripped JSON preserves the object structure
            Assert.Contains("\"message\":\"Test error\"", apiJson);
            Assert.Contains("\"o_s_name\":\"Windows\"", apiJson);
        }

        [Fact]
        public void Serialize_DictionaryWithNestedObjectAtDepthLimit_ProducesValidJson() {
            // Regression test: When a dictionary contains a nested complex object and
            // the depth limit is reached, WriteValue returned without writing a value
            // after the property name was already written. The error was silently swallowed
            // by continueOnSerializationError, falling back to full serialization (violating
            // the depth limit). This means depth limits don't work for dictionaries.

            // Arrange
            var serializer = GetSerializer();
            var dict = new Dictionary<string, object> {
                { "simple", "hello" },
                { "nested", new Dictionary<string, object> { { "deep", "value" } } }
            };

            // Act
            // maxDepth=1: top-level dict is written, nested complex values should be truncated
            string json = serializer.Serialize(dict, null, maxDepth: 1);

            // Assert
            // Must produce valid JSON
            Assert.NotNull(json);
            Assert.Contains("\"simple\":\"hello\"", json);
            // The nested dictionary should NOT appear at depth (depth limit should be respected)
            Assert.DoesNotContain("\"deep\"", json);
        }

        [Fact]
        public void Serialize_BinaryValue_PreservesBase64Representation() {
            // Arrange
            var data = new DataDictionary { ["payload"] = new byte[] { 1, 2, 3 } };

            // Act
            string json = GetSerializer().Serialize(data);

            // Assert
            Assert.Equal("{\"payload\":\"AQID\"}", json);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void Serialize_GenericDictionary_PreservesObjectShapeAndExclusions(int dictionaryKind) {
            // Arrange
            var values = new Dictionary<string, object> {
                ["MyPayload"] = new User { FirstName = "Visible", PasswordHash = "synthetic-secret" }
            };
            object data = dictionaryKind switch {
                0 => new ReadOnlyDictionary<string, object>(values),
                1 => new Exceptionless.Models.Collections.ObservableDictionary<string, object>(values),
                _ => System.Text.Json.Nodes.JsonNode.Parse("""{"MyPayload":{"first_name":"Visible","password_hash":"synthetic-secret"}}""")
            };

            // Act
            string json = GetSerializer().Serialize(data, new[] { "Password*" });

            // Assert
            using var document = System.Text.Json.JsonDocument.Parse(json);
            Assert.Equal(System.Text.Json.JsonValueKind.Object, document.RootElement.ValueKind);
            Assert.Contains("Visible", json);
            Assert.Contains("MyPayload", json);
            Assert.DoesNotContain("synthetic-secret", json);
        }

        [Fact]
        public void Serialize_ArrayWithExclusions_ExcludesNestedProperties() {
            // Arrange
            var users = new[] { new User { FirstName = "Visible", PasswordHash = "synthetic-secret" } };

            // Act
            string json = GetSerializer().Serialize(users, new[] { "Password*" });

            // Assert
            Assert.Contains("Visible", json);
            Assert.DoesNotContain("synthetic-secret", json);
            Assert.DoesNotContain("password_hash", json);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Serialize_DataDictionaryWithExclusions_ExcludesStructuredValues(bool roundTrip) {
            // Arrange
            var serializer = GetSerializer();
            var data = new DataDictionary {
                ["payload"] = new User { FirstName = "Visible", PasswordHash = "synthetic-secret" }
            };

            if (roundTrip)
                data = (DataDictionary)serializer.Deserialize(serializer.Serialize(data), typeof(DataDictionary));

            // Act
            string json = serializer.Serialize(data, new[] { "Password*" });

            // Assert
            Assert.Contains("Visible", json);
            Assert.DoesNotContain("synthetic-secret", json);
            Assert.DoesNotContain("password_hash", json);
        }

        [Fact]
        public void Serialize_ArrayWithDepthLimit_TruncatesNestedObjects() {
            // Arrange
            var values = new[] {
                new NestedModel { Message = "Visible", Nested = new NestedModel { Message = "too deep" } }
            };

            // Act
            string json = GetSerializer().Serialize(values, maxDepth: 2);

            // Assert
            Assert.Contains("Visible", json);
            Assert.DoesNotContain("too deep", json);
        }

        [Fact]
        public void Serialize_ThrowingEnumerable_DoesNotRetryWithoutExclusions() {
            // Arrange
            var serializer = GetSerializer();
            var values = new ThrowOnceEnumerable();

            // Act
            string json = serializer.Serialize(values, new[] { "Password*" });

            // Assert
            Assert.Null(json);
        }

        [Fact]
        public void Serialize_ThrowingGetter_RespectsContinueOnSerializationError() {
            // Arrange
            var serializer = GetSerializer();
            var model = new ThrowingProperty();

            // Act & Assert
            Assert.ThrowsAny<Exception>(() => serializer.Serialize(model, continueOnSerializationError: false));
        }

        private sealed class ThrowOnceEnumerable : System.Collections.IEnumerable {
            private bool _hasThrown;

            public System.Collections.IEnumerator GetEnumerator() {
                if (!_hasThrown) {
                    _hasThrown = true;
                    throw new InvalidOperationException("Synthetic enumeration failure.");
                }

                return new[] { new User { PasswordHash = "synthetic-secret" } }.GetEnumerator();
            }
        }

        private sealed class ThrowingProperty {
            public string Failure => throw new InvalidOperationException("Synthetic getter failure.");
        }

        [Fact]
        public void Deserialize_Event_ShouldDeserializeReferenceIds() {
            // Arrange
            var serializer = GetSerializer();

            // Act
            var ev = (Event)serializer.Deserialize(@"{""reference_id"": ""123"" }", typeof(Event));

            // Assert
            Assert.Equal("123", ev.ReferenceId);
        }

        private ExceptionlessClient CreateClient() {
            return new ExceptionlessClient(c => {
                c.UseLogger(new XunitExceptionlessLog(_writer) { MinimumLogLevel = LogLevel.Trace });
                c.ReadFromAttributes();
                c.UserAgent = "test-client/1.0.0.0";

                // Disable updating settings.
                c.UpdateSettingsWhenIdleInterval = TimeSpan.Zero;
            });
        }
    }

    public class NestedModel {
        public int Number { get; set; }
        public string Message { get; set; }
        public NestedModel Nested { get; set; }
    }

    public class SampleModel {
        public int Number { get; set; }
        public decimal Rating { get; set; }
        public bool Bool { get; set; }
        public Direction Direction { get; set; }
        public DateTime Date { get; set; }
        public string Message { get; set; }
        public DateTimeOffset DateOffset { get; set; }
        public IDictionary<string, string> Dictionary { get; set; }
        public ICollection<string> Collection { get; set; }
        public SampleModel Nested { get; set; }
    }

    public class DefaultsModel {
        public int Number { get; set; }
        public bool Bool { get; set; }
        public string Message { get; set; }
        public ICollection<string> Collection { get; set; }
        public IDictionary<string, string> Dictionary { get; set; }
        public DataDictionary DataDictionary { get; set; }
    }

    public enum Direction {
        North = 0,
        East = 1,
        South = 2,
        West = 3
    }

    public class User {
        public string FirstName { get; set; }
        public string LastName { get; set; }
        public string PasswordHash { get; set; }
        public BillingInfo Billing { get; set; }
    }

    public class BillingInfo {
        public string CardNumberRedacted { get; set; }
        public string EncryptedCardNumber { get; set; }
        public int ExpirationMonth { get; set; }
        public int ExpirationYear { get; set; }
    }
}
