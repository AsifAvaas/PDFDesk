namespace PDFDesk.Core.Models;

/// <summary>
/// AES-256 password and permission settings for PDF encryption.
/// </summary>
public sealed record PdfSecurityOptions(
    string UserPassword,
    string OwnerPassword,
    bool AllowPrint = true,
    bool AllowCopy = false,
    bool AllowModify = false);

/// <summary>
/// Summary of a PDF file size optimization operation.
/// </summary>
public sealed record PdfOptimizationResult(
    long OriginalBytes,
    long OptimizedBytes)
{
    public long SavedBytes => Math.Max(0, OriginalBytes - OptimizedBytes);
    public double ReductionPercent => OriginalBytes > 0
        ? Math.Max(0, (OriginalBytes - OptimizedBytes) * 100.0 / OriginalBytes)
        : 0;
}
