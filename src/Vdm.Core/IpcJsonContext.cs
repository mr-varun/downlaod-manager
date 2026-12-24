using System.Text.Json.Serialization;

namespace Vdm.Core;

/// <summary>Source-generated JSON for the browser messages, so the small native host can be trimmed.</summary>
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(IpcRequest))]
[JsonSerializable(typeof(IpcResponse))]
public partial class IpcJsonContext : JsonSerializerContext
{
}
