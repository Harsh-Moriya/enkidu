using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enkidu.Contracts;

/// <summary>How the API's bodies are written and read, shared by the service and its clients.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ServiceStatus))]
public sealed partial class ContractsJsonContext : JsonSerializerContext;
