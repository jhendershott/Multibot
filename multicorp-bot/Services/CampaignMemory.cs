using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace multicorp_bot.Services
{
    // Pure public-state transformation. The caller holds the GM lock and
    // persists the returned copy only after the entire operation succeeds.
    public static class CampaignMemory
    {
        private static bool AllowedCollection(string collection) =>
            collection == "confirmedEvents" || collection == "evidence";

        private static bool Matches(JsonNode? node, string entry) =>
            node is JsonValue value && value.TryGetValue<string>(out var text)
                && string.Equals(text, entry, StringComparison.Ordinal);

        public static JsonObject Apply(JsonObject current,
            IReadOnlyList<StateCorrection> corrections,
            IEnumerable<string> publicEvents, IEnumerable<string> evidence,
            bool correctionsApproved)
        {
            if (corrections.Count > 0 && !correctionsApproved)
                throw new InvalidDataException("Memory corrections require authorization.");

            // A bad record anywhere in the batch must not modify the input
            // or leave a partially applied correction on disk.
            var state = current.DeepClone().AsObject();

            if (corrections.Count > 0)
            {
                var targets = new HashSet<(string Collection, string Original)>();
                foreach (var correction in corrections)
                {
                    if (correction == null || !AllowedCollection(correction.Collection)
                        || string.IsNullOrWhiteSpace(correction.Original)
                        || string.IsNullOrWhiteSpace(correction.Replacement)
                        || string.IsNullOrWhiteSpace(correction.Reason)
                        || correction.Original == correction.Replacement
                        || !targets.Add((correction.Collection, correction.Original))
                        || current[correction.Collection] is not JsonArray existing
                        || existing.Count(x => Matches(x, correction.Original)) != 1)
                        throw new InvalidDataException("Invalid or unmatched correction.");
                }

                // Avoid ambiguous chained corrections in a single response.
                if (corrections.Any(c => targets.Contains((c.Collection, c.Replacement))))
                    throw new InvalidDataException("Overlapping correction targets.");

                state["correctionHistory"] ??= new JsonArray();
                if (state["correctionHistory"] is not JsonArray history)
                    throw new InvalidDataException("Invalid correction history.");

                foreach (var correction in corrections)
                {
                    var entries = state[correction.Collection]!.AsArray();
                    int index = Enumerable.Range(0, entries.Count)
                        .Single(i => Matches(entries[i], correction.Original));

                    // Do not create a duplicate when the corrected record
                    // already exists.
                    if (entries.Any(x => Matches(x, correction.Replacement)))
                        entries.RemoveAt(index);
                    else
                        entries[index] = JsonValue.Create(correction.Replacement);

                    history.Add(new JsonObject
                    {
                        ["collection"] = correction.Collection,
                        ["original"] = correction.Original,
                        ["replacement"] = correction.Replacement,
                        ["reason"] = correction.Reason,
                        ["timestamp"] = DateTime.UtcNow.ToString("O")
                    });
                }
            }

            var obsolete = GetSupersededEntries(state);
            Append(state, "confirmedEvents", publicEvents, obsolete);
            Append(state, "evidence", evidence, obsolete);
            return state;
        }

        private static HashSet<(string Collection, string Entry)> GetSupersededEntries(JsonObject state)
        {
            var obsolete = new HashSet<(string Collection, string Entry)>();
            if (state["correctionHistory"] == null)
                return obsolete;

            if (state["correctionHistory"] is not JsonArray history)
                throw new InvalidDataException("Invalid correction history.");

            foreach (var node in history)
            {
                if (node is not JsonObject record
                    || record["collection"] is not JsonValue collectionValue
                    || !collectionValue.TryGetValue<string>(out var collection)
                    || !AllowedCollection(collection)
                    || record["original"] is not JsonValue originalValue
                    || !originalValue.TryGetValue<string>(out var original)
                    || record["replacement"] is not JsonValue replacementValue
                    || !replacementValue.TryGetValue<string>(out var replacement)
                    || string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(replacement))
                    throw new InvalidDataException("Invalid correction history record.");

                obsolete.Add((collection, original));
                // A later explicit authorized correction can restore an old
                // record; ordinary append operations still cannot restore it.
                obsolete.Remove((collection, replacement));
            }

            return obsolete;
        }

        private static void Append(JsonObject state, string collection, IEnumerable<string> entries,
            HashSet<(string Collection, string Entry)> obsolete)
        {
            state[collection] ??= new JsonArray();
            var array = state[collection]!.AsArray();

            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry) || obsolete.Contains((collection, entry))
                    || array.Any(x => Matches(x, entry)))
                    continue;

                array.Add(entry);
            }
        }
    }
}
