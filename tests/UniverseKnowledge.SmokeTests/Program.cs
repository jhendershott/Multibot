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

// Verify the separate catalog, all location references, and faction relationship edges.
var factionPath = Path.Combine(root, "Universe", "factions.json");
using var factionDocument = JsonDocument.Parse(await File.ReadAllTextAsync(factionPath));
var factions = factionDocument.RootElement;
Check(factions.GetProperty("patch").GetString() == catalog.GetProperty("patch").GetString(), "Faction patch mismatch");
var factionSources = factions.GetProperty("sources");
var factionRecords = factions.GetProperty("factions").EnumerateArray().ToArray();
var factionIds = factionRecords.Select(f => f.GetProperty("id").GetString()!).ToHashSet();
Check(factionIds.Count == factionRecords.Length, "Duplicate faction ID");
void CheckSources(JsonElement record)
{
    var references = record.GetProperty("sourceIds").EnumerateArray().ToArray();
    Check(references.Length > 0 && references.All(s => factionSources.TryGetProperty(s.GetString()!, out _)), "Invalid faction source");
}
void CheckLink(JsonElement link)
{
    Check(factionIds.Contains(link.GetProperty("factionId").GetString()!), "Unknown faction reference");
    Check(link.GetProperty("confidence").GetString() is "documented" or "historical" or "unverified", "Invalid faction confidence");
    CheckSources(link);
}
foreach (var faction in factionRecords)
{
    CheckSources(faction);
    foreach (var relation in faction.GetProperty("relationships").EnumerateArray()) CheckLink(relation);
}
foreach (var affiliation in factions.GetProperty("systemContext").EnumerateArray()) CheckLink(affiliation);
foreach (var location in systems.SelectMany(s => s.GetProperty("locations").EnumerateArray()))
    foreach (var affiliation in location.GetProperty("factionAffiliations").EnumerateArray()) CheckLink(affiliation);

Check(context.Contains("<universe_factions"), "Faction catalog missing from prompt");
Check(context.Contains("Pyro / Monox / Sunset Mesa: Citizens for Prosperity (controller, documented)"), "Sunset Mesa affiliation");
Check(context.Contains("Pyro / Terminus / Canard View: Citizens for Prosperity (controller, documented)"), "Canard View affiliation");
Check(context.Contains("XenoThreat (historical, historical): Ruin Station"), "Ruin historical status");
var byFaction = await UniverseKnowledge.BuildPromptAsync(root, "We want work for CFP.", Array.Empty<string>(), "", "");
var factionDetails = byFaction.Split("Relevant faction/location detail:")[1];
Check(factionDetails.Contains("Citizens for Prosperity: Civilian movement"), "Faction alias retrieval");
Check(factionDetails.Contains("Sunset Mesa") && factionDetails.Contains("Canard View"), "Faction-associated location retrieval");
var local = await UniverseKnowledge.BuildPromptAsync(root, "Meet at Grim HEX, then Lev ski or Levski.", Array.Empty<string>(), "", "");
Check(local.Contains("Grim HEX: Nine Tails (presence, documented)"), "Grim HEX affiliation");
Check(local.Contains("Levski: People's Alliance (controller, documented)"), "Levski affiliation");
Check(local.Contains("parent-region context only"), "Regional jurisdiction distinction");
var unknown = await UniverseKnowledge.BuildPromptAsync(root, "Dunboro", Array.Empty<string>(), "", "");
Check(unknown.Contains("Dunboro: site affiliation unknown"), "Unknown site control must not be inherited");

// Faction file missing or invalid: geography still loads, and political claims are restricted.
var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
try
{
    Directory.CreateDirectory(Path.Combine(temp, "Universe"));
    File.Copy(path, Path.Combine(temp, "Universe", "locations.json"));
    var withoutFactions = await UniverseKnowledge.BuildPromptAsync(temp, "Lorville", Array.Empty<string>(), "", "");
    Check(withoutFactions.Contains("SYSTEM Stanton") &&
        withoutFactions.Contains("Faction catalog unavailable"), "Faction-only fallback");
    await File.WriteAllTextAsync(Path.Combine(temp, "Universe", "factions.json"), "{\"schemaVersion\":1,\"patch\":\"wrong-patch\"}");
    var badPatch = await UniverseKnowledge.BuildPromptAsync(temp, "Lorville", Array.Empty<string>(), "", "");
    Check(badPatch.Contains("SYSTEM Stanton") &&
        badPatch.Contains("Faction catalog unavailable"), "Mismatched patch fallback");
}
finally { Directory.Delete(temp, recursive: true); }
Console.WriteLine($"Validated {factionIds.Count} factions and affiliation retrieval smoke tests.");
