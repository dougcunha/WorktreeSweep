using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorktreeSweep;

internal sealed record ReportSummary(int Remove, int Review, int Keep);

internal sealed record JsonReport(
    bool Applied,
    int RepositoriesScanned,
    ReportSummary Summary,
    IReadOnlyList<SweepItem> Items,
    IReadOnlyList<string> Errors);

/// <summary>
/// JSON serialization generated at compile time. Native AOT does not allow reflection-based serialization.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SweepConfig))]
[JsonSerializable(typeof(JsonReport))]
internal sealed partial class SweepJsonContext : JsonSerializerContext
{
    /// <summary>Writes non-ASCII characters as text, not as \u escapes, so that paths and branch names stay readable.</summary>
    public static SweepJsonContext Readable => s_readable ??= new(new JsonSerializerOptions(Default.Options!)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private static SweepJsonContext? s_readable;
}
