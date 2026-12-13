#nullable enable
using System;
using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed class BuildingKindJsonConverter(JsonNamingPolicy? namingPolicy = null) : JsonConverter<BuildingKind>
{
    internal const BuildingKind RemovedWoodSource = (BuildingKind)0;
    public override BuildingKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number))
            return FromNumber(number);
        if (reader.TokenType == JsonTokenType.String)
        {
            string? name = reader.GetString();
            if (string.Equals(name, "Source", StringComparison.OrdinalIgnoreCase)) return RemovedWoodSource;
            if (string.Equals(name, "Cutter", StringComparison.OrdinalIgnoreCase)) return BuildingKind.Processor;
            if (string.Equals(name, "FurnaceMkII", StringComparison.OrdinalIgnoreCase)) return BuildingKind.Furnace;
            if (Enum.TryParse<BuildingKind>(name, true, out var kind)) return FromNumber((int)kind);
        }
        throw new JsonException("Unknown building kind.");
    }

    private static BuildingKind FromNumber(int value) => value == 0 ? RemovedWoodSource : value == 9 ? BuildingKind.Furnace :
        Enum.IsDefined((BuildingKind)value) ? (BuildingKind)value : throw new JsonException($"Unknown building kind {value}.");

    public override void Write(Utf8JsonWriter writer, BuildingKind value, JsonSerializerOptions options) =>
        writer.WriteStringValue(namingPolicy?.ConvertName(value.ToString()) ?? value.ToString());
}
