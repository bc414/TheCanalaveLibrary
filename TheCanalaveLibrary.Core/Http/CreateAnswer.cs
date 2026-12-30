using System.ComponentModel.DataAnnotations;

namespace TheCanalaveLibrary.Core;

/// <summary>
/// What a member's create was answered with, kept for a day, so that the same one sent again after its answer was lost
/// is given that answer and not stored again. The server's <c>CreateOnceMiddleware</c> alone writes and reads it.
/// </summary>
public class CreateAnswer
{
    /// <summary>The hash of who sent it, where to, under which key and with what in it.</summary>
    [MaxLength(64)]
    public string RequestHash { get; set; } = "";

    public int UserId { get; set; }
    public DateTime DateAnswered { get; set; }
    public int StatusCode { get; set; }

    [MaxLength(256)]
    public string? ContentType { get; set; }

    public byte[] Body { get; set; } = [];
}
