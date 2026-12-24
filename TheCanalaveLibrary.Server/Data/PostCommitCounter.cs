namespace TheCanalaveLibrary.Server;

/// <summary>
/// Moves a counter after the write it counts has been committed. A failure is logged and goes no further: that
/// write is stored, so a caller told that it failed would make it a second time, while the daily recompute
/// (<see cref="UserStatRecalculator"/>, <see cref="ContentCounterRecalculator"/>) corrects the counter. Never
/// inside a <see cref="WriteTransaction"/>, whose other statements a failed one takes back with it.
/// </summary>
internal static class PostCommitCounter
{
    /// <param name="logger">The calling service's.</param>
    /// <param name="counter">The counter's column.</param>
    /// <param name="subjectId">What was written to, or whose count it is.</param>
    /// <param name="move">The counter's statement, with any read that only it needs.</param>
    internal static async Task MoveAsync(ILogger logger, string counter, long subjectId, Func<Task> move)
    {
        try
        {
            await move();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "{Counter} was not moved for {SubjectId} after its write was stored; the daily recompute corrects it",
                counter, subjectId);
        }
    }
}
