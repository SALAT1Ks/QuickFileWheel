namespace QuickFileWheel.Models;

/// <summary>
/// Outcome produced by an <see cref="Core.IFileConverter"/> execution.
/// </summary>
public sealed record ConversionResult(
    bool Success,
    string Message,
    IReadOnlyList<string> OutputPaths,
    bool CopiedToClipboard = false,
    bool RequiresFlyout = false,
    Exception? Error = null,
    bool IsCancelled = false)
{
    public static ConversionResult Ok(
        string message,
        IReadOnlyList<string>? outputPaths = null,
        bool copiedToClipboard = false,
        bool requiresFlyout = false) =>
        new(
            Success: true,
            Message: message,
            OutputPaths: outputPaths ?? Array.Empty<string>(),
            CopiedToClipboard: copiedToClipboard,
            RequiresFlyout: requiresFlyout);

    public static ConversionResult Fail(string message, Exception? error = null) =>
        new(
            Success: false,
            Message: message,
            OutputPaths: Array.Empty<string>(),
            Error: error);

    public static ConversionResult Cancelled(string message = "Операция отменена.") =>
        new(
            Success: false,
            Message: message,
            OutputPaths: Array.Empty<string>(),
            IsCancelled: true);
}
