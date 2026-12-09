using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.SharedUI;

/// <summary>
/// The single source for group audience label + badge classes (Indicator role — mirrors
/// <see cref="StatusBadges"/>) and for a group folder's select label.
///
/// Every arm is a FULL LITERAL class string — Tailwind's JIT scans source for literals, so
/// interpolated class construction would silently generate nothing (the bare-name-trap family).
/// </summary>
public static class GroupDisplayFormat
{
    public static string AudienceBadgeLabel(GroupAudienceType type) => type switch
    {
        GroupAudienceType.SfwOnly => "SFW Only",
        GroupAudienceType.Mature  => "Mature",
        _                         => "Standard"
    };

    public static string AudienceBadgeClasses(GroupAudienceType type) => type switch
    {
        GroupAudienceType.Mature  => "bg-(--color-danger)/10 text-(--color-danger) ring-(--color-danger)/30",
        GroupAudienceType.SfwOnly => "bg-(--color-warning)/10 text-(--color-warning) ring-(--color-warning)/30",
        _                         => "bg-(--color-surface-raised) text-(--color-text-muted) ring-(--color-border)"
    };

    /// <summary>
    /// A group's folder tree as select options, depth-first, each label indented one em dash per
    /// level: the one labelling of a folder in a select.
    /// </summary>
    public static List<(int Id, string Label)> FolderOptions(IReadOnlyList<GroupFolderDto> folders)
    {
        List<(int Id, string Label)> options = [];
        Add(folders, depth: 0);
        return options;

        void Add(IReadOnlyList<GroupFolderDto> level, int depth)
        {
            foreach (GroupFolderDto folder in level)
            {
                options.Add((folder.GroupFolderId, new string('—', depth) + " " + folder.Name));
                Add(folder.Children, depth + 1);
            }
        }
    }
}
