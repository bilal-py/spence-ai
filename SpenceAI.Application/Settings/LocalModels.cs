using System.Text.RegularExpressions;

namespace SpenceAI.Application.Settings;

/// <summary>A model Spence suggests for Ollama. All of them read images, so receipt photos work too.</summary>
public record LocalModel(string Name, string Label, double DownloadGb, int MinRamGb, string Note);

public record PullProgress(string Status, long? Total, long? Completed);

/// <param name="RamGb">This computer's memory, rounded; 0 when unknown.</param>
public record LocalAiStatus(bool OllamaRunning, IReadOnlyList<string> Installed, int RamGb, LocalModel Recommended, IReadOnlyList<LocalModel> Models);

/// <summary>
/// The one list of suggested local models (Settings, the first-run setup and the website's AI guide follow it).
/// Check ollama.com/library before changing it: names and sizes there are the truth.
/// </summary>
public static partial class LocalModels
{
    public static readonly IReadOnlyList<LocalModel> All =
    [
        new("gemma3:4b", "Light", 3.3, 8, "Works on most laptops. Good for receipts and short statements."),
        new("gemma3:12b", "Better", 8.1, 24, "More accurate on long statements. Wants 24 GB of memory, or a graphics card."),
    ];

    public static LocalModel Recommend(int ramGb) =>
        All.Where(m => ramGb >= m.MinRamGb).MaxBy(m => m.MinRamGb) ?? All[0];

    /// <summary>Physical memory in whole GB (a 16 GB machine reports a little under 16, so round).</summary>
    public static int RamGb()
    {
        var bytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return bytes <= 0 ? 0 : (int)Math.Round(bytes / (1024.0 * 1024 * 1024));
    }

    /// <summary>Ollama model names: "gemma3:4b", "library/qwen3-vl:8b". Nothing that could reach a shell or a path.</summary>
    public static bool IsValidName(string? name) => name is not null && NamePattern().IsMatch(name);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._\-/]{0,79}(:[A-Za-z0-9._\-]{1,40})?$")]
    private static partial Regex NamePattern();
}
