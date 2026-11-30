using System.Text.Json.Serialization;

namespace Msync.Cli;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(ProtocolRange))]
internal partial class LanguageServerJson : JsonSerializerContext;
