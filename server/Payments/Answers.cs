using System.Globalization;
using System.Text.Json;

namespace Cubby.Payments;

/// <summary>Reading what bKash and Nagad send back, and writing amounts as they do.</summary>
internal static class Answers
{
    /// <summary>A field as text, whether the provider sent it as a string or a number.</summary>
    public static string? Text(JsonElement answer, string name) =>
        answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            }
            : null;

    public static string Field(JsonElement answer, string name, string step) =>
        Text(answer, name) is { Length: > 0 } text ? text : throw new ProviderException($"{step} answered without {name}.");

    /// <summary>Taka with two decimals, as both providers write amounts: 1250.00.</summary>
    public static string Amount(long cents) => string.Create(CultureInfo.InvariantCulture, $"{cents / 100}.{cents % 100:00}");

    /// <summary>An amount the provider wrote, such as 1250, 1250.5 or 1250.00, in poisha.</summary>
    public static long Cents(string amount)
    {
        if (decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var taka) && taka < 1_000_000_000_000m)
        {
            var poisha = taka * 100;
            if (poisha == decimal.Truncate(poisha)) return (long)poisha;
        }
        throw new ProviderException($"An amount could not be read: {amount}.");
    }

    public static async Task<JsonElement> Read(HttpResponseMessage response, string step, CancellationToken cancel)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancel), default, cancel);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new ProviderException($"{step} answered HTTP {(int)response.StatusCode} with something that is not JSON.");
        }
    }
}
