using System.Text;
using System.Text.Json;

namespace Logistics.Tests.Support;

/// <summary>Small helpers so the tests read like plain sentences.</summary>
public static class Rest
{
    public static StringContent Body(object value) =>
        new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    public static async Task<JsonElement> Json(this HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    public static Task<HttpResponseMessage> PostJson(this HttpClient c, string url, object body) =>
        c.PostAsync(url, Body(body));

    public static Task<HttpResponseMessage> PatchJson(this HttpClient c, string url, object body) =>
        c.PatchAsync(url, Body(body));

    public static async Task<List<JsonElement>> Items(this HttpClient c, string url)
    {
        var response = await c.GetAsync(url);
        response.EnsureSuccessStatusCode();
        return (await response.Json()).GetProperty("items").EnumerateArray().ToList();
    }

    /// <summary>Finds the id of the item with this code in a list endpoint.</summary>
    public static async Task<Guid> IdOf(this HttpClient c, string listUrl, string code)
    {
        var item = (await c.Items(listUrl)).Single(i => i.GetProperty("code").GetString() == code);
        return Guid.Parse(item.GetProperty("id").GetString()!);
    }

    public static string NewCode() => "T" + Guid.NewGuid().ToString("N")[..10];

    /// <summary>Creates a vehicle in the given site and returns its JSON.</summary>
    public static async Task<JsonElement> CreateVehicle(this HttpClient c, Guid siteId, string? code = null,
        string description = "Synthetic test van", decimal capacity = 10)
    {
        var response = await c.PostJson("/api/v1/vehicles",
            new { siteId, code = code ?? NewCode(), description, capacityQuantity = capacity });
        response.EnsureSuccessStatusCode();
        return await response.Json();
    }
}
