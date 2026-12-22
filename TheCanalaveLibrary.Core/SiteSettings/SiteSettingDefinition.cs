namespace TheCanalaveLibrary.Core;

/// <summary>One site setting: its key, the name its page and a refusal give it, its default and the range its value is held to.</summary>
public sealed record SiteSettingDefinition(string Key, string Name, int Default, int Min, int Max)
{
    /// <summary>The refusal for a value outside the range, or null when the value is inside it.</summary>
    public string? RangeError(int value) =>
        value < Min || value > Max ? $"{Name} must be between {Min} and {Max}." : null;
}
