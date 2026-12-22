#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Frontend.Api;

public class MessageEnvelope
{
    public string Type { get; set; } = string.Empty;
    public string ReqId { get; set; } = string.Empty;
    public string? OpId { get; set; }
    public string? ClientId { get; set; }
    public long TimestampUnixMs { get; set; }
    public bool Ok { get; set; } = true;
    public string? ErrorCode { get; set; }
    public string? Error { get; set; }
    public JsonElement? Payload { get; set; }
}

public static class TcpCodec
{
    public const int MAX_FRAME_BYTES = 33554432; // 32 MB

    public static JsonSerializerOptions JsonOptions { get; } = CreateJsonOptions(indented: false);

    internal static JsonSerializerOptions IndentedJsonOptions { get; } = CreateJsonOptions(indented: true);

    private static JsonSerializerOptions CreateJsonOptions(bool indented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            WriteIndented = indented
        };
        options.Converters.Add(new LenientBoolConverter());
        options.Converters.Add(new LenientIntConverter());
        options.Converters.Add(new LenientLongConverter());
        return options;
    }

    public static JsonElement SerializeToElement<T>(T value)
    {
        return JsonSerializer.SerializeToElement(value, JsonOptions);
    }

    public static T? DeserializePayload<T>(JsonElement? payload)
    {
        if (payload is null)
        {
            return default;
        }

        JsonElement element = payload.Value;
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        if (typeof(T) == typeof(VisitDto)
            && element.ValueKind == JsonValueKind.Object
            && !HasPropertyIgnoreCase(element, "luotKhamId")
            && TryGetPropertyIgnoreCase(element, "visit", out JsonElement innerVisit)
            && innerVisit.ValueKind == JsonValueKind.Object)
        {
            return innerVisit.Deserialize<T>(JsonOptions);
        }

        return element.Deserialize<T>(JsonOptions);
    }

    public static async Task WriteJsonFrameAsync(
        Stream stream,
        MessageEnvelope envelope,
        SemaphoreSlim writeLock,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(writeLock);

        byte[] payloadBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        if (payloadBytes.Length == 0 || payloadBytes.Length > MAX_FRAME_BYTES)
        {
            throw new InvalidOperationException(
                $"Kích thước frame gửi không hợp lệ: {payloadBytes.Length} bytes (tối đa {MAX_FRAME_BYTES}).");
        }

        byte[] header = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)payloadBytes.Length);

        await writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(header, ct).ConfigureAwait(false);
            await stream.WriteAsync(payloadBytes, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            writeLock.Release();
        }
    }

    public static async Task<MessageEnvelope?> ReadJsonFrameAsync(
        Stream stream,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        byte[] header = new byte[4];
        bool hasHeader = await ReadExactAsync(stream, header, 4, allowCleanEof: true, ct).ConfigureAwait(false);
        if (!hasHeader)
        {
            return null;
        }

        uint rawLength = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (rawLength == 0 || rawLength > MAX_FRAME_BYTES)
        {
            throw new InvalidDataException(
                $"Độ dài frame nhận không hợp lệ: {rawLength} bytes (giới hạn 1..{MAX_FRAME_BYTES}).");
        }

        int frameLength = (int)rawLength;
        byte[] payloadBuffer = new byte[frameLength];
        await ReadExactAsync(stream, payloadBuffer, frameLength, allowCleanEof: false, ct).ConfigureAwait(false);

        MessageEnvelope? envelope = JsonSerializer.Deserialize<MessageEnvelope>(payloadBuffer, JsonOptions);
        if (envelope is null)
        {
            throw new InvalidDataException("Không thể giải mã MessageEnvelope từ frame JSON.");
        }

        return envelope;
    }

    private static async Task<bool> ReadExactAsync(
        Stream stream,
        byte[] buffer,
        int count,
        bool allowCleanEof,
        CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int bytesRead = await stream
                .ReadAsync(buffer.AsMemory(totalRead, count - totalRead), ct)
                .ConfigureAwait(false);

            if (bytesRead == 0)
            {
                if (totalRead == 0 && allowCleanEof)
                {
                    return false;
                }

                throw new EndOfStreamException(
                    $"Kết nối TCP bị đóng giữa chừng khi đang đọc frame ({totalRead}/{count} bytes).");
            }

            totalRead += bytesRead;
        }

        return true;
    }

    private static bool HasPropertyIgnoreCase(JsonElement obj, string name)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private sealed class LenientBoolConverter : JsonConverter<bool>
    {
        public override bool HandleNull => true;

        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.True => true,
                JsonTokenType.False => false,
                JsonTokenType.Null => false,
                JsonTokenType.Number => reader.TryGetInt64(out long number) && number != 0,
                JsonTokenType.String => ParseBoolString(reader.GetString()),
                _ => throw new JsonException($"Không thể chuyển đổi token {reader.TokenType} sang bool.")
            };
        }

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
        {
            writer.WriteBooleanValue(value);
        }

        private static bool ParseBoolString(string? text)
        {
            if (bool.TryParse(text, out bool parsed))
            {
                return parsed;
            }

            return long.TryParse(text, out long num) && num != 0;
        }
    }

    private sealed class LenientIntConverter : JsonConverter<int>
    {
        public override bool HandleNull => true;

        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.Null => 0,
                JsonTokenType.Number => reader.GetInt32(),
                JsonTokenType.String => int.TryParse(reader.GetString(), out int parsed) ? parsed : 0,
                _ => throw new JsonException($"Không thể chuyển đổi token {reader.TokenType} sang int.")
            };
        }

        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue(value);
        }
    }

    private sealed class LenientLongConverter : JsonConverter<long>
    {
        public override bool HandleNull => true;

        public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.Null => 0L,
                JsonTokenType.Number => reader.GetInt64(),
                JsonTokenType.String => long.TryParse(reader.GetString(), out long parsed) ? parsed : 0L,
                _ => throw new JsonException($"Không thể chuyển đổi token {reader.TokenType} sang long.")
            };
        }

        public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
        {
            writer.WriteNumberValue(value);
        }
    }
}
