using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace KD_Restaurant.Services.CommandLedger;

public static class CanonicalPayload
{
    public const short Version = 1;

    // Version 1 preserves array order and decoded strings, orders keys ordinally,
    // rejects duplicate properties, and normalizes exact base-10 numbers.
    public static string Digest(ReadOnlyMemory<byte> json)
    {
        if (json.Length > 65536) throw new ArgumentException("Command payload exceeds 64 KiB.", nameof(json));
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(buffer);
        Write(document.RootElement, writer);
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(buffer.WrittenSpan));
    }

    private static void Write(JsonElement value, Utf8JsonWriter writer)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
                writer.WriteStartObject();
                string? previous = null;
                foreach (var property in properties)
                {
                    if (property.Name == previous) throw new JsonException("Duplicate command payload property.");
                    previous = property.Name;
                    writer.WritePropertyName(property.Name);
                    Write(property.Value, writer);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) Write(item, writer);
                writer.WriteEndArray();
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(NormalizeNumber(value.GetRawText()));
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(value.GetString());
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static string NormalizeNumber(string raw)
    {
        var exponentIndex = raw.AsSpan().IndexOfAny('e', 'E');
        var mantissa = exponentIndex < 0 ? raw : raw[..exponentIndex];
        var scale = 0;
        if (exponentIndex >= 0 &&
            (!int.TryParse(raw.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign,
                 CultureInfo.InvariantCulture, out scale) || scale is < -1_000_000 or > 1_000_000))
            throw new JsonException("Command number exponent is outside the supported range.");

        var dot = mantissa.IndexOf('.');
        if (dot >= 0) scale -= mantissa.Length - dot - 1;
        var negative = mantissa[0] == '-';
        var digits = mantissa[(negative ? 1 : 0)..].Replace(".", "").TrimStart('0');
        if (digits.Length == 0) return "0";
        var significant = digits.TrimEnd('0');
        scale += digits.Length - significant.Length;
        return (negative ? "-" : "") + significant + "e" + scale.ToString(CultureInfo.InvariantCulture);
    }
}

