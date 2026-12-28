namespace TheCanalaveLibrary.Core;

/// <summary>
/// Category of a lossy or noteworthy event during import (WU38d). Unrepresentable
/// source formatting is stripped <b>with a warning</b>, never silently — the allowlist is the
/// fidelity contract and the author gets told what didn't survive it.
/// </summary>
public enum ImportWarningKind
{
    /// <summary>Source contained images — the chapter allowlist has no <c>img</c>.</summary>
    ImagesDropped,

    /// <summary>A named style/construct the reader didn't recognize (Mammoth conversion message).</summary>
    UnrecognizedStyle,

    /// <summary>Formatting with no allowlist equivalent was flattened (e.g. tables, deep headings).</summary>
    UnsupportedFormatting,

    /// <summary>The file (or a split segment) produced no readable text.</summary>
    EmptyContent,

    /// <summary>A text file (TXT/HTML/Markdown) wasn't valid UTF-8 and was read as Windows-1252
    /// (<c>ImportTextDecoder</c>; WU-ParityAndRemaining, 2026-10-13).</summary>
    EncodingFallback,

    /// <summary>A link's address names no site, as one to a place inside the file does, or is no web or email address.
    /// Appended last: the enum travels over JSON by number.</summary>
    LinksDropped
}

/// <summary>One import warning, shown to the importing author in the review UI.</summary>
public record ImportWarning(ImportWarningKind Kind, string Message);
