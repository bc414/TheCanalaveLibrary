using System.Text.Json.Serialization;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// An option row within <see cref="PollEditDto"/>. <see cref="PollOptionId"/> null = new option;
/// non-null = retain the existing option (preserving its votes) with possibly-updated text.
/// Final SortOrder is the row's index in <see cref="PollEditDto.Options"/>.
/// </summary>
public record PollOptionEditDto(int? PollOptionId, string Text)
{
    /// <summary>Tells the editor's rows apart, since two blank new options are alike in all else. A copy with another text
    /// keeps it, as does the one the server cleans, which on a circuit the editor goes on with after a refused save.</summary>
    [JsonIgnore]
    public object Row { get; } = new();
}

/// <summary>
/// Create/update payload for a poll (both site and blog-post kinds — the target is fixed by the
/// service method, never by the DTO). On update with existing votes, the three config fields
/// must match the stored values (config lock — service-enforced) and <see cref="DateOpened"/>
/// must be unchanged.
/// </summary>
public class PollEditDto
{
    public string PollName { get; set; } = string.Empty;
    public string? Description { get; set; }

    /// <summary>Null = open immediately; on update, a poll that is open already keeps its open date. A future value
    /// schedules the open.</summary>
    public DateTime? DateOpened { get; set; }

    /// <summary>Null = indefinite (open until manually closed).</summary>
    public DateTime? DateClosed { get; set; }

    public bool AllowMultiple { get; set; }
    public PollResultsVisibility ResultsVisibility { get; set; }
    public PollAnonymityMode AnonymityMode { get; set; }

    public List<PollOptionEditDto> Options { get; set; } = [];

    /// <summary>
    /// The ids of the stored options an update deletes, each with how many votes its editor has agreed to delete with
    /// it: the update is refused where an option has more by then. An option neither here nor in <see cref="Options"/>,
    /// one added since the editor was opened, is kept. Unused on create.
    /// </summary>
    public Dictionary<int, int> RemovedOptionVotes { get; set; } = [];

    /// <summary>
    /// Tier-2 validation (mirrors <c>BlogPostValidations</c>' CanSave pattern).
    /// Returns an empty list when saveable at <paramref name="nowUtc"/>.
    /// </summary>
    public List<string> CanSave(DateTime nowUtc)
    {
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(PollName))
            errors.Add("A poll needs a name.");
        else if (PollName.Trim().Length > 256)
            errors.Add("Poll name must be 256 characters or fewer.");

        if (Description is { Length: > 2048 })
            errors.Add("Description must be 2048 characters or fewer.");

        if (!Enum.IsDefined(ResultsVisibility))
            errors.Add("Choose a valid setting for when results are visible.");
        if (!Enum.IsDefined(AnonymityMode))
            errors.Add("Choose a valid setting for voter names.");

        List<string> texts = Options
            .Select(o => o.Text?.Trim() ?? string.Empty)
            .ToList();

        if (texts.Count < 2)
            errors.Add("A poll needs at least two options.");
        if (texts.Any(string.IsNullOrWhiteSpace))
            errors.Add("Options cannot be blank.");
        if (texts.Any(t => t.Length > 2048))
            errors.Add("Options must be 2048 characters or fewer.");
        if (texts.Where(t => t.Length > 0).Distinct(StringComparer.Ordinal).Count()
            != texts.Count(t => t.Length > 0))
            errors.Add("Options must be unique within the poll.");

        // Saved, it would end the voting for good, which only the poll's own Close now does, once it has asked. Said
        // before the open date is looked at: whoever typed the time on their own clock is told the time in UTC.
        if (DateClosed <= nowUtc)
            errors.Add($"The closing time has already passed. It is in UTC, where it is now {nowUtc:MMM d, yyyy HH:mm}.");
        else if (DateClosed <= DateOpened) // with no open date sent, the poll is open by now, before any time to come
            errors.Add("The close date must be after the open date.");

        return errors;
    }
}
