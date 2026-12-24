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
                return BuildPrompt(catalog, playerInput, recentHistory, publicState, canon);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                       ex is JsonException || ex is InvalidDataException)
            {
                Console.WriteLine($"[RP UNIVERSE] Catalog unavailable: {ex.GetType().Name}");
                return Guardrails + "\nUniverse catalog unavailable. Do not assert new named destinations; " +
                    "use player-confirmed locations or current in-game contract markers and disclose the limitation out of character.";
            }
        }

        public static string BuildPrompt(Catalog catalog, string? playerInput,
            IEnumerable<string> recentHistory, string publicState, string canon)
        {
            if (catalog.SchemaVersion != 1 || string.IsNullOrWhiteSpace(catalog.Patch) ||
                catalog.Systems == null || catalog.Systems.Count == 0 ||
                catalog.Systems.Any(s => string.IsNullOrWhiteSpace(s.Name) || s.Locations == null ||
                    s.Locations.Count == 0 || s.Locations.Any(l => string.IsNullOrWhiteSpace(l.Name) ||
                        string.IsNullOrWhiteSpace(l.Parent) || string.IsNullOrWhiteSpace(l.Type) ||
                        l.Status is not ("documented" or "conditional" or "unverified" or "retired" or "not-playable"))))
                throw new InvalidDataException("Unsupported or incomplete universe catalog.");

            var all = catalog.Systems.SelectMany(s => s.Locations.Select(l => (System: s, Location: l))).ToList();
            var input = Normalize(playerInput);
            var recent = recentHistory.TakeLast(6).Reverse().Select(Normalize).ToArray();
            var state = Normalize(publicState);
            var historyCanon = Normalize(canon);

            int Score(Location location)
            {
                var names = new[] { location.Name }.Concat(location.Aliases ?? new List<string>())
                    .Select(Normalize).Where(n => n.Length > 0).ToArray();
                bool Match(string text) => names.Any(n => ContainsName(text, n));
                if (Match(input)) return 100;
                for (int i = 0; i < recent.Length; i++)
                    if (Match(recent[i])) return 80 - i * 5;
                if (Match(state)) return 40;
                if (Match(historyCanon)) return 20;
                return 0;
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
            Console.WriteLine($"[RP UNIVERSE] Patch {catalog.Patch}; {all.Count} indexed, {ranked.Count} relevant locations; {result.Length} characters.");
            return result.ToString();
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
        }
    }
}
