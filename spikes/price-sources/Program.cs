using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

// dotnet run -- demo               made-up responses from samples/, no keys and no requests
// dotnet run -- canopy | serpapi   the real source. Responses are saved, so rerunning costs nothing.
// Add a number to only look up that many products, such as: dotnet run -- canopy 1

var mode = args.FirstOrDefault() ?? "demo";
var take = args.Length > 1 ? int.Parse(args[1]) : int.MaxValue;
var products = JsonSerializer.Deserialize<Product[]>(File.ReadAllText("products.json"), JsonSerializerOptions.Web)!.Take(take);
var secrets = new ConfigurationBuilder().AddUserSecrets<Program>().Build();

foreach (var source in mode == "demo" ? ["canopy", "serpapi"] : new[] { mode })
{
    var api = new Api(source, secrets[source == "canopy" ? "Canopy:ApiKey" : "SerpApi:ApiKey"], demo: mode == "demo");
    Console.WriteLine($"\n# {source}\n\n| Product | Matches | Best match | Shop | Price | Delivery | Stock |\n| --- | --- | --- | --- | --- | --- | --- |");
    foreach (var product in mode == "demo" ? products.Take(1) : products)
    {
        try
        {
            var found = source == "canopy" ? await CanopyAsync(api, product) : await SerpApiAsync(api, product);
            if (found.Count == 0) Console.WriteLine($"| {product.Name} | 0 | None | | | | |");
            foreach (var f in found.OrderBy(f => f.Price).Take(8))
                Console.WriteLine($"| {product.Name} | {found.Count} | {f.Title.Replace("|", "/")} | {f.Shop} | £{f.Price:0.00} | {f.Delivery} | {f.Stock} |");
        }
        catch (StopException) { throw; }
        catch (Exception e) { Console.WriteLine($"| {product.Name} | Failed: {e.GetType().Name}: {e.Message} | | | | | |"); }
    }
    Console.WriteLine($"\nRequests sent: {api.Sent}");
}

// Canopy covers Amazon only: one request to search, then one for the offers on the first good match.
static async Task<List<Found>> CanopyAsync(Api api, Product product)
{
    var search = await api.GetAsync($"{product.Name}-search",
        $"https://rest.canopyapi.co/api/amazon/search?domain=UK&limit=20&searchTerm={Uri.EscapeDataString(product.Search)}");
    var match = search["data"]?["amazonProductSearchResults"]?["productResults"]?["results"]?.AsArray()
        .FirstOrDefault(r => product.Matches((string?)r?["title"]));
    if (match is null) return [];

    var asin = (string)match["asin"]!;
    var offers = await api.GetAsync($"{product.Name}-offers", $"https://rest.canopyapi.co/api/amazon/product/offers?domain=UK&asin={asin}");
    var list = offers["data"]?["amazonProduct"]?["offersPaginated"]?["offers"]?.AsArray() ?? [];
    return list.Where(o => (bool?)o?["conditionIsNew"] == true && o["price"] is not null)
        .Select(o => new Found($"{match["title"]} ({asin})", $"Amazon: {o!["seller"]?["name"]}", (decimal)o["price"]!["value"]!,
            (string?)o["delivery"]?["price"]?["display"] ?? (string?)o["delivery"]?["comments"] ?? "Unknown", "Offered")).ToList();
}

// Google Shopping lists many shops, so one request covers them all.
static async Task<List<Found>> SerpApiAsync(Api api, Product product)
{
    var json = await api.GetAsync($"{product.Name}-shopping",
        $"https://serpapi.com/search.json?engine=google_shopping&google_domain=google.co.uk&gl=uk&hl=en&location=United+Kingdom&no_cache=true&q={Uri.EscapeDataString(product.Search)}");
    return (json["shopping_results"]?.AsArray() ?? [])
        .Where(r => product.Matches((string?)r?["title"]) && r?["extracted_price"] is not null && r["second_hand_condition"] is null)
        .Select(r => new Found((string)r!["title"]!, (string?)r["source"] ?? "Unknown", (decimal)r["extracted_price"]!,
            (string?)r["delivery"] ?? "Unknown", "Unknown")).ToList();
}

record Product(string Name, string Search, string[] Must, string[] MustNot)
{
    public bool Matches(string? title) => title is not null
        && Must.All(m => Regex.IsMatch(title, m, RegexOptions.IgnoreCase))
        && !MustNot.Any(m => Regex.IsMatch(title, m, RegexOptions.IgnoreCase));
}

record Found(string Title, string Shop, decimal Price, string Delivery, string Stock);

class StopException(string message) : Exception(message);

/// <summary>Sends requests, saves every response, and stops well inside the free allowance.</summary>
class Api(string source, string? key, bool demo)
{
    private const int MaxPerRun = 25; // Canopy allows 100 a month, SerpApi 250 a month and 50 an hour
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    public int Sent { get; private set; }

    public async Task<JsonNode> GetAsync(string name, string url)
    {
        var file = Path.Combine(demo ? "samples" : "responses", $"{source}-{Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-")}.json");
        if (File.Exists(file)) return JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        if (demo) throw new StopException($"Missing sample {file}");
        if (string.IsNullOrWhiteSpace(key)) throw new StopException($"No API key for {source} in user secrets.");
        if (Sent >= MaxPerRun) throw new StopException($"Stopped after {MaxPerRun} requests.");

        // SerpApi only takes its key in the address, so never print the address.
        using var request = new HttpRequestMessage(HttpMethod.Get, source == "serpapi" ? $"{url}&api_key={Uri.EscapeDataString(key)}" : url);
        if (source == "canopy") request.Headers.Add("API-KEY", key);
        Sent++;
        using var response = await Http.SendAsync(request);
        if ((int)response.StatusCode is 401 or 402 or 403 or 429)
            throw new StopException($"{source} answered {(int)response.StatusCode}. Check the key and allowance before trying again.");
        if (!response.IsSuccessStatusCode) throw new Exception($"{source} answered {(int)response.StatusCode}");

        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Directory.CreateDirectory("responses");
        await File.WriteAllTextAsync(file, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return json;
    }
}
