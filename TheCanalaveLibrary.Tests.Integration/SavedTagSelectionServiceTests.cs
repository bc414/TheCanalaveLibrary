using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Client;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="ISavedTagSelectionWriteService"/> / <see
/// cref="ISavedTagSelectionReadService"/> (WU43). Covers: CRUD + owner-gating,
/// per-user duplicate-nickname rejection, <c>IsExcluded</c> persisted both ways, wholesale entry
/// replacement on update, sort orders, public/private visibility, copy-on-write independence, and
/// the <c>SavedTagSelection.UserId</c> Cascade on user delete.
///
/// <b>Per-test seeding:</b> every test seeds users via <c>SeedUserAsync</c> and tags via the local
/// <see cref="SeedTagAsync"/> helper; Respawn resets the DB between every test — see testing.md.
///
/// Tier: Integration (real Testcontainers Postgres via <see cref="PostgresFixture"/>).
/// </summary>
[Collection("Postgres")]
public class SavedTagSelectionServiceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _ownerId;
    private int _otherUserId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _ownerId     = await SeedUserAsync("owner");
        _otherUserId = await SeedUserAsync("other");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Create
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CreateAsync_Owner_InsertsRowWithIncludedAndExcludedEntries()
    {
        int includeTag = await SeedTagAsync();
        int excludeTag = await SeedTagAsync();
        SetActiveUser(_ownerId);

        int id = await CreateAsync(new SavedTagSelectionInput(
            "Fluff Combo", "cozy no-angst", false, [includeTag], [excludeTag]));

        SavedTagSelectionDetailDto? detail = await GetDetailAsync(id);
        detail.Should().NotBeNull();
        detail!.Nickname.Should().Be("Fluff Combo");
        detail.Description.Should().Be("cozy no-angst");
        detail.OwnerUserId.Should().Be(_ownerId);
        detail.IncludedTags.Should().ContainSingle(t => t.TagId == includeTag);
        detail.ExcludedTags.Should().ContainSingle(t => t.TagId == excludeTag);
    }

    [Fact]
    public async Task CreateAsync_Anonymous_ThrowsInvalidOperation()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(FakeActiveUserContext.Anonymous());

        Func<Task> act = () => CreateAsync(new SavedTagSelectionInput("Anon", null, false, [tagId], []));
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task CreateAsync_DuplicateNicknameForSameUser_ThrowsValidationException()
    {
        int tag1 = await SeedTagAsync();
        int tag2 = await SeedTagAsync();
        SetActiveUser(_ownerId);
        await CreateAsync(new SavedTagSelectionInput("Mine", null, false, [tag1], []));

        Func<Task> act = () => CreateAsync(new SavedTagSelectionInput("mine", null, false, [tag2], [])); // case-insensitive
        await act.Should().ThrowAsync<SavedTagSelectionValidationException>();
    }

    [Fact]
    public async Task CreateAsync_SameNicknameDifferentUser_Succeeds()
    {
        int tag1 = await SeedTagAsync();
        int tag2 = await SeedTagAsync();
        SetActiveUser(_ownerId);
        await CreateAsync(new SavedTagSelectionInput("Shared Name", null, false, [tag1], []));

        SetActiveUser(_otherUserId);
        Func<Task> act = () => CreateAsync(new SavedTagSelectionInput("Shared Name", null, false, [tag2], []));
        await act.Should().NotThrowAsync();
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Update — owner gating + wholesale entry replacement
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UpdateAsync_Owner_ReplacesEntriesWholesale()
    {
        int tagA = await SeedTagAsync();
        int tagB = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Original", null, false, [tagA], []));

        await UpdateAsync(id, new SavedTagSelectionUpdate("Renamed", "new note", true, [tagB], []));

        SavedTagSelectionDetailDto? detail = await GetDetailAsync(id);
        detail!.Nickname.Should().Be("Renamed");
        detail.Description.Should().Be("new note");
        detail.IsPublic.Should().BeTrue();
        detail.IncludedTags.Should().ContainSingle(t => t.TagId == tagB);
        detail.IncludedTags.Should().NotContain(t => t.TagId == tagA, "update replaces entries wholesale, not a merge");
    }

    [Fact]
    public async Task UpdateAsync_NonOwner_AnswersAsMissing()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Locked", null, false, [tagId], []));

        SetActiveUser(_otherUserId);
        Func<Task> act = () => UpdateAsync(id, new SavedTagSelectionUpdate("Hacked"));
        await act.Should().ThrowAsync<KeyNotFoundException>(); // a private selection's existence stays unobservable
    }

    [Fact]
    public async Task UpdateAsync_OverHttp_ChangesOnlyWhatItNames()
    {
        int tagA = await SeedTagAsync();
        int tagB = await SeedTagAsync();
        int tagC = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Before", "old note", false, [tagA], [tagB]));
        ClientSavedTagSelectionWriteService client = new(Factory.CreateClient());

        await client.UpdateAsync(id, new SavedTagSelectionUpdate(Nickname: "After", Description: "new note"));
        await client.UpdateAsync(id, new SavedTagSelectionUpdate(IsPublic: true));
        SavedTagSelectionDetailDto detail = (await GetDetailAsync(id))!;
        detail.Should().BeEquivalentTo(new { Nickname = "After", Description = "new note", IsPublic = true });
        detail.IncludedTags.Should().ContainSingle(t => t.TagId == tagA);
        detail.ExcludedTags.Should().ContainSingle(t => t.TagId == tagB);

        // An empty value is a change, where a missing one is none.
        await client.UpdateAsync(id, new SavedTagSelectionUpdate(IncludedTagIds: [tagC], ExcludedTagIds: []));
        await client.UpdateAsync(id, new SavedTagSelectionUpdate(Description: ""));
        detail = (await GetDetailAsync(id))!;
        detail.Should().BeEquivalentTo(new { Nickname = "After", Description = (string?)null, IsPublic = true });
        detail.IncludedTags.Should().ContainSingle(t => t.TagId == tagC);
        detail.ExcludedTags.Should().BeEmpty();
    }

    [Fact]
    public async Task ASelectionsTags_ComeInTheOrderTheyWerePickedIn_AndStaySoWhenTheOthersChange()
    {
        int tagA = await SeedTagAsync(), tagB = await SeedTagAsync(), tagC = await SeedTagAsync();
        int[] picked = [tagC, tagA, tagB];
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Ordered", null, true, picked, []));

        await RewriteFirstEntryAsync();
        (await GetDetailAsync(id))!.IncludedTags.Select(t => t.TagId).Should().Equal(picked);
        (await GetPublicByUserAsync(_ownerId)).Single().IncludedTags.Select(t => t.TagId).Should().Equal(picked);

        await UpdateAsync(id, new SavedTagSelectionUpdate(ExcludedTagIds: [await SeedTagAsync()]));
        (await GetDetailAsync(id))!.IncludedTags.Select(t => t.TagId).Should().Equal(picked);

        // A row written again stands last in the table, where a read that names no order finds it last.
        async Task RewriteFirstEntryAsync()
        {
            using IServiceScope scope = Factory.Services.CreateScope();
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.SavedTagSelectionEntries.Where(e => e.TagId == tagC).ExecuteUpdateAsync(s => s.SetProperty(e => e.IsExcluded, false));
        }
    }

    [Fact]
    public async Task UpdateAsync_DuringAnotherOverwriteOfItsTags_WaitsForIt_ThenReplacesWhatItStored()
    {
        int tagA = await SeedTagAsync();
        int tagB = await SeedTagAsync();
        int tagC = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Mine", null, false, [tagA], []));
        await using NpgsqlConnection competing = new(ConnectionString);
        await competing.OpenAsync();
        await using NpgsqlTransaction tx = await competing.BeginTransactionAsync();
        await using (NpgsqlCommand overwrite = new($"""
            SELECT 1 FROM saved_tag_selections WHERE saved_tag_selection_id = {id} FOR NO KEY UPDATE;
            DELETE FROM saved_tag_selection_entries WHERE saved_tag_selection_id = {id};
            INSERT INTO saved_tag_selection_entries (saved_tag_selection_id, tag_id, is_excluded) VALUES ({id}, {tagB}, false);
            """, competing, tx))
            await overwrite.ExecuteNonQueryAsync();

        Task update = UpdateAsync(id, new SavedTagSelectionUpdate(IncludedTagIds: [tagC], ExcludedTagIds: []));
        (await WaitUntilAsync(AnyLockWaitAsync)).Should().BeTrue("the update reached the row the other overwrite holds");
        await tx.CommitAsync();
        await update;

        (await GetDetailAsync(id))!.IncludedTags.Should().ContainSingle().Which.TagId.Should().Be(tagC);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Delete — owner gating + cascade
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DeleteAsync_Owner_RemovesRowAndCascadesEntries()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Temp", null, false, [tagId], []));

        await DeleteAsync(id);

        (await GetDetailAsync(id)).Should().BeNull();

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.SavedTagSelectionEntries.AnyAsync(e => e.SavedTagSelectionId == id)).Should().BeFalse(
            "entries must cascade when the selection is deleted");
        (await db.Tags.AnyAsync(t => t.TagId == tagId)).Should().BeTrue(
            "deleting a selection must not delete the referenced tag");
    }

    [Fact]
    public async Task DeleteAsync_NonOwner_AnswersAsMissing()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Mine", null, false, [tagId], []));

        SetActiveUser(_otherUserId);
        Func<Task> act = () => DeleteAsync(id);
        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Reads — GetMySelectionsAsync (user-scoping + sort)
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetMySelectionsAsync_ReturnsOnlyCallersOwnSelections()
    {
        int tag1 = await SeedTagAsync();
        int tag2 = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int mineId = await CreateAsync(new SavedTagSelectionInput("Mine", null, false, [tag1], []));

        SetActiveUser(_otherUserId);
        await CreateAsync(new SavedTagSelectionInput("Theirs", null, false, [tag2], []));

        SetActiveUser(_ownerId);
        List<SavedTagSelectionSummaryDto> mine = await GetMySelectionsAsync(SavedTagSelectionSortEnum.DateCreatedDesc);
        mine.Should().ContainSingle(s => s.Id == mineId && s.Nickname == "Mine");
    }

    [Fact]
    public async Task GetMySelectionsAsync_Anonymous_ReturnsEmpty()
    {
        SetActiveUser(FakeActiveUserContext.Anonymous());
        List<SavedTagSelectionSummaryDto> result = await GetMySelectionsAsync(SavedTagSelectionSortEnum.DateCreatedDesc);
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetMySelectionsAsync_NicknameAsc_OrdersAlphabetically()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        await CreateAsync(new SavedTagSelectionInput("Zebra", null, false, [tagId], []));
        await CreateAsync(new SavedTagSelectionInput("Apple", null, false, [tagId], []));

        List<SavedTagSelectionSummaryDto> result = await GetMySelectionsAsync(SavedTagSelectionSortEnum.NicknameAsc);
        result.Select(s => s.Nickname).Should().Equal("Apple", "Zebra");
    }

    [Fact]
    public async Task GetMySelectionsAsync_NicknameDesc_OrdersReverseAlphabetically()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        await CreateAsync(new SavedTagSelectionInput("Apple", null, false, [tagId], []));
        await CreateAsync(new SavedTagSelectionInput("Zebra", null, false, [tagId], []));

        List<SavedTagSelectionSummaryDto> result = await GetMySelectionsAsync(SavedTagSelectionSortEnum.NicknameDesc);
        result.Select(s => s.Nickname).Should().Equal("Zebra", "Apple");
    }

    [Fact]
    public async Task GetMySelectionsAsync_IncludedAndExcludedCounts_ReflectEntrySplit()
    {
        int inc1 = await SeedTagAsync();
        int inc2 = await SeedTagAsync();
        int exc1 = await SeedTagAsync();
        SetActiveUser(_ownerId);
        await CreateAsync(new SavedTagSelectionInput("Counted", null, false, [inc1, inc2], [exc1]));

        SavedTagSelectionSummaryDto row = (await GetMySelectionsAsync(SavedTagSelectionSortEnum.DateCreatedDesc)).Single();
        row.IncludedCount.Should().Be(2);
        row.ExcludedCount.Should().Be(1);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Reads — GetSelectionDetailAsync visibility gate
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetSelectionDetailAsync_PrivateSelection_NonOwnerViewer_ReturnsNull()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Private", null, false, [tagId], []));

        SetActiveUser(_otherUserId);
        (await GetDetailAsync(id)).Should().BeNull();
    }

    [Fact]
    public async Task GetSelectionDetailAsync_PublicSelection_NonOwnerViewer_ReturnsDetail()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Public", null, true, [tagId], []));

        SetActiveUser(_otherUserId);
        (await GetDetailAsync(id)).Should().NotBeNull();
    }

    [Fact]
    public async Task GetSelectionDetailAsync_UnknownId_ReturnsNull()
    {
        SetActiveUser(_ownerId);
        (await GetDetailAsync(int.MaxValue)).Should().BeNull();
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Reads — GetPublicSelectionsByUserAsync (profile Tag Selections tab)
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetPublicSelectionsByUserAsync_ReturnsOnlyPublicOnes()
    {
        int tag1 = await SeedTagAsync();
        int tag2 = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int publicId = await CreateAsync(new SavedTagSelectionInput("Public One", null, true, [tag1], []));
        await CreateAsync(new SavedTagSelectionInput("Private One", null, false, [tag2], []));

        List<SavedTagSelectionDetailDto> result = await GetPublicByUserAsync(_ownerId);
        result.Should().ContainSingle(s => s.Id == publicId);
    }

    [Fact]
    public async Task GetPublicSelectionsByUserAsync_NoPublicSelections_ReturnsEmpty()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        await CreateAsync(new SavedTagSelectionInput("Private Only", null, false, [tagId], []));

        (await GetPublicByUserAsync(_ownerId)).Should().BeEmpty();
    }

    [Fact]
    public async Task GetPublicSelectionsByUserAsync_SeveralSelections_KeepsEachOnesOwnChips_NewestFirst()
    {
        // Regression net for the batched hydration: the tab loads every selection's
        // entries in ONE joined query instead of a pair of queries per selection, so the failure
        // mode this guards is chips landing on the wrong selection — invisible with a single row.
        int firstInclude  = await SeedTagAsync();
        int firstExclude  = await SeedTagAsync();
        int secondInclude = await SeedTagAsync();

        SetActiveUser(_ownerId);
        int olderId = await CreateAsync(
            new SavedTagSelectionInput("Older", null, true, [firstInclude], [firstExclude]));
        int newerId = await CreateAsync(
            new SavedTagSelectionInput("Newer", null, true, [secondInclude], []));

        List<SavedTagSelectionDetailDto> result = await GetPublicByUserAsync(_ownerId);

        result.Select(r => r.Id).Should().Equal(new[] { newerId, olderId }, "the tab sorts newest first");

        SavedTagSelectionDetailDto newer = result[0];
        newer.IncludedTags.Select(t => t.TagId).Should().Equal(secondInclude);
        newer.ExcludedTags.Should().BeEmpty();

        SavedTagSelectionDetailDto older = result[1];
        older.IncludedTags.Select(t => t.TagId).Should().Equal(firstInclude);
        older.ExcludedTags.Select(t => t.TagId).Should().Equal(firstExclude);
        older.IncludedTags.Should().AllSatisfy(t => t.TagName.Should().NotBeNullOrEmpty(),
            "chips carry Tag row data through the join, not just ids");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Copy-on-write share
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task CopyPublicSelectionAsync_PublicSource_CreatesIndependentCopyOwnedByCopier()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("Shareable", "note", true, [tagId], []));

        SetActiveUser(_otherUserId);
        int copyId = await CopyAsync(sourceId);

        SavedTagSelectionDetailDto? copy = await GetDetailAsync(copyId);
        copy.Should().NotBeNull();
        copy!.OwnerUserId.Should().Be(_otherUserId);
        copy.IsPublic.Should().BeFalse("sharing is not transitive — a copy starts private regardless of the source");
        copy.IncludedTags.Should().ContainSingle(t => t.TagId == tagId);
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_EditingCopy_DoesNotAffectSource()
    {
        int tag1 = await SeedTagAsync();
        int tag2 = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("Shareable", null, true, [tag1], []));

        SetActiveUser(_otherUserId);
        int copyId = await CopyAsync(sourceId);
        await UpdateAsync(copyId, new SavedTagSelectionUpdate("Edited Copy", null, false, [tag2], []));

        SetActiveUser(_ownerId);
        SavedTagSelectionDetailDto? source = await GetDetailAsync(sourceId);
        source!.Nickname.Should().Be("Shareable", "editing the copy must never affect the source");
        source.IncludedTags.Should().ContainSingle(t => t.TagId == tag1);
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_DeletingSource_DoesNotAffectCopy()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("Shareable", null, true, [tagId], []));

        SetActiveUser(_otherUserId);
        int copyId = await CopyAsync(sourceId);

        SetActiveUser(_ownerId);
        await DeleteAsync(sourceId);

        SetActiveUser(_otherUserId);
        (await GetDetailAsync(copyId)).Should().NotBeNull("deleting the source must not delete the copier's independent copy");
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_NoNicknameCollision_KeepsSourceNicknameVerbatim()
    {
        // Copying is a verbatim-nickname copy UNLESS it would collide with the copier's own
        // existing nicknames — no collision here, so no "(copy)" suffix is added.
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("Unique Name", null, true, [tagId], []));

        SetActiveUser(_otherUserId);
        int copyId = await CopyAsync(sourceId);
        (await GetDetailAsync(copyId))!.Nickname.Should().Be("Unique Name");
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_NicknameCollidesWithSource_AppendsCopySuffix()
    {
        int tag1 = await SeedTagAsync();
        int tag2 = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("Fluff", null, true, [tag1], []));

        SetActiveUser(_otherUserId);
        // Copier already has a selection with the exact same nickname as the source.
        await CreateAsync(new SavedTagSelectionInput("Fluff", null, false, [tag2], []));

        int copyId = await CopyAsync(sourceId);
        SavedTagSelectionDetailDto? copy = await GetDetailAsync(copyId);
        copy!.Nickname.Should().Be("Fluff (copy)");
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_NicknameAndFirstCopySuffixBothTaken_EscalatesSuffix()
    {
        int tag1 = await SeedTagAsync();
        int tag2 = await SeedTagAsync();
        int tag3 = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("Fluff", null, true, [tag1], []));

        SetActiveUser(_otherUserId);
        await CreateAsync(new SavedTagSelectionInput("Fluff", null, false, [tag2], []));
        await CreateAsync(new SavedTagSelectionInput("Fluff (copy)", null, false, [tag3], []));

        int copyId = await CopyAsync(sourceId);
        SavedTagSelectionDetailDto? copy = await GetDetailAsync(copyId);
        copy!.Nickname.Should().Be("Fluff (copy 2)");
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_CopyNicknameTakenInAnotherCase_TakesTheNextFreeOne()
    {
        // İ is a letter Postgres puts in lower case as i and .NET does not.
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("İzmir", null, false, [tagId], []));
        await CreateAsync(new SavedTagSelectionInput("izmir (copy)", null, false, [tagId], []));

        int copyId = await CopyAsync(sourceId);

        (await GetDetailAsync(copyId))!.Nickname.Should().Be("İzmir (copy 2)");
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_PrivateSourceNotOwned_AnswersAsMissing()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("Private", null, false, [tagId], []));

        SetActiveUser(_otherUserId);
        Func<Task> act = () => CopyAsync(sourceId);
        Func<Task> missing = () => CopyAsync(int.MaxValue);
        (await act.Should().ThrowAsync<SavedTagSelectionValidationException>()).Which.Message.Should().Be(
            (await missing.Should().ThrowAsync<SavedTagSelectionValidationException>()).Which.Message,
            "the copy message no longer tells a private selection from a missing one");
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_UnknownSource_ThrowsValidationException()
    {
        SetActiveUser(_ownerId);
        Func<Task> act = () => CopyAsync(int.MaxValue);
        await act.Should().ThrowAsync<SavedTagSelectionValidationException>();
    }

    [Fact]
    public async Task CopyPublicSelectionAsync_OwnPrivateSelection_Succeeds()
    {
        // The owner copying their own selection (public or not) is allowed — only a stranger needs
        // IsPublic to be true.
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int sourceId = await CreateAsync(new SavedTagSelectionInput("Mine", null, false, [tagId], []));

        int copyId = await CopyAsync(sourceId);
        (await GetDetailAsync(copyId))!.OwnerUserId.Should().Be(_ownerId);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Cascade — SavedTagSelection.UserId (Cascade on User delete)
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DeleteUser_CascadesIntoSavedTagSelectionsAndEntries()
    {
        int tagId = await SeedTagAsync();
        int userId = await SeedUserAsync("to-delete");
        SetActiveUser(userId);
        int selectionId = await CreateAsync(new SavedTagSelectionInput("Doomed", null, false, [tagId], []));

        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            UserDeletionService sut = scope.ServiceProvider.GetRequiredService<UserDeletionService>();
            (await sut.DeleteUserAsync(userId)).Should().BeTrue();
        }

        using IServiceScope verifyScope = Factory.Services.CreateScope();
        ApplicationDbContext db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.SavedTagSelections.AnyAsync(s => s.SavedTagSelectionId == selectionId)).Should().BeFalse(
            "SavedTagSelection.UserId has an OnDelete Cascade — it must be gone when the user is gone");
        (await db.SavedTagSelectionEntries.AnyAsync(e => e.SavedTagSelectionId == selectionId)).Should().BeFalse();
        (await db.Tags.AnyAsync(t => t.TagId == tagId)).Should().BeTrue(
            "deleting the user's selection must not delete the referenced tag");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Permalink read — GetPublicSelectionByIdAsync
    //
    // This path is anonymous-callable, so it carries BOTH gates itself: IsPublic and the owner's
    // ProfileVisibility (Class A). The denial cases are
    // the point of these tests: a permalink that leaks a private-profile user's selection is a
    // privacy bug, and every failure mode must be the same null so the endpoint can't be used as an
    // existence oracle.
    // ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetPublicSelectionByIdAsync_PublicSelection_VisibleProfile_ReturnsIt_ForAnonymous()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Shared", "for everyone", true, [tagId], []));

        SetActiveUser(FakeActiveUserContext.Anonymous());
        SavedTagSelectionDetailDto? detail = await GetPermalinkAsync(id);

        detail.Should().NotBeNull("a permalink is reachable logged-out by design");
        detail!.Nickname.Should().Be("Shared");
        detail.IncludedTags.Should().ContainSingle(t => t.TagId == tagId);
    }

    [Fact]
    public async Task GetPublicSelectionByIdAsync_PrivateSelection_ReturnsNull_EvenForItsOwner()
    {
        // Stricter than GetSelectionDetailAsync's owner-or-public rule on purpose: a link exists to
        // be shared, and an unpublished selection has nothing to share. Same rule as
        // GetPublicSelectionsByUserAsync, which also excludes private rows from the owner's own tab.
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Mine only", null, false, [tagId], []));

        (await GetPermalinkAsync(id)).Should().BeNull("the owner is viewing, but it isn't published");

        SetActiveUser(_otherUserId);
        (await GetPermalinkAsync(id)).Should().BeNull();

        SetActiveUser(FakeActiveUserContext.Anonymous());
        (await GetPermalinkAsync(id)).Should().BeNull();
    }

    [Fact]
    public async Task GetPublicSelectionByIdAsync_PrivateProfile_ReturnsNull_ForAnonymousAndOtherUsers()
    {
        // The selection is public, but its owner's profile is not — ProfileVisibility governs
        // profile-tab data and a permalink is just another path to it.
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Public but hidden", null, true, [tagId], []));
        await SetProfileVisibilityAsync(_ownerId, ProfileVisibility.Private);

        SetActiveUser(FakeActiveUserContext.Anonymous());
        (await GetPermalinkAsync(id)).Should().BeNull("Class A: the adversary picks the access path");

        SetActiveUser(_otherUserId);
        (await GetPermalinkAsync(id)).Should().BeNull();
    }

    [Fact]
    public async Task GetPublicSelectionByIdAsync_UsersOnlyProfile_HidesFromAnonymous_ButNotFromLoggedInViewers()
    {
        int tagId = await SeedTagAsync();
        SetActiveUser(_ownerId);
        int id = await CreateAsync(new SavedTagSelectionInput("Members only", null, true, [tagId], []));
        await SetProfileVisibilityAsync(_ownerId, ProfileVisibility.UsersOnly);

        SetActiveUser(FakeActiveUserContext.Anonymous());
        (await GetPermalinkAsync(id)).Should().BeNull();

        SetActiveUser(_otherUserId);
        (await GetPermalinkAsync(id)).Should().NotBeNull("UsersOnly admits any authenticated viewer");
    }

    [Fact]
    public async Task GetPublicSelectionByIdAsync_MissingId_ReturnsNull_IndistinguishableFromAGatedOne()
    {
        SetActiveUser(FakeActiveUserContext.Anonymous());

        (await GetPermalinkAsync(999_999)).Should().BeNull();
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Seeding helper — local to this class (mirrors TreeSearchComposeTests.SeedTagAsync)
    // ─────────────────────────────────────────────────────────────────────────────

    private async Task<int> SeedTagAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..8];
        Tag tag = new() { TagName = $"STS-Tag-{suffix}", TagTypeId = TagTypeEnum.Genre };
        db.Tags.Add(tag);
        await db.SaveChangesAsync();
        return tag.TagId;
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Private helpers — service calls
    // ─────────────────────────────────────────────────────────────────────────────

    private async Task<int> CreateAsync(SavedTagSelectionInput input)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISavedTagSelectionWriteService svc = scope.ServiceProvider.GetRequiredService<ISavedTagSelectionWriteService>();
        return await svc.CreateAsync(input);
    }

    private async Task UpdateAsync(int id, SavedTagSelectionUpdate update)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISavedTagSelectionWriteService svc = scope.ServiceProvider.GetRequiredService<ISavedTagSelectionWriteService>();
        await svc.UpdateAsync(id, update);
    }

    private async Task DeleteAsync(int id)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISavedTagSelectionWriteService svc = scope.ServiceProvider.GetRequiredService<ISavedTagSelectionWriteService>();
        await svc.DeleteAsync(id);
    }

    private async Task<int> CopyAsync(int sourceId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISavedTagSelectionWriteService svc = scope.ServiceProvider.GetRequiredService<ISavedTagSelectionWriteService>();
        return await svc.CopyPublicSelectionAsync(sourceId);
    }

    private async Task<SavedTagSelectionDetailDto?> GetDetailAsync(int id)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISavedTagSelectionReadService svc = scope.ServiceProvider.GetRequiredService<ISavedTagSelectionReadService>();
        return await svc.GetSelectionDetailAsync(id);
    }

    private async Task<List<SavedTagSelectionSummaryDto>> GetMySelectionsAsync(SavedTagSelectionSortEnum sort)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISavedTagSelectionReadService svc = scope.ServiceProvider.GetRequiredService<ISavedTagSelectionReadService>();
        return await svc.GetMySelectionsAsync(sort);
    }

    private async Task<List<SavedTagSelectionDetailDto>> GetPublicByUserAsync(int userId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISavedTagSelectionReadService svc = scope.ServiceProvider.GetRequiredService<ISavedTagSelectionReadService>();
        return await svc.GetPublicSelectionsByUserAsync(userId);
    }

    private async Task<SavedTagSelectionDetailDto?> GetPermalinkAsync(int id)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISavedTagSelectionReadService svc = scope.ServiceProvider.GetRequiredService<ISavedTagSelectionReadService>();
        return await svc.GetPublicSelectionByIdAsync(id);
    }
}
