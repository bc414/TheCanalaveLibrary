namespace TheCanalaveLibrary.Server.Data.Configurations;

/// <summary>A CHECK's SQL holding a smallint enum column to the enum's defined values, so a value
/// added to the enum changes the model and the next migration carries it.</summary>
internal static class DefinedEnum
{
    public static string In<TEnum>(string column) where TEnum : struct, Enum =>
        $"{column} IN ({string.Join(", ", Enum.GetValues<TEnum>().Select(v => Convert.ToInt16(v)))})";
}
