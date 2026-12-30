namespace TheCanalaveLibrary.Server;

/// <summary>
/// Deletes each create's kept answer within the hour once it is a day old (<see cref="CreateOnceMiddleware"/>), since one
/// can hold the text of a private message. <c>TestAppFactory</c> removes this worker.
/// </summary>
public sealed class CreateAnswerCleanupWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<CreateAnswerCleanupWorker> logger)
    : ScopedSweepWorker<ApplicationDbContext>(
        scopeFactory, logger, TimeSpan.FromHours(1), "Create answer cleanup sweep")
{
    protected override Task SweepAsync(ApplicationDbContext writeDb, CancellationToken stoppingToken) =>
        CreateOnceMiddleware.DeleteExpiredAsync(writeDb, stoppingToken);
}
