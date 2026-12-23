using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Leaves the null character out of every text a command sends, since Postgres answers one in any of them, a name
/// looked up or a term searched for too, with an error (22021). <see cref="PlainText"/> does it for a stored plain
/// text before this, where a text left empty can still be refused, and one inside a JSON column is not yet escaped.
/// </summary>
internal sealed class NullCharacterInterceptor : DbCommandInterceptor
{
    internal static readonly NullCharacterInterceptor Instance = new();

    public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
    {
        foreach (DbParameter parameter in result.Parameters)
            if (parameter.Value is string text && text.Contains('\0'))
                parameter.Value = text.Replace("\0", "");
        return result;
    }
}
