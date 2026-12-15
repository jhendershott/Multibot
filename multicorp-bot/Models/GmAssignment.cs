using System.Collections.Generic;
using System.Text.Json.Serialization;

public class GmAssignment
{
    [JsonPropertyName("title")]
    public required string Title { get; set; }
    [JsonPropertyName("requiredObjectives")]
    public required List<string> RequiredObjectives { get; set; }
    [JsonPropertyName("optionalObjectives")]
    public required List<string> OptionalObjectives { get; set; }
    [JsonPropertyName("completionRequirements")]
    public required List<string> CompletionRequirements { get; set; }
    [JsonPropertyName("expectedOutcome")]
    public required string ExpectedOutcome { get; set; }
    [JsonPropertyName("nextStep")]
    public required string NextStep { get; set; }
}
