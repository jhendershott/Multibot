using System.Text.Json.Serialization;

public class StateCorrection
{
    [JsonPropertyName("collection")]
    public string Collection { get; set; } = "";

    [JsonPropertyName("original")]
    public string Original { get; set; } = "";

    [JsonPropertyName("replacement")]
    public string Replacement { get; set; } = "";

    [JsonPropertyName("reason")]
    public string Reason { get; set; } = "";
}
