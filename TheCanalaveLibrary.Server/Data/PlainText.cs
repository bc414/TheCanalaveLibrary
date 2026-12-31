using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Leaves out of a stored plain text what it cannot hold: the null character, which Postgres refuses, and the marks
/// that force a direction or close an isolate (U+202A to U+202E, U+2066 to U+2069), which come along unseen with a
/// copied name and turn around the rest of any sentence that quotes it. U+200E and U+200F, which right-to-left
/// writing uses, stay. <see cref="ApplicationDbContext"/> cleans what it saves; a write that stores typed text
/// without a save calls <see cref="Stored"/> on it before it checks it.
/// </summary>
internal static partial class PlainText
{
    private static readonly SearchValues<char> LeftOut =
        SearchValues.Create("\0\u202A\u202B\u202C\u202D\u202E\u2066\u2067\u2068\u2069");

    /// <summary>The columns that hold rich text, whose writing may use the direction marks. Any other text is plain.</summary>
    private static readonly HashSet<(Type, string)> RichText =
    [
        (typeof(BaseBlogPost), nameof(BaseBlogPost.Content)),
        (typeof(BaseComment), nameof(BaseComment.CommentText)),
        (typeof(ChapterContent), nameof(ChapterContent.ChapterText)),
        (typeof(ChapterContent), nameof(ChapterContent.TopAuthorsNote)),
        (typeof(ChapterContent), nameof(ChapterContent.BottomAuthorsNote)),
        (typeof(PrivateMessage), nameof(PrivateMessage.MessageText)),
        (typeof(RecommendationDetail), nameof(RecommendationDetail.Text)),
        (typeof(StoryDetail), nameof(StoryDetail.LongDescription)),
        (typeof(UserProfile), nameof(UserProfile.Text)),
        (typeof(Vouch), nameof(Vouch.VouchText)),
    ];

    /// <summary>The text without them, nor the space at either end that one of them kept from being trimmed.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    internal static string? Clean(string? text) =>
        text.AsSpan().ContainsAny(LeftOut) ? string.Concat(text!.Where(c => !LeftOut.Contains(c))).Trim() : text;

    /// <summary>The text as it is stored. One of nothing but invisible characters, these or any other
    /// (<see cref="PlainTextContent.IsBlank"/>), is refused, not stored as none: only its service knows whether it is
    /// required. One of spaces alone passes.</summary>
    [return: NotNullIfNotNull(nameof(text))]
    internal static string? Stored(string? text, string label)
    {
        string? kept = Clean(text);
        if (PlainTextContent.IsBlank(kept) && !string.IsNullOrWhiteSpace(text))
            throw new PlainTextException($"{label} holds nothing but invisible characters. Clear it or type something.");
        return kept;
    }

    /// <summary>Puts every plain text a save is about to store through <see cref="Stored"/>.</summary>
    internal static void CleanTracked(ChangeTracker tracker)
    {
        foreach (EntityEntry entry in tracker.Entries().Where(e => e.State is EntityState.Added or EntityState.Modified))
            foreach (IProperty column in entry.Metadata.GetFlattenedProperties()) // those inside a JSON column too
            {
                PropertyEntry property = entry.Property(column);
                if (property.CurrentValue is not string text || RichText.Contains((column.DeclaringType.ClrType, column.Name)))
                    continue;
                string kept = Stored(text, Label(column));
                if (kept != text) property.CurrentValue = kept;
            }
    }

    /// <summary>A property's name as words: <c>GroupName</c> is "Group name".</summary>
    private static string Label(IProperty column) =>
        WordStart().Replace(column.Name, start => $" {start.Value.ToLowerInvariant()}");

    [GeneratedRegex("(?<!^)[A-Z]")]
    private static partial Regex WordStart();
}

/// <summary>A typed text of nothing but invisible characters, which <see cref="PlainText.Stored"/> refuses.</summary>
public sealed class PlainTextException(string error) : CanalaveValidationException(error, [error]);
