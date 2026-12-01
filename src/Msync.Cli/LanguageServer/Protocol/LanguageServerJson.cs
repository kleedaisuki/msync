using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Msync.Cli;

internal readonly record struct ProtocolCompletionItem(string Label, int Kind, ProtocolTextEdit TextEdit,
    string? Detail = null, ProtocolDocumentation? Documentation = null, string? FilterText = null,
    ProtocolCompletionData? Data = null);

internal readonly record struct ProtocolCompletionData(long Generation, int Offset);
internal readonly record struct ProtocolTextEdit(ProtocolRange Range, string NewText);
internal readonly record struct ProtocolDocumentation(string Kind, string Value)
{
    internal static ProtocolDocumentation Markdown(string text) => new("markdown", text);
}

// Each document generation owns writer-produced bytes. A new JsonValue wrapper
// gives each reply its own DOM parent without reparsing the immutable number array.
internal sealed class ProtocolTokenData(int[] values)
{
    private static readonly JsonTypeInfo<ProtocolTokenData> TypeInfo
        = JsonMetadataServices.CreateValueInfo<ProtocolTokenData>(LanguageServerJson.Default.Options, new Converter());
    private readonly byte[] utf8 = JsonSerializer.SerializeToUtf8Bytes(values, LanguageServerJson.Default.Int32Array);

    internal int Length => utf8.Length;
    internal JsonNode Response() => JsonValue.Create(this, TypeInfo)!;

    private sealed class Converter : JsonConverter<ProtocolTokenData>
    {
        public override ProtocolTokenData Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, ProtocolTokenData value, JsonSerializerOptions options)
            => writer.WriteRawValue(value.utf8, skipInputValidation: true);
    }
}

// Completion is an outbound-only hot path. The default JsonNode transport can
// write it in place without building property metadata or nested DOM nodes.
internal sealed class ProtocolCompletionConverter : JsonConverter<List<ProtocolCompletionItem>>
{
    private static readonly JsonTypeInfo<List<ProtocolCompletionItem>> TypeInfo
        = JsonMetadataServices.CreateValueInfo<List<ProtocolCompletionItem>>(LanguageServerJson.Default.Options, new ProtocolCompletionConverter());

    internal static JsonNode Response(List<ProtocolCompletionItem> items) => JsonValue.Create(items, TypeInfo)!;

    public override List<ProtocolCompletionItem> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => throw new NotSupportedException();

    public override void Write(Utf8JsonWriter writer, List<ProtocolCompletionItem> items, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in items)
        {
            writer.WriteStartObject();
            writer.WriteString("label"u8, item.Label);
            writer.WriteNumber("kind"u8, item.Kind);
            if (item.Detail is { } detail) writer.WriteString("detail"u8, detail);
            if (item.FilterText is { } filter) writer.WriteString("filterText"u8, filter);
            if (item.Documentation is { } documentation)
            {
                writer.WriteStartObject("documentation"u8);
                writer.WriteString("kind"u8, documentation.Kind);
                writer.WriteString("value"u8, documentation.Value);
                writer.WriteEndObject();
            }
            if (item.Data is { } data)
            {
                writer.WriteStartArray("data"u8);
                writer.WriteStringValue("msync"u8);
                writer.WriteNumberValue(data.Generation);
                writer.WriteNumberValue(data.Offset);
                writer.WriteEndArray();
            }
            writer.WriteStartObject("textEdit"u8);
            writer.WriteStartObject("range"u8);
            Position(writer, "start"u8, item.TextEdit.Range.Start);
            Position(writer, "end"u8, item.TextEdit.Range.End);
            writer.WriteEndObject();
            writer.WriteString("newText"u8, item.TextEdit.NewText);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void Position(Utf8JsonWriter writer, ReadOnlySpan<byte> name, ProtocolPosition position)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("line"u8, position.Line);
        writer.WriteNumber("character"u8, position.Character);
        writer.WriteEndObject();
    }
}

[JsonSerializable(typeof(int[]))]
internal partial class LanguageServerJson : JsonSerializerContext;
