using System.Text.Json;
using multicorp_bot.Services;

static void Check(bool passed, string message)
{
    if (!passed) throw new Exception(message);
}

var root = args.Length > 0 ? args[0] : "multicorp-bot";
var path = Path.Combine(root, "Universe", "locations.json");
using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
var catalog = document.RootElement;
var sources = catalog.GetProperty("sources");
var systems = catalog.GetProperty("systems").EnumerateArray().ToArray();
var ids = new HashSet<string>();
foreach (var system in systems)
{
    var locations = system.GetProperty("locations").EnumerateArray().ToArray();
    var parents = locations.Select(l => l.GetProperty("name").GetString())
        .Append(system.GetProperty("name").GetString()).ToHashSet();
    foreach (var location in locations)
    {
        Check(ids.Add(location.GetProperty("id").GetString()!), "Duplicate location ID");
        Check(parents.Contains(location.GetProperty("parent").GetString()), "Missing parent");
        foreach (var source in location.GetProperty("sourceIds").EnumerateArray())
            Check(sources.TryGetProperty(source.GetString()!, out _), "Missing source reference");
    }
}

var context = await UniverseKnowledge.BuildPromptAsync(root,
    "We are going to Sunset Mesa and Canard View instead of Orinth.", Array.Empty<string>(), "", "");
Check(context.Contains("Monox / Sunset Mesa [settlement, documented]"), "Sunset Mesa hierarchy");
Check(context.Contains("Terminus / Canard View [settlement, documented]"), "Canard View hierarchy");
Check(context.Contains("Hurston / Reclamation & Disposal Orinth"), "Orinth alias");
Check(context.Contains("5.0.0-LIVE"), "Patch missing");
Check(context.Contains("Delamar | landing-zone | documented: Levski"), "Levski hierarchy");
Check(context.Contains("Crusader | station | retired: Port Olisar"), "Retired station status");
Check(context.Contains("not-playable: Nyx II; Nyx III"), "Future planet status");
var noMatch = await UniverseKnowledge.BuildPromptAsync(root, "Invent a new place", Array.Empty<string>(), "", "");
Check(noMatch.Contains("SYSTEM Nyx") && noMatch.Contains("SYSTEM Stanton") &&
    noMatch.Contains("SYSTEM Pyro"), "Fallback index missing");
Check(noMatch.Contains("unlisted") || noMatch.Contains("absent"), "Unknown location guard");
var priority = await UniverseKnowledge.BuildPromptAsync(root, "HUR L1", new[] { "Canard View" }, "", "Sunset Mesa");
var details = priority.Split("Relevant location details")[1];
Check(details.IndexOf("HUR-L1 Green Glade Station", StringComparison.Ordinal) >= 0 &&
    details.IndexOf("HUR-L1 Green Glade Station", StringComparison.Ordinal) < details.IndexOf("Canard View", StringComparison.Ordinal),
    "Current input should outrank history");
var missing = await UniverseKnowledge.BuildPromptAsync(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()),
    "Unknown", Array.Empty<string>(), "", "");
Check(missing.Contains("catalog unavailable", StringComparison.OrdinalIgnoreCase), "Missing catalog guard");
Console.WriteLine($"Validated {ids.Count} locations and retrieval smoke tests.");
