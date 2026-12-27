namespace TheCanalaveLibrary.Core;

/// <summary>
/// Tier-2 validation for blog post DTOs — static extension methods shared between server and
/// (future) client validation. Mirrors <see cref="CommentValidations"/> (WU19).
/// Content is validated <em>before</em> HTML sanitization, through <see cref="RichTextContent.IsBlank"/>:
/// an emptied editor's <c>&lt;p&gt;&lt;br&gt;&lt;/p&gt;</c> is blank too.
/// </summary>
public static class BlogPostValidations
{
    private const int TitleMaxLength = 256;

    /// <summary>The write service's one refusal of a linked story, deleted or another author's. The editor page knows it by
    /// this text, the only thing of it that crosses HTTP.</summary>
    public const string LinkedStoryRefusal = "You can only link your own stories.";

    /// <summary>
    /// Returns a list of validation error messages, or an empty list when the DTO is valid.
    /// The caller (write service) throws <see cref="BlogPostValidationException"/> if the list
    /// is non-empty.
    /// </summary>
    public static List<string> CanSave(this CreateProfileBlogPostDto dto) =>
        RatedPostErrors(dto.Title, dto.Content, dto.Rating);

    /// <inheritdoc cref="CanSave(CreateProfileBlogPostDto)"/>
    public static List<string> CanSave(this UpdateBlogPostDto dto) =>
        RatedPostErrors(dto.Title, dto.Content, dto.Rating);

    /// <summary>The checks of a post its author rates; a site announcement's DTOs send no rating.</summary>
    internal static List<string> RatedPostErrors(string title, string content, Rating rating)
    {
        List<string> errors = TitleAndContentErrors(title, content);
        if (!Enum.IsDefined(rating))
            errors.Add("Choose a valid rating.");
        return errors;
    }

    /// <summary>The title and content checks every blog post kind's <c>CanSave</c> runs.</summary>
    internal static List<string> TitleAndContentErrors(string title, string content)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(title))
            errors.Add("Title must not be empty.");
        else if (title.Length > TitleMaxLength)
            errors.Add($"Title must be {TitleMaxLength} characters or fewer.");
        if (RichTextContent.IsBlank(content))
            errors.Add("Content must not be empty.");
        return errors;
    }
}
