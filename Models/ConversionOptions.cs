namespace QuickFileWheel.Models;

/// <summary>
/// Options controlling converter execution and output placement.
/// </summary>
public sealed class ConversionOptions
{
    public string? OutputDirectory { get; init; }
    public string? CustomOutputName { get; init; }
    public bool OverwriteExisting { get; init; }
    public int ImageQuality { get; init; } = 90;
    public IReadOnlyDictionary<string, string>? Extra { get; init; }

    public static ConversionOptions Default { get; } = new();
}
