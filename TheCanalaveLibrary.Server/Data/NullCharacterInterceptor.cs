using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Leaves the null character out of a text that is a command's parameter by itself, since Postgres answers one there, a
/// name looked up or a term searched for too, with an error (22021). <see cref="PlainText"/> does it for a stored plain
/// text before this, where a text left empty can still be refused, and one inside a JSON column is not yet escaped.
/// Not covered: a text inside a list sent as one parameter, or inside a list in a JSON column, of which the site has
/// one, a passkey's transports (<see cref="CanalaveUserStore"/> cleans them).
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
