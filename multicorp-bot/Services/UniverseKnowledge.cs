using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace multicorp_bot.Services
{
    // Read-only, patch-specific public geography. Never reads or writes campaign state.
    public static class UniverseKnowledge
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        private const string FactionGuardrails =
            "Faction records are public lore and sourced associations, not live gameplay state. " +
            "Distinguish owner, operator, controller, jurisdiction, security, presence and historical affiliation. " +
            "An empty site affiliation means unknown, not neutral or unclaimed. Regional jurisdiction is context only; it cannot establish local control. " +
            "Never turn documented or historical faction rivalries into automatic game reputation loss, hostility, or access restrictions. " +
            "Use actual contract listings and player-confirmed reputation; separate campaign consequences from game mechanics. " +
            "Do not present a fictional faction NPC or office as an interactable in-game service.";

        private const string Guardrails =
            "Use the supplied patch geography as the authority for named physical gameplay destinations. " +
            "A documented location is source-backed, not proof that services, faction control, contracts, or access are currently available. " +
            "Conditional sites require a live contract, access or player confirmation. Unverified, retired and not-playable sites are not mandatory destinations. " +
            "Only the listed system connections are playable; a gateway station does not imply an open jump route. " +
            "If a needed name is absent or ambiguous, say it is unverified and use an appropriate documented alternative, " +
            "a current contract/Starmap destination chosen by the players, or ask for confirmation if essential. " +
            "Do not invent named physical destinations or assume an NPC, terminal, item, or service exists there. " +
            "Preserve campaign history and discoveries; flag any conflict out of character rather than rewriting canon. " +
            "Never claim to have checked live game state.";

        public static async Task<string> BuildPromptAsync(
            string projectRoot, string? playerInput, IEnumerable<string> recentHistory,
            string publicState, string canon)
        {
            try
            {
                var path = Path.Combine(projectRoot, "Universe", "locations.json");
                var catalog = JsonSerializer.Deserialize<Catalog>(
                    await File.ReadAllTextAsync(path), JsonOptions)
                    ?? throw new InvalidDataException("Empty universe catalog.");
                ValidateGeography(catalog);
                FactionCatalog? factions = null;
                try
                {
                    var factionPath = Path.Combine(projectRoot, "Universe", "factions.json");
                    factions = JsonSerializer.Deserialize<FactionCatalog>(
                        await File.ReadAllTextAsync(factionPath), JsonOptions)
                        ?? throw new InvalidDataException("Empty faction catalog.");
                    ValidateFactions(catalog, factions);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                           ex is JsonException || ex is InvalidDataException)
                {
                    Console.WriteLine($"[RP UNIVERSE] Faction catalog unavailable: {ex.GetType().Name}");
                    factions = null;
                }
                return BuildPrompt(catalog, playerInput, recentHistory, publicState, canon, factions);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is JsonException || ex is InvalidDataException)
            {
                Console.WriteLine($"[RP UNIVERSE] Catalog unavailable: {ex.GetType().Name}");
                return Guardrails + "\n" + FactionGuardrails + "\nUniverse catalog unavailable. Do not assert new named destinations; " +
                    "use player-confirmed locations or current in-game contract markers and disclose the limitation out of character.";
            }
        }

        public static string BuildPrompt(Catalog catalog, string? playerInput,
            IEnumerable<string> recentHistory, string publicState, string canon, FactionCatalog? factions = null)
        {
            ValidateGeography(catalog);
            if (factions != null) ValidateFactions(catalog, factions);

            var all = catalog.Systems.SelectMany(s => s.Locations.Select(l => (System: s, Location: l))).ToList();
            var input = Normalize(playerInput);
            var recent = recentHistory.TakeLast(6).Reverse().Select(Normalize).ToArray();
            var state = Normalize(publicState);
            var historyCanon = Normalize(canon);

            int ScoreNames(string name, IEnumerable<string>? aliases)
            {
                var names = new[] { name }.Concat(aliases ?? Enumerable.Empty<string>())
                    .Select(Normalize).Where(n => n.Length > 0).ToArray();
                bool Match(string text) => names.Any(n => ContainsName(text, n));
                if (Match(input)) return 100;
                for (int i = 0; i < recent.Length; i++)
                    if (Match(recent[i])) return 80 - i * 5;
                if (Match(state)) return 40;
                if (Match(historyCanon)) return 20;
                return 0;
            }

            var factionScores = factions?.Factions.ToDictionary(f => f.Id,
                f => ScoreNames(f.Name, f.Aliases), StringComparer.Ordinal)
                ?? new Dictionary<string, int>(StringComparer.Ordinal);

            int Score(Location location)
            {
                int directScore = ScoreNames(location.Name, location.Aliases);
                int affiliationScore = (location.FactionAffiliations ?? new List<Affiliation>())
                    .Where(a => a.Confidence == "documented" && factionScores.ContainsKey(a.FactionId))
                    .Select(a => factionScores[a.FactionId] * 3 / 5).DefaultIfEmpty(0).Max();
                return Math.Max(directScore, affiliationScore);
            }

            // Match exact names/aliases, then boost related parent/child locations.
            // Current player input outranks recent dialogue and accumulated campaign history.
            var scored = all.Select(x => (x.System, x.Location, Score: Score(x.Location))).ToList();
            var explicitBodyMatches = scored.Where(x => x.Score > 0 &&
                x.Location.Type is "planet" or "moon" or "asteroid" or "asteroid-belt").ToList();
            var ranked = scored.Select(x =>
            {
                int parentScore = explicitBodyMatches.Where(b => b.System.Name == x.System.Name &&
                    b.Location.Name == x.Location.Parent).Select(b => b.Score / 2).DefaultIfEmpty(0).Max();
                int childScore = scored.Where(b => b.System.Name == x.System.Name &&
                    b.Location.Parent == x.Location.Name).Select(b => b.Score / 2).DefaultIfEmpty(0).Max();
                int systemScore = ContainsName(input, Normalize(x.System.Name)) ? 15 : 0;
                return (x.System, x.Location, Score: Math.Max(x.Score, Math.Max(parentScore, Math.Max(childScore, systemScore))));
            }).Where(x => x.Score > 0).OrderByDescending(x => x.Score)
                .ThenByDescending(x => !string.IsNullOrWhiteSpace(x.Location.Notes))
                .ThenBy(x => x.Location.Id, StringComparer.Ordinal).Take(24).ToList();

            var result = new StringBuilder();
            result.AppendLine(Guardrails);
            result.AppendLine(FactionGuardrails);
            result.AppendLine($"<universe_geography patch=\"{catalog.Patch}\" researched=\"{catalog.ResearchedOn}\">");
            result.AppendLine(catalog.Coverage);
            result.AppendLine("Playable jump connections: " + string.Join("; ",
                catalog.Connections.Select(pair => string.Join(" <-> ", pair))));
            // Always supply a compact, geographically scoped index so the GM can propose new
            // destinations even when the player did not mention a place or history is empty.
            foreach (var system in catalog.Systems)
            {
                result.AppendLine($"SYSTEM {system.Name}: {system.Notes}");
                foreach (var group in system.Locations.GroupBy(l => (l.Parent, l.Type, l.Status)))
                    result.AppendLine($"  {group.Key.Parent} | {group.Key.Type} | {group.Key.Status}: " +
                        string.Join("; ", group.Select(l => l.Name)));
            }
            result.AppendLine("Relevant location details (ordered by contextual relevance):");
            foreach (var match in ranked)
            {
                var l = match.Location;
                result.AppendLine($"- {match.System.Name} / {l.Parent} / {l.Name} [{l.Type}, {l.Status}]" +
                    (l.Aliases?.Count > 0 ? $"; aliases: {string.Join(", ", l.Aliases)}" : "") +
                    (string.IsNullOrWhiteSpace(l.Notes) ? "" : $"; {l.Notes}"));
            }
            result.AppendLine("</universe_geography>");

            if (factions == null)
            {
                result.AppendLine("Faction catalog unavailable or incompatible. Do not assert new territorial control or faction mechanics; use player-confirmed facts.");
            }
            else
            {
                var byId = factions.Factions.ToDictionary(f => f.Id, StringComparer.Ordinal);
                string Label(Affiliation a) =>
                    $"{byId[a.FactionId].Name} ({a.Relationship}, {a.Confidence})";
                result.AppendLine($"<universe_factions patch=\"{factions.Patch}\" researched=\"{factions.ResearchedOn}\">");
                result.AppendLine(factions.Coverage);
                foreach (var context in factions.SystemContext)
                    result.AppendLine($"Regional context: {context.System}: {Label(context)}; {context.Notes}");

                // Compact full index: explicit site affiliations, not inherited control.
                foreach (var system in catalog.Systems)
                {
                    result.AppendLine($"Site affiliations in {system.Name} (omitted sites are unknown):");
                    foreach (var group in system.Locations.SelectMany(l =>
                        (l.FactionAffiliations ?? new List<Affiliation>()).Select(a => (Location: l, Affiliation: a)))
                        .GroupBy(x => (x.Affiliation.FactionId, x.Affiliation.Relationship, x.Affiliation.Confidence)))
                    {
                        result.AppendLine($"  {byId[group.Key.FactionId].Name} ({group.Key.Relationship}, {group.Key.Confidence}): " +
                            string.Join("; ", group.Select(x => $"{x.Location.Name} [{x.Location.Parent}]")));
                    }
                }

                result.AppendLine("Faction index (name, type, systems):");
                foreach (var faction in factions.Factions)
                    result.AppendLine($"- {faction.Name} | {faction.Type} | {string.Join(", ", faction.Systems)}");

                result.AppendLine("Relevant faction/location detail:");
                var relevant = new Dictionary<string, int>(factionScores, StringComparer.Ordinal);
                foreach (var match in ranked)
                {
                    var location = match.Location;
                    var links = location.FactionAffiliations ?? new List<Affiliation>();
                    var regional = new List<string>();
                    var parentName = location.Parent;
                    var visited = new HashSet<string>(StringComparer.Ordinal) { location.Name };
                    while (visited.Add(parentName))
                    {
                        var parent = match.System.Locations.FirstOrDefault(l => l.Name == parentName);
                        if (parent == null) break;
                        foreach (var a in (parent.FactionAffiliations ?? new List<Affiliation>())
                            .Where(a => a.Relationship is "jurisdiction" or "security"))
                        {
                            regional.Add($"{parent.Name}: {Label(a)}");
                            relevant[a.FactionId] = Math.Max(relevant[a.FactionId], match.Score / 2);
                        }
                        parentName = parent.Parent;
                    }
                    result.AppendLine($"- {match.System.Name} / {location.Parent} / {location.Name}: " +
                        (links.Count == 0 ? "site affiliation unknown" : string.Join("; ",
                            links.Select(a => Label(a) + (string.IsNullOrWhiteSpace(a.Notes) ? "" : $": {a.Notes}")))) +
                        (regional.Count == 0 ? "" : "; parent-region context only: " + string.Join("; ", regional)));
                    foreach (var a in links)
                        relevant[a.FactionId] = Math.Max(relevant[a.FactionId], match.Score);
                }
                var selected = factions.Factions.Where(f => relevant[f.Id] > 0)
                    .OrderByDescending(f => relevant[f.Id]).ThenBy(f => f.Id, StringComparer.Ordinal).Take(12);
                foreach (var faction in selected)
                {
                    result.AppendLine($"- {faction.Name}: {faction.Summary} Gameplay: {faction.Gameplay}");
                    foreach (var relationship in faction.Relationships)
                        result.AppendLine($"  {Label(relationship)}: {relationship.Notes}");
                }
                result.AppendLine("</universe_factions>");
                Console.WriteLine($"[RP UNIVERSE] Factions {factions.Factions.Count}; {relevant.Count(x => x.Value > 0)} contextual matches.");
            }
            Console.WriteLine($"[RP UNIVERSE] Patch {catalog.Patch}; {all.Count} indexed, {ranked.Count} relevant locations; {result.Length} characters.");
            return result.ToString();
        }

        private static void ValidateGeography(Catalog catalog)
        {
            if (catalog.SchemaVersion != 1 || string.IsNullOrWhiteSpace(catalog.Patch) ||
                catalog.Connections == null || catalog.Connections.Any(pair => pair == null) ||
                catalog.Systems == null || catalog.Systems.Count == 0 ||
                catalog.Systems.Any(s => s == null || string.IsNullOrWhiteSpace(s.Name) || s.Locations == null ||
                    s.Locations.Count == 0 || s.Locations.Any(l => l == null || string.IsNullOrWhiteSpace(l.Name) ||
                        string.IsNullOrWhiteSpace(l.Parent) || string.IsNullOrWhiteSpace(l.Type) ||
                        l.Status is not ("documented" or "conditional" or "unverified" or "retired" or "not-playable"))))
                throw new InvalidDataException("Unsupported or incomplete universe catalog.");
        }

        private static void ValidateFactions(Catalog geography, FactionCatalog catalog)
        {
            if (catalog.SchemaVersion != 1 || catalog.Patch != geography.Patch ||
                catalog.Factions == null || catalog.Factions.Count == 0 || catalog.Sources == null ||
                catalog.SystemContext == null || geography.Systems == null)
                throw new InvalidDataException("Unsupported or mismatched faction catalog.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            bool ValidSources(List<string>? sources) => sources != null && sources.Count > 0 &&
                sources.All(id => id != null && catalog.Sources.ContainsKey(id));
            foreach (var f in catalog.Factions)
                if (f == null || string.IsNullOrWhiteSpace(f.Id) || !ids.Add(f.Id) ||
                    string.IsNullOrWhiteSpace(f.Name) || f.Systems == null || f.Relationships == null ||
                    !ValidSources(f.SourceIds))
                    throw new InvalidDataException("Invalid faction record.");
            bool ValidLink(Affiliation a) => a != null && a.FactionId != null && ids.Contains(a.FactionId) &&
                !string.IsNullOrWhiteSpace(a.Relationship) &&
                (a.Confidence is "documented" or "historical" or "unverified") &&
                ValidSources(a.SourceIds);
            var systemNames = geography.Systems.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            if (catalog.Factions.Any(f => f.Relationships.Any(a => !ValidLink(a))) ||
                catalog.SystemContext.Any(a => !ValidLink(a) || !systemNames.Contains(a.System)) ||
                geography.Systems.SelectMany(s => s.Locations).Any(l =>
                    (l.FactionAffiliations ?? new List<Affiliation>()).Any(a => !ValidLink(a))))
                throw new InvalidDataException("Invalid faction affiliation or source reference.");
        }

        private static string Normalize(string? text)
        {
            // Apostrophes are not word breaks; normalize punctuation and case, including
            // station identifiers such as HUR-L1 and variants such as HUR L1.
            return Regex.Replace((text ?? "").Replace("'", "").Replace("’", "")
                .ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
        }

        private static bool ContainsName(string text, string name) =>
            name.Length > 0 && (" " + text + " ").Contains(" " + name + " ", StringComparison.Ordinal);

        public sealed class Catalog
        {
            public int SchemaVersion { get; set; }
            public string Patch { get; set; } = "";
            public string ResearchedOn { get; set; } = "";
            public string Coverage { get; set; } = "";
            public List<List<string>> Connections { get; set; } = new();
            public List<StarSystem> Systems { get; set; } = new();
        }

        public sealed class StarSystem
        {
            public string Name { get; set; } = "";
            public string Notes { get; set; } = "";
            public List<Location> Locations { get; set; } = new();
        }

        public sealed class Location
        {
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            public string Parent { get; set; } = "";
            public string Type { get; set; } = "";
            public string Status { get; set; } = "";
            public string Notes { get; set; } = "";
            public List<string> Aliases { get; set; } = new();
            public List<Affiliation> FactionAffiliations { get; set; } = new();
        }

        public class Affiliation
        {
            public string FactionId { get; set; } = "";
            public string Relationship { get; set; } = "";
            public string Confidence { get; set; } = "";
            public List<string> SourceIds { get; set; } = new();
            public string Notes { get; set; } = "";
        }

        public sealed class RegionalAffiliation : Affiliation
        {
            public string System { get; set; } = "";
        }

        public sealed class Faction
        {
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            public string Type { get; set; } = "";
            public List<string> Systems { get; set; } = new();
            public List<string> Aliases { get; set; } = new();
            public string Summary { get; set; } = "";
            public string Gameplay { get; set; } = "";
            public List<string> SourceIds { get; set; } = new();
            public List<Affiliation> Relationships { get; set; } = new();
        }

        public sealed class FactionCatalog
        {
            public int SchemaVersion { get; set; }
            public string Patch { get; set; } = "";
            public string ResearchedOn { get; set; } = "";
            public string Coverage { get; set; } = "";
            public Dictionary<string, string> Sources { get; set; } = new();
            public List<RegionalAffiliation> SystemContext { get; set; } = new();
            public List<Faction> Factions { get; set; } = new();
        }
    }
}
