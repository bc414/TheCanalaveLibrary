using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Minimal in-memory fakes for the Saved Tag Selection services (WU43), shared by
/// <see cref="SavedTagSelectionLoadFlyoutTests"/>, <see cref="SavedTagSelectionSaveDialogTests"/>,
/// and <see cref="TagFilterTests"/>.
/// </summary>

internal sealed class FakeSavedTagSelectionReadService : ISavedTagSelectionReadService
{
    public List<SavedTagSelectionSummaryDto> MySelections { get; set; } = [];
    public Dictionary<int, SavedTagSelectionDetailDto> DetailsById { get; set; } = [];

    /// <summary>
    /// Permalink-reachable selections, keyed by id. Deliberately a SEPARATE dictionary from
    /// <see cref="DetailsById"/>: the real service applies two extra gates (IsPublic, the owner's
    /// ProfileVisibility) to this path, so a fake that aliased them would let a component test pass
    /// against a shape the server would refuse.
    /// </summary>
    public Dictionary<int, SavedTagSelectionDetailDto> PermalinkById { get; set; } = [];

    /// <summary>Thrown by the owner list read, if set (a refused open or sort change).</summary>
    public Exception? MySelectionsException { get; set; }

    /// <summary>The sort of each owner list read, in turn.</summary>
    public List<SavedTagSelectionSortEnum> SortsAsked { get; } = [];

    public Task<List<SavedTagSelectionSummaryDto>> GetMySelectionsAsync(SavedTagSelectionSortEnum sort)
    {
        SortsAsked.Add(sort);
        return MySelectionsException is null ? Task.FromResult(MySelections) : Task.FromException<List<SavedTagSelectionSummaryDto>>(MySelectionsException);
    }

    public Task<SavedTagSelectionDetailDto?> GetSelectionDetailAsync(int id) =>
        Task.FromResult(DetailsById.GetValueOrDefault(id));

    public Task<List<SavedTagSelectionDetailDto>> GetPublicSelectionsByUserAsync(int userId) =>
        Task.FromResult(new List<SavedTagSelectionDetailDto>());

    public Task<SavedTagSelectionDetailDto?> GetPublicSelectionByIdAsync(int id) =>
        Task.FromResult(PermalinkById.GetValueOrDefault(id));
}

internal sealed class FakeSavedTagSelectionWriteService : ISavedTagSelectionWriteService
{
    public SavedTagSelectionInput? LastCreateInput { get; private set; }
    public int? LastDeletedId { get; private set; }
    public int NextId { get; set; } = 1;

    /// <summary>Throw this on the next CreateAsync call, if set (validation-error test path).</summary>
    public Exception? ThrowOnCreate { get; set; }

    public Task<int> CreateAsync(SavedTagSelectionInput input)
    {
        if (ThrowOnCreate is not null) throw ThrowOnCreate;
        LastCreateInput = input;
        return Task.FromResult(NextId);
    }

    public SavedTagSelectionUpdate? LastUpdate { get; private set; }

    public Task UpdateAsync(int id, SavedTagSelectionUpdate update)
    {
        LastUpdate = update;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(int id)
    {
        LastDeletedId = id;
        return Task.CompletedTask;
    }

    public Task<int> CopyPublicSelectionAsync(int sourceId) => Task.FromResult(NextId);
}

internal sealed class FakeUserSettingsService : IUserSettingsService
{
    /// <summary>Configurable knob (WU-DiscoveryOverrideUI): SearchPageTests sets a non-default
    /// value to verify SearchPage reads this instead of its hardcoded fallback.</summary>
    public int DefaultPaginationSize { get; set; } = 20;

    /// <summary>Configurable knob (WU-DiscoveryOverrideUI): default DatePublished preserves the
    /// original hardcoded value for every test that doesn't care about this field.</summary>
    public DefaultSortOrder DefaultSearchSort { get; set; } = DefaultSortOrder.DatePublished;

    public SavedTagSelectionSortEnum SavedTagSelectionSort { get; set; } = SavedTagSelectionSortEnum.DateCreatedDesc;

    public Rating DefaultStoryRating { get; set; } = Rating.T;

    /// <summary>How many times a page read the viewer's settings (anonymous viewers must
    /// never call it — the WASM client's read is auth-required).</summary>
    public int GetMySettingsCalls { get; private set; }

    /// <summary>When set, <see cref="GetMySettingsAsync"/> throws it: a WASM tab whose cookie expired after
    /// prerender (the pages' page-size read is best-effort — WU-TrackerFixes review fixes).</summary>
    public Exception? GetMySettingsException { get; set; }

    /// <summary>What <see cref="GetMySettingsAsync"/> waits for: pending to hold its answer back.</summary>
    public Task SettingsRead { get; set; } = Task.CompletedTask;

    public async Task<UserSettingsDto> GetMySettingsAsync()
    {
        await SettingsRead;
        return Settings();
    }

    private UserSettingsDto Settings()
    {
        GetMySettingsCalls++;
        if (GetMySettingsException is not null) throw GetMySettingsException;
        return new UserSettingsDto(
            Tagline: null,
            ProfilePictureRelativeUrl: null,
            ThemeId: 1,
            PrefersAnimatedSprites: true,
            Reader: new ReaderSettingsDto(
                "Georgia", 16, 1.5f, 800, false, true, DefaultPaginationSize,
                DefaultSearchSort, ReadingBackgroundEnum.SiteDefault, SavedTagSelectionSort),
            Privacy: new PrivacySettingsDto(
                ProfileVisibility.Public, true, SocialInteractionPermission.Public,
                SocialInteractionPermission.UsersOnly, true, false, false),
            Author: new AuthorSettingsDto(DefaultStoryRating));
    }

    public Task UpdateProfileAsync(UpdateProfileDto dto) => Task.CompletedTask;
    public Task UpdateReaderSettingsAsync(ReaderSettingsDto dto) => Task.CompletedTask;
    /// <summary>What <see cref="UpdatePrivacySettingsAsync"/> answers: faulted to refuse it, pending to hold it.</summary>
    public Task PrivacyWrite { get; set; } = Task.CompletedTask;
    public Task UpdatePrivacySettingsAsync(PrivacySettingsDto dto) => PrivacyWrite;
    public Task UpdateAuthorSettingsAsync(AuthorSettingsDto dto) => Task.CompletedTask;
    public Task UpdateAppearanceAsync(int themeId, bool prefersAnimated) => Task.CompletedTask;
    public Task<string> UploadProfilePictureAsync(Stream content, string contentType) => Task.FromResult("");
}
