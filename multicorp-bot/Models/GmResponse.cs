using System.Collections.Generic;
using System.Text.Json.Serialization;

public class GmResponse
{
    [JsonPropertyName("narrative")]
    public required string Narrative { get; set; }

    [JsonPropertyName("assignment")]
    public required GmAssignment? Assignment { get; set; }

    [JsonPropertyName("publicEvents")]
    public required List<string> PublicEvents { get; set; }

    [JsonPropertyName("newEvidence")]
    public required List<string> NewEvidence { get; set; }

    [JsonPropertyName("privateEvents")]
    public required List<string> PrivateEvents { get; set; }

    [JsonPropertyName("stateCorrections")]
    public List<StateCorrection> StateCorrections { get; set; } = new();

    [JsonPropertyName("requiresPlayerResponse")]
    public required bool RequiresPlayerResponse { get; set; }
}