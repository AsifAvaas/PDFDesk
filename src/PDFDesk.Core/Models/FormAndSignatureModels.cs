using PDFDesk.Core.Services;

namespace PDFDesk.Core.Models;

/// <summary>
/// Standard AcroForm interactive field types detected by PDFium.
/// </summary>
public enum PdfFormFieldType
{
    Unknown = 0,
    PushButton = 1,
    CheckBox = 2,
    RadioButton = 3,
    ComboBox = 4,
    ListBox = 5,
    TextField = 6,
    Signature = 7
}

/// <summary>
/// Represents an interactive AcroForm field on a PDF page, anchored in PDF coordinates (72 DPI points).
/// </summary>
public sealed class PdfFormField
{
    public int PageIndex { get; init; }
    public int AnnotIndex { get; init; }
    public string Name { get; init; } = string.Empty;
    public PdfFormFieldType FieldType { get; init; }
    public Rect2D PdfBounds { get; init; }
    public bool IsMultiline { get; init; }
    public string Value { get; set; } = string.Empty;
    public bool IsChecked { get; set; }
    public IReadOnlyList<string> Options { get; init; } = [];
}

/// <summary>
/// Represents a reusable saved e-signature stored locally on the user's machine.
/// </summary>
public sealed record SavedSignatureItem(
    string Id,
    string Name,
    string FilePath,
    DateTime CreatedAtUtc);
