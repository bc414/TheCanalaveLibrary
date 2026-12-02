namespace TheCanalaveLibrary.Core;

/// <summary>
/// Download formats for story export (WU38c). Each value has exactly one writer in
/// <c>Server/Export/</c>; adding a format = one enum value + one writer + one dispatch arm in
/// <c>ServerExportService</c>. MOBI deliberately absent
/// (obsolete — Kindle ingests EPUB directly). PDF <em>import</em> is a different feature.
/// </summary>
public enum ExportFormat
{
    Epub,
    Pdf,
    Html,
    Txt,
    Markdown,
    Docx
}
