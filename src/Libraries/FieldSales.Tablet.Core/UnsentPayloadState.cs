using System.Text.Json;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core;

/// <summary>Reads the raw JSON <c>state</c> property of an unsent order payload.</summary>
internal static class UnsentPayloadState
{
    /// <summary>Parses <paramref name="json"/> strictly, propagating <see cref="JsonException"/> on malformed JSON.</summary>
    internal static OrderState? ReadOrderState(string json)
    {
        using JsonDocument body = JsonDocument.Parse(json);
        return ReadOrderState(body.RootElement);
    }

    /// <summary>Attempts to parse <paramref name="json"/> safely, returning <see langword="false"/> on malformed or non-object JSON.</summary>
    internal static bool TryReadOrderState(string json, out OrderState? state)
    {
        try
        {
            using JsonDocument body = JsonDocument.Parse(json);
            if (body.RootElement.ValueKind != JsonValueKind.Object)
            {
                state = null;
                return false;
            }
            state = ReadOrderState(body.RootElement);
            return true;
        }
        catch (JsonException)
        {
            state = null;
            return false;
        }
    }

    private static OrderState? ReadOrderState(JsonElement root)
    {
        if (!root.TryGetProperty("state", out JsonElement state) || state.ValueKind != JsonValueKind.String)
            return null;
        if (state.ValueEquals(nameof(OrderState.ReadyToSend))) return OrderState.ReadyToSend;
        if (state.ValueEquals(nameof(OrderState.InProgress))) return OrderState.InProgress;
        return null;
    }
}
