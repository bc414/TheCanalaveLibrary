using Microsoft.EntityFrameworkCore;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// A save changes or deletes a row that was deleted after it was read, by another tab, a moderator or a cascade.
/// <see cref="ApplicationDbContext"/> throws it in place of EF's <see cref="DbUpdateConcurrencyException"/>. It is a
/// <see cref="KeyNotFoundException"/>, so a call that catches nothing answers a record deleted at that moment as one
/// already gone. A call that answers otherwise once the row is gone reads it inside <see cref="WriteTransaction.RunAsync{T}"/>,
/// which starts over on what is there then, or catches this.
/// </summary>
internal sealed class RowDeletedException(string message, DbUpdateConcurrencyException? inner = null)
    : KeyNotFoundException(message, inner);
