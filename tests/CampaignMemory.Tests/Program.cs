using System.IO;
using System.Text.Json.Nodes;
using multicorp_bot.Services;

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}

static void Reject(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Expected invalid correction to be rejected.");
}

const string oldFact = "Mara assigned the players to Invalid Station.";
const string newFact = "Mara assigned the players to Lorville.";
const string completed = "Will and Amelia completed two cargo contracts.";
var original = new JsonObject
{
    ["confirmedEvents"] = new JsonArray(JsonValue.Create(oldFact), JsonValue.Create(completed)),
    ["evidence"] = new JsonArray(JsonValue.Create("Cargo records received.")),
    ["objectives"] = new JsonArray(new JsonObject { ["completedContracts"] = 2 })
};

var correction = new StateCorrection
{
    Collection = "confirmedEvents", Original = oldFact,
    Replacement = newFact, Reason = "Correct a nonexistent location."
};

string snapshot = original.ToJsonString();
var updated = CampaignMemory.Apply(original, new[] { correction },
    new[] { oldFact, newFact }, Array.Empty<string>(), true);
Assert(updated["confirmedEvents"]!.AsArray().Count == 2, "Duplicate or obsolete event appended.");
Assert(updated["confirmedEvents"]![0]!.GetValue<string>() == newFact, "Correction not applied.");
Assert(updated["confirmedEvents"]![1]!.GetValue<string>() == completed, "Progress lost.");
Assert(updated["evidence"]!.ToJsonString() == original["evidence"]!.ToJsonString(), "Evidence changed.");
Assert(updated["objectives"]!.ToJsonString() == original["objectives"]!.ToJsonString(), "Objectives changed.");
Assert(updated["correctionHistory"]!.AsArray().Count == 1, "Missing audit record.");
Assert(original.ToJsonString() == snapshot, "Original state mutated.");

Reject(() => CampaignMemory.Apply(original, new[] { correction },
    Array.Empty<string>(), Array.Empty<string>(), false));
Reject(() => CampaignMemory.Apply(original, new[] { correction, new StateCorrection
{
    Collection = "evidence", Original = "missing",
    Replacement = "fake", Reason = "test"
}}, Array.Empty<string>(), Array.Empty<string>(), true));
Assert(original.ToJsonString() == snapshot, "Rejected batch mutated input.");

Reject(() => CampaignMemory.Apply(original, new[] { new StateCorrection
{
    Collection = "objectives", Original = oldFact,
    Replacement = newFact, Reason = "test"
}}, Array.Empty<string>(), Array.Empty<string>(), true));

var later = CampaignMemory.Apply(updated, Array.Empty<StateCorrection>(),
    new[] { oldFact, "Another event." }, new[] { "Another piece of evidence." }, false);
Assert(later["confirmedEvents"]!.AsArray().Count == 3, "Normal append failed or obsolete fact restored.");
Assert(later["confirmedEvents"]!.AsArray().All(x => x!.GetValue<string>() != oldFact), "Obsolete event restored.");
Assert(later["evidence"]!.AsArray().Count == 2, "Normal evidence append failed.");

var historyOnly = CampaignMemory.Apply(original, Array.Empty<StateCorrection>(),
    new[] { "The old dialogue location is superseded by Lorville." }, Array.Empty<string>(), true);
Assert(historyOnly["confirmedEvents"]!.AsArray().Count == 3, "History-only correction not recorded.");
Console.WriteLine("Campaign memory regression checks passed.");
