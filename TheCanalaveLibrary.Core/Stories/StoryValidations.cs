using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Core;

public static class StoryValidations
{
    /// <summary>The most rows each of a story's tag, character and pairing lists takes: the save's tag
    /// gates read each list whole, and no story needs more.</summary>
    public const int MaxRowsPerList = 100;

    // The columns' lengths: the entities, the story form and the save's checks read them here.
    public const int MaxTitleLength = 255;
    public const int MaxShortDescriptionLength = 500;
    public const int MaxExternalLinkUrlLength = 2048;

    public static List<string> CanSave(this IEditableStoryProperties story)
    {
        
        List<string> errorReasons = new List<string>();

        //1. Checking for empty fields, and for text past its column's length
        if (string.IsNullOrWhiteSpace(story.Title))
        {
            errorReasons.Add("Title is required");
        }
        else if (story.Title.Length > MaxTitleLength)
        {
            errorReasons.Add($"Title must be {MaxTitleLength} characters or fewer.");
        }

        if (string.IsNullOrWhiteSpace(story.ShortDescription))
        {
            errorReasons.Add("Short description is required");
        }
        else if (story.ShortDescription.Length > MaxShortDescriptionLength)
        {
            errorReasons.Add($"Short description must be {MaxShortDescriptionLength} characters or fewer.");
        }

        if (RichTextContent.IsBlank(story.LongDescription))
        {
            errorReasons.Add("Long description is required");
        }
        
        //2. Tag validation
        if (story.StoryTags.Count > MaxRowsPerList)
            errorReasons.Add($"A story can carry at most {MaxRowsPerList} tags.");
        if (story.StoryCharacters.Count > MaxRowsPerList)
            errorReasons.Add($"A story can carry at most {MaxRowsPerList} characters.");
        if (story.StoryCharacterPairings.Count > MaxRowsPerList)
            errorReasons.Add($"A story can carry at most {MaxRowsPerList} pairings.");
        if (!story.StoryTags.Any(t => t.TagTypeEnum == TagTypeEnum.Setting))
        {
            errorReasons.Add("Your story must have at least one Setting tag selected.");
        }
        if (!story.StoryTags.Any(t => t.TagTypeEnum == TagTypeEnum.Genre))
        {
            errorReasons.Add("Your story must have at least one Genre tag selected.");
        }

        if (story.StoryCharacters.Count(sc => sc.Priority == TagPriority.Primary) > 5)
        {
            errorReasons.Add("Your story cannot have more than 5 Primary Character tags");
        }
        if (story.StoryTags.Count(t => t.TagTypeEnum == TagTypeEnum.Genre && t.Priority == TagPriority.Primary) > 2)
        {
            errorReasons.Add("Your story cannot have more than 2 Primary Genre tags");
        }

        //3. Enum binding: an out-of-range short binds silently into either enum.
        // Any DEFINED PostApprovalStatus is accepted here — entry-set membership is checked only at
        // submit and at moderator approve, so a legacy published story whose value is e.g. OnHiatus
        // still saves (layer2-services.md §"Story Lifecycle").
        if (!Enum.IsDefined(story.Rating))
        {
            errorReasons.Add("Choose a valid rating.");
        }
        if (!Enum.IsDefined(story.PostApprovalStatus))
        {
            errorReasons.Add("Choose a valid status for when the story is published.");
        }

        //4. Tag, character and pairing rows: their enums bind as silently, and a custom name or
        // note past its column's length fails the insert. The editors' inputs carry the same bounds.
        if (story.StoryTags.Any(t => !Enum.IsDefined(t.Priority))
            || story.StoryCharacters.Any(c => !Enum.IsDefined(c.Priority))
            || story.StoryCharacterPairings.Any(p => !Enum.IsDefined(p.Priority)))
        {
            errorReasons.Add("Choose a valid priority for every tag, character and pairing.");
        }
        if (story.StoryCharacterPairings.Any(p => !Enum.IsDefined(p.PairingType)))
        {
            errorReasons.Add("Choose a valid type for every pairing.");
        }
        if (story.StoryTags.Select(t => t.CustomName).Concat(story.StoryCharacters.Select(c => c.CustomName))
            .Any(name => name?.Length > TagValidations.MaxCustomNameLength))
        {
            errorReasons.Add($"A custom name must be {TagValidations.MaxCustomNameLength} characters or fewer.");
        }
        if (story.StoryTags.Select(t => t.Nuance).Concat(story.StoryCharacters.Select(c => c.Nuance))
            .Any(note => note?.Length > TagValidations.MaxNuanceLength))
        {
            errorReasons.Add($"A note must be {TagValidations.MaxNuanceLength} characters or fewer.");
        }

        return errorReasons;
    }

    /// <summary>What is wrong with a story's original dates, which <see cref="IEditableStoryProperties"/> does not carry:
    /// each save asks this beside <see cref="CanSave"/>.</summary>
    public static List<string> CheckOriginalDates(DateOnly? published, DateOnly? lastUpdated) =>
        lastUpdated < published ? ["The original last update can't be before the story was originally published."] : [];
}