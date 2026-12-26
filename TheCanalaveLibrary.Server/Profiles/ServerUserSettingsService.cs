using Microsoft.EntityFrameworkCore;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Server-side implementation of <see cref="IUserSettingsService"/> (WU30).
/// This is the sanctioned self-referential editing service (spec §3.5): all methods resolve the
/// target user from <see cref="IActiveUserContext"/>; none take a userId parameter; all throw
/// <see cref="InvalidOperationException"/> when the caller is not authenticated.
/// See <c>layer2-services.md</c> §"Self-Referential Editing Exception" for the full rationale.
///
/// Injection: <see cref="ApplicationDbContext"/> (write),
///            <see cref="ReadOnlyApplicationDbContext"/> (read, for <c>GetMySettingsAsync</c>),
///            <see cref="IActiveUserContext"/>,
///            <see cref="IImageStorageService"/>,
///            <see cref="IHtmlSanitizationService"/>,
///            <see cref="SavedClaims"/> (told of what a sign-in carries a copy of).
/// </summary>
public class ServerUserSettingsService(
    ApplicationDbContext writeDb,
    IDbContextFactory<ReadOnlyApplicationDbContext> readDbFactory,
    IActiveUserContext activeUser,
    IImageStorageService imageStorage,
    IHtmlSanitizationService sanitizer,
    SavedClaims savedClaims,
    ILogger<ServerUserSettingsService> logger) : IUserSettingsService
{
    // Resolves and validates the current user id — throws when anonymous.
    private int RequireCurrentUserId()
    {
        if (activeUser.UserId is not int id)
            throw new InvalidOperationException("This operation requires an authenticated user.");
        return id;
    }

    // ── Read ────────────────────────────────────────────────────────────────────

    public async Task<UserSettingsDto> GetMySettingsAsync()
    {
        int userId = RequireCurrentUserId();

        await using ReadOnlyApplicationDbContext readDb = await readDbFactory.CreateDbContextAsync();
        var row = await readDb.Users
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.Tagline,
                u.ProfilePictureRelativeUrl,
                u.ThemeId,
                u.PrefersAnimatedSprites,
                u.ShowMatureContent,
                u.AllowDiscoveryFromHiddenFavorites,
                u.PinnedStoryId,
                u.ReaderSettings,
                u.PrivacySettings,
                u.AuthorSettings
            })
            .FirstOrDefaultAsync()
            ?? throw new KeyNotFoundException($"User {userId} not found.");

        ReaderSettingsDto reader = new(
            row.ReaderSettings.FontName,
            row.ReaderSettings.FontSize,
            row.ReaderSettings.LineHeight,
            row.ReaderSettings.TextWidth,
            row.ReaderSettings.JustifyText,
            row.ReaderSettings.CollapseCommentThreads,
            row.ReaderSettings.DefaultPaginationSize,
            row.ReaderSettings.DefaultSearchSort,
            row.ReaderSettings.ReadingBackground,
            row.ReaderSettings.SavedTagSelectionSort);

        PrivacySettingsDto privacy = new(
            row.PrivacySettings.ProfileVisibility,
            row.PrivacySettings.ShowActivityStatus,
            row.PrivacySettings.AllowProfileComments,
            row.PrivacySettings.AllowPrivateMessages,
            row.PrivacySettings.ShowUserStats,
            row.ShowMatureContent,
            row.AllowDiscoveryFromHiddenFavorites);

        AuthorSettingsDto author = new(row.AuthorSettings.DefaultStoryRating, row.PinnedStoryId);

        return new UserSettingsDto(
            row.Tagline,
            row.ProfilePictureRelativeUrl,
            row.ThemeId,
            row.PrefersAnimatedSprites,
            reader,
            privacy,
            author);
    }

    // ── Write — Profile section ─────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task UpdateProfileAsync(UpdateProfileDto dto)
    {
        int userId = RequireCurrentUserId();

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new UserSettingsValidationException(errors);

        // One transaction: the form's two fields are stored together or neither is.
        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            User user = await LockAccountAsync(userId);

            if (dto.Tagline is not null)
                user.Tagline = dto.Tagline.Trim();

            await writeDb.SaveChangesAsync();

            // Update the cold partition (UserProfile.Text) only when the caller passed a value.
            if (dto.ProfileTextHtml is not null)
            {
                // An emptied bio editor clears the bio.
                string? sanitized = RichTextContent.NullIfBlank(sanitizer.Sanitize(dto.ProfileTextHtml));

                // A member's first bio makes the row.
                await writeDb.Database.ExecuteSqlAsync($"""
                    INSERT INTO user_profiles (user_id, text) VALUES ({userId}, {sanitized})
                    ON CONFLICT (user_id) DO UPDATE SET text = EXCLUDED.text
                    """);
            }
        });
    }

    /// <summary>
    /// Locks the caller's account to the end of the caller's transaction, and returns it tracked. A save stores only
    /// what differs from what it read, so of two saves of one form at once the later waits here, then reads what the
    /// first stored and replaces all of it.
    /// </summary>
    private async Task<User> LockAccountAsync(int userId) =>
        (await writeDb.Users
            .FromSql($"""SELECT * FROM "AspNetUsers" WHERE id = {userId} FOR NO KEY UPDATE""")
            .ToListAsync()).SingleOrDefault()
        ?? throw new KeyNotFoundException($"User {userId} not found.");

    // ── Write — JSON group sections ─────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task UpdateReaderSettingsAsync(ReaderSettingsDto dto)
    {
        int userId = RequireCurrentUserId();

        List<string> errors = dto.CanSave();
        // Past Paging's ceiling the pager would count pages the server never serves; ck_users_default_pagination_size holds it too.
        if (dto.DefaultPaginationSize is < 1 or > Paging.MaxSize)
            errors.Add($"The default page size must be between 1 and {Paging.MaxSize}.");
        if (errors.Count > 0) throw new UserSettingsValidationException(errors);

        User user = await writeDb.Users.FindAsync(userId)
            ?? throw new KeyNotFoundException($"User {userId} not found.");

        user.ReaderSettings = new ReaderSettings
        {
            FontName                 = dto.FontName,
            FontSize                 = dto.FontSize,
            LineHeight               = dto.LineHeight,
            TextWidth                = dto.TextWidth,
            JustifyText              = dto.JustifyText,
            CollapseCommentThreads   = dto.CollapseCommentThreads,
            DefaultPaginationSize    = dto.DefaultPaginationSize,
            DefaultSearchSort        = dto.DefaultSearchSort,
            ReadingBackground        = dto.ReadingBackground,
            SavedTagSelectionSort    = dto.SavedTagSelectionSort
        };

        await writeDb.SaveChangesAsync();
    }

    /// <inheritdoc/>
    public async Task UpdatePrivacySettingsAsync(PrivacySettingsDto dto)
    {
        int userId = RequireCurrentUserId();

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new UserSettingsValidationException(errors);

        await WriteTransaction.RunAsync(writeDb, async () =>
        {
            User user = await LockAccountAsync(userId);

            user.PrivacySettings = new PrivacySettings
            {
                ProfileVisibility    = dto.ProfileVisibility,
                ShowActivityStatus   = dto.ShowActivityStatus,
                AllowProfileComments = dto.AllowProfileComments,
                AllowPrivateMessages = dto.AllowPrivateMessages,
                ShowUserStats        = dto.ShowUserStats
            };

            // Patch the hot scalar columns that live outside the JSON blob.
            // These are updated atomically in the same SaveChangesAsync call as the JSON group.
            user.ShowMatureContent                  = dto.ShowMatureContent;
            user.AllowDiscoveryFromHiddenFavorites  = dto.AllowDiscoveryFromHiddenFavorites;

            await writeDb.SaveChangesAsync();
        });
        await savedClaims.KeepAsync(writeDb, userId);
    }

    /// <inheritdoc/>
    public async Task UpdateAuthorSettingsAsync(AuthorSettingsDto dto)
    {
        int userId = RequireCurrentUserId();

        List<string> errors = dto.CanSave();
        if (errors.Count > 0) throw new UserSettingsValidationException(errors);

        // Pinned Story (WU40): the UI only offers the user's own stories, but the
        // gate lives here — the pinned story must be the caller's own AND publicly visible
        // (published statuses 2..7, not taken down; same predicate the discovery mart uses).
        // writeDb is the ground-truth context (no display filters), so check explicitly.
        UserSettingsValidationException NotPinnable() => new(
            [$"Story {dto.PinnedStoryId} cannot be pinned by user {userId}: it must be their own, published, visible story."]);
        if (dto.PinnedStoryId is int pinnedId)
        {
            bool pinnable = await writeDb.Stories.AnyAsync(s =>
                s.StoryId == pinnedId
                && s.AuthorId == userId
                && !s.IsTakenDown
                && s.StoryStatusId >= StoryStatusEnum.InProgress
                && s.StoryStatusId <= StoryStatusEnum.OpenBeta);

            if (!pinnable)
                throw NotPinnable();
        }

        try
        {
            await WriteTransaction.RunAsync(writeDb, async () =>
            {
                User user = await LockAccountAsync(userId);

                user.PinnedStoryId = dto.PinnedStoryId;
                user.AuthorSettings = new AuthorSettings
                {
                    DefaultStoryRating = dto.DefaultStoryRating
                };

                await writeDb.SaveChangesAsync();
            });
        }
        // The story was deleted after its check: the same answer as a missing one.
        catch (DbUpdateException ex) when (DbErrors.IsViolationOf(ex, PostgresErrorCodes.ForeignKeyViolation, "fk_asp_net_users_stories_pinned_story_id"))
        {
            throw NotPinnable();
        }
    }

    // ── Write — Appearance section ───────────────────────────────────

    /// <inheritdoc/>
    public async Task UpdateAppearanceAsync(int themeId, bool prefersAnimated)
    {
        int userId = RequireCurrentUserId();

        if (!await writeDb.Themes.AnyAsync(t => t.ThemeId == themeId))
            throw new UserSettingsValidationException([$"Theme {themeId} doesn't exist."]);

        // Both are hot scalar columns — ExecuteUpdateAsync avoids a round-trip load.
        int rows = await writeDb.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.ThemeId,               themeId)
                .SetProperty(u => u.PrefersAnimatedSprites, prefersAnimated));

        if (rows == 0)
            throw new KeyNotFoundException($"User {userId} not found.");

        await savedClaims.KeepAsync(writeDb, userId);
    }

    // ── Write — Profile picture ──────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<string> UploadProfilePictureAsync(Stream content, string contentType)
    {
        int userId = RequireCurrentUserId();

        // Read the old path before overwriting so we can clean it up (orphan-bug fix).
        string? oldPath = await writeDb.Users
            .Where(u => u.Id == userId)
            .Select(u => u.ProfilePictureRelativeUrl)
            .FirstOrDefaultAsync();

        // Delegate storage and key construction to IImageStorageService.
        // Stored key: users/{userId}/profile-{uuid}.{ext} (ImageUploadRules.BuildKey). Order per owner
        // ruling: write blob → persist column → best-effort delete the old blob (layer2-services.md
        // §"Image Storage — blob ownership and cleanup").
        string relativeUrl = await imageStorage.SaveAsync(
            content, contentType, ImageKind.ProfilePicture, ownerId: userId);

        // Patch the hot column directly — avoid a round-trip load.
        int rows = await writeDb.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.ProfilePictureRelativeUrl, relativeUrl));

        // The account is gone; the new blob is left to the orphan sweep.
        if (rows == 0)
            throw new KeyNotFoundException($"User {userId} not found.");

        // Best-effort cleanup of the old blob. A failed delete must not surface to the user —
        // the upload already succeeded. Skip if the old path is null (no previous picture) or
        // somehow the same (shouldn't happen with uuid keys, but guard anyway).
        if (oldPath is not null && oldPath != relativeUrl)
        {
            try { await imageStorage.DeleteAsync(oldPath); }
            catch (Exception ex)
            {
                logger.LogWarning(ex,
                    "Best-effort delete of replaced profile image {ImagePath} failed for user {UserId} — blob orphaned",
                    oldPath, userId);
            }
        }

        return relativeUrl;
    }
}
