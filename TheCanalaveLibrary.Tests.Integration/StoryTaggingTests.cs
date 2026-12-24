using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for structured story tagging (WU37 Phase 5; reshaped by
/// WU-TagFanon). Covers character routing (StoryCharacter vs StoryTag), the custom-name gate
/// (IsOc/CustomName require Tag.AllowCustomName; Nuance never gated), multi-OC-per-species
/// uniqueness, ContentWarning priority coercion, index-based pairing persistence,
/// GetStoryForEditAsync round-trip, and the discovery character-filter branch in ApplyFilters.
/// Tier: Integration (Testcontainers Postgres).
/// </summary>
[Collection("Postgres")]
public class StoryTaggingTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _authorId;
    private int _settingTagId;
    private int _settingTagWithCustomNameId;
    private int _genreTagId;
    private int _charTagId;
    private int _charTagAllowCustomNameId;
    private int _cwTagId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _authorId = await SeedUserAsync();
        await SeedBaseTagsAsync();
    }

    // ── Character routing ──────────────────────────────────────────────────────

    [Fact]
    public async Task CreateStory_WithCharacter_RoutesToStoryCharacters_NotStoryTags()
    {
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _charTagId, Priority = TagPriority.Primary }
        ]);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        bool inCharacters = await db.Set<StoryCharacter>().AnyAsync(sc => sc.StoryId == storyId && sc.CharacterTagId == _charTagId);
        bool inFlatTags = await db.Set<StoryTag>().AnyAsync(st => st.StoryId == storyId && st.TagId == _charTagId);

        inCharacters.Should().BeTrue("character must be stored in StoryCharacters");
        inFlatTags.Should().BeFalse("character must NOT appear in flat StoryTags");
    }

    // ── ContentWarning coercion ────────────────────────────────────────────────

    [Fact]
    public async Task CreateStory_WithContentWarning_CoercesToPrimaryRegardlessOfSubmittedPriority()
    {
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(extraFlatTags:
        [
            new StoryTagDTO { TagId = _cwTagId, TagTypeEnum = TagTypeEnum.ContentWarning, Priority = TagPriority.Supporting }
        ]);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        StoryTag? cwRow = await db.Set<StoryTag>().FirstOrDefaultAsync(st => st.StoryId == storyId && st.TagId == _cwTagId);
        cwRow.Should().NotBeNull();
        cwRow!.Priority.Should().Be(TagPriority.Primary, "server always coerces ContentWarning to Primary");
    }

    // ── Custom-name gate (WU-TagFanon) ─────────────────────────────────────────

    [Fact]
    public async Task CreateStory_WithOcFlagOnUngatedTag_ThrowsStoryValidationException()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _charTagId, IsOc = true, CustomName = "My OC" }
        ]);

        await act.Should().ThrowAsync<StoryValidationException>("tag does not allow custom-named characters");
    }

    [Fact]
    public async Task CreateStory_WithCustomNameButNoOcFlag_ThrowsStoryValidationException()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = false, CustomName = "Rogue Name" }
        ]);

        await act.Should().ThrowAsync<StoryValidationException>("a character custom name requires the OC flag");
    }

    [Fact]
    public async Task CreateStory_WithOcOverlayOnGatedTag_Succeeds()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = true, CustomName = "Kira", Nuance = "Friendly Pikachu OC" }
        ]);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task CreateStory_NuanceOnUngatedCharacter_Succeeds()
    {
        // Nuance is NEVER gated — a portrayal note is legal on canon/fanon characters
        // (the WU-TagFanon split: the gate covers custom naming only).
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _charTagId, Nuance = "competent portrayal" }
        ]);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task CreateStory_TwoOcsOfOneSpecies_WithDistinctNames_Succeeds()
    {
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = true, CustomName = "Saura" },
            new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = true, CustomName = "Spiky" }
        ]);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        int rows = await db.Set<StoryCharacter>().CountAsync(sc => sc.StoryId == storyId && sc.CharacterTagId == _charTagAllowCustomNameId);
        rows.Should().Be(2, "a story may hold several custom-named characters of one species");
    }

    [Theory]
    [InlineData("Saura")]
    [InlineData("\u2068 saura \u2069")] // the same name once it is stored, but for its case
    public async Task CreateStory_TwoCharactersSameTagSameName_ThrowsStoryValidationException(string again)
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = true, CustomName = "Saura" },
            new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = true, CustomName = again }
        ]);

        await act.Should().ThrowAsync<StoryValidationException>("duplicate (tag, custom name) pairs are rejected before the unique index fires");
    }

    [Fact]
    public async Task CreateStory_TwoUnnamedRowsOfOneSpecies_ThrowsStoryValidationException()
    {
        // Nulls are NOT distinct — at most one unnamed row per (story, tag).
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _charTagId },
            new StoryCharacterDto { CharacterTagId = _charTagId }
        ]);

        await act.Should().ThrowAsync<StoryValidationException>();
    }

    // ── Flat-tag overlay (WU-TagFanon: SettingDetail folded onto StoryTag) ─────

    [Fact]
    public async Task CreateStory_FlatCustomNameOnUngatedTag_ThrowsStoryValidationException()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(extraFlatTags:
        [
            new StoryTagDTO { TagId = _settingTagId, TagTypeEnum = TagTypeEnum.Setting, CustomName = "Custom Pallet" }
        ]);

        (await act.Should().ThrowAsync<StoryValidationException>("tag does not allow custom names"))
            .Which.Errors.Should().Contain($"Tag(s) {_settingTagId} do not allow custom names.");
    }

    [Fact]
    public async Task CreateStory_FlatOverlayOnGatedTag_PersistsOnStoryTagRow()
    {
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(extraFlatTags:
        [
            new StoryTagDTO
            {
                TagId = _settingTagWithCustomNameId, TagTypeEnum = TagTypeEnum.Setting,
                CustomName = "Custom Viridian", Nuance = "Alternate timeline"
            }
        ]);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        StoryTag? row = await db.Set<StoryTag>().FirstOrDefaultAsync(st => st.StoryId == storyId && st.TagId == _settingTagWithCustomNameId);
        row.Should().NotBeNull();
        row!.CustomName.Should().Be("Custom Viridian");
        row.Nuance.Should().Be("Alternate timeline");
    }

    [Fact]
    public async Task CreateStory_NuanceOnUngatedGenre_Succeeds()
    {
        // The universal portrayal note: "slow burn, no love triangle" on a plain Genre tag.
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(extraFlatTags:
        [
            new StoryTagDTO { TagId = _cwTagId, TagTypeEnum = TagTypeEnum.ContentWarning, Nuance = "chapter 3 only" }
        ]);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        StoryTag? row = await db.Set<StoryTag>().FirstOrDefaultAsync(st => st.StoryId == storyId && st.TagId == _cwTagId);
        row!.Nuance.Should().Be("chapter 3 only", "Nuance is never gated, any tag type");
    }

    // ── Pairing constraints (index-based members — WU-TagFanon) ────────────────

    [Fact]
    public async Task CreateStory_PairingWithFewerThanTwoDistinctMembers_ThrowsStoryValidationException()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(
            characters: [new StoryCharacterDto { CharacterTagId = _charTagId }],
            pairings:
            [
                new StoryCharacterPairingDto
                {
                    PairingType = CharacterPairingType.Romantic,
                    MemberIndexes = [0]   // only 1 member
                }
            ]);

        await act.Should().ThrowAsync<StoryValidationException>("pairing needs ≥2 distinct members");
    }

    [Fact]
    public async Task CreateStory_PairingMemberIndexOutOfRange_ThrowsStoryValidationException()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(
            characters: [new StoryCharacterDto { CharacterTagId = _charTagId }],
            pairings:
            [
                new StoryCharacterPairingDto
                {
                    PairingType = CharacterPairingType.Romantic,
                    MemberIndexes = [0, 5]  // index 5 has no character row
                }
            ]);

        await act.Should().ThrowAsync<StoryValidationException>("pairing member index out of range");
    }

    // ── Tag existence and stored type (WU-ParityAndRemaining) ──────────────────────────
    // ValidateStructuredTagGatesAsync's first block trusts only Tag rows. Before it, a forged
    // TagTypeEnum passed CanSave's required-Setting/Genre rule, a missing id reached the database as a
    // raw FK DbUpdateException (a 500), and a Character tag in StoryTags or a non-Character tag as a
    // CharacterTagId was stored silently.

    [Fact]
    public async Task CreateStory_AForgedTagType_IsRefused()
    {
        // No real Setting tag: the ContentWarning tag claims to be one, so CanSave's
        // "at least one Setting" rule passed on the DTO's word.
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(flatTagsInsteadOfTheDefaults:
        [
            new StoryTagDTO { TagId = _cwTagId, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary },
            new StoryTagDTO { TagId = _genreTagId, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary },
        ]);

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().ContainSingle(e => e.Contains(_cwTagId.ToString()) && e.Contains("stored type"));
        (await StoryCountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateStory_ANonexistentTagId_IsAValidationRefusal_NotAForeignKeyFault()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(extraFlatTags:
        [
            new StoryTagDTO { TagId = int.MaxValue, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Supporting }
        ]);

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Contain($"Tag(s) {int.MaxValue} don't exist.");
    }

    [Fact]
    public async Task CreateStory_ANonexistentCharacterTagId_IsAValidationRefusal()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = int.MaxValue - 1 }
        ]);

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Contain($"Tag(s) {int.MaxValue - 1} don't exist.");
    }

    [Fact]
    public async Task CreateStory_ACharacterTagInTheFlatTagList_IsRefused()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(extraFlatTags:
        [
            new StoryTagDTO { TagId = _charTagId, TagTypeEnum = TagTypeEnum.Character, Priority = TagPriority.Primary }
        ]);

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().ContainSingle(e => e.Contains("character tags"));
        (await StoryCountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateStory_AGenreTagAsACharacter_IsRefused()
    {
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(characters:
        [
            new StoryCharacterDto { CharacterTagId = _genreTagId }
        ]);

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Contain($"Tag(s) {_genreTagId} aren't character tags.");
        (await StoryCountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateStory_APairingListingOneCharacterTwice_IsRefused_NotARawPrimaryKeyFault()
    {
        // [0, 0, 1] has two distinct members, so the ≥2 rule passed, and the mapper then added two
        // members with one primary key — a DbUpdateException (500) before WU-ParityAndRemaining.
        SetActiveUser(_authorId);
        Func<Task> act = () => CreateStoryViaServiceAsync(
            characters:
            [
                new StoryCharacterDto { CharacterTagId = _charTagId },
                new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId },
            ],
            pairings:
            [
                new StoryCharacterPairingDto { PairingType = CharacterPairingType.Romantic, MemberIndexes = [0, 0, 1] }
            ]);

        (await act.Should().ThrowAsync<StoryValidationException>())
            .Which.Errors.Should().Equal(["A pairing can't list the same character twice."]);
    }

    /// <summary>
    /// The gate reads stored types as a scalar projection (WU-ParityAndRemaining review fixes,
    /// 2026-10-13). Its first version materialized whole <c>Tag</c> entities, which the circuit-scoped
    /// write context tracked; after an admin re-typed a tag, the same circuit's next save was judged
    /// against the cached type — the fresh declaration refused, the stale one accepted. One DI scope
    /// stands in for one circuit; the re-type runs in a second scope, as an admin's would.
    /// </summary>
    [Fact]
    public async Task OnOneCircuit_AfterAnAdminReTypesATag_TheNextSaveIsJudgedOnTheStoredType()
    {
        int movingTagId;
        using (IServiceScope seed = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = seed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Tag moving = new() { TagName = $"Moving-{Guid.NewGuid():N}"[..20], TagTypeId = TagTypeEnum.Genre };
            db.Tags.Add(moving);
            await db.SaveChangesAsync();
            movingTagId = moving.TagId;
        }

        SetActiveUser(_authorId);
        using IServiceScope circuit = Factory.Services.CreateScope();
        IStoryWriteService writeService = circuit.ServiceProvider.GetRequiredService<IStoryWriteService>();
        StoryTagDTO Declared(TagTypeEnum type) =>
            new() { TagId = movingTagId, TagTypeEnum = type, Priority = TagPriority.Supporting };

        await writeService.CreateStoryAsync(BuildCreateDto(extraFlatTags: [Declared(TagTypeEnum.Genre)]));

        using (IServiceScope admin = Factory.Services.CreateScope())
        {
            await admin.ServiceProvider.GetRequiredService<ApplicationDbContext>().Tags
                .Where(t => t.TagId == movingTagId)
                .ExecuteUpdateAsync(u => u.SetProperty(t => t.TagTypeId, TagTypeEnum.Setting));
        }

        (await FluentActions.Awaiting(() =>
                    writeService.CreateStoryAsync(BuildCreateDto(extraFlatTags: [Declared(TagTypeEnum.Genre)])))
                .Should().ThrowAsync<StoryValidationException>("the editor's type is stale now"))
            .Which.Errors.Should().ContainSingle(e => e.Contains(movingTagId.ToString()) && e.Contains("stored type"));
        await FluentActions.Awaiting(() =>
                writeService.CreateStoryAsync(BuildCreateDto(extraFlatTags: [Declared(TagTypeEnum.Setting)])))
            .Should().NotThrowAsync("a freshly loaded editor declares the tag's new type");
    }

    /// <summary>A moderator's change of a tag's type that the save meets uncommitted is waited for and seen.</summary>
    [Theory]
    [InlineData(false, TagTypeEnum.Character, TagTypeEnum.Setting)]
    [InlineData(false, TagTypeEnum.ContentWarning, TagTypeEnum.Character)]
    [InlineData(true, TagTypeEnum.Character, TagTypeEnum.Setting)]
    [InlineData(true, TagTypeEnum.ContentWarning, TagTypeEnum.Character)]
    public async Task SaveStory_ATagGivenAnotherTypeMeanwhile_IsRefusedAsTheCheckRefusesIt(bool edit, TagTypeEnum from, TagTypeEnum to)
    {
        SetActiveUser(_authorId);
        int storyId = edit ? await CreateStoryViaServiceAsync() : 0;
        bool character = from == TagTypeEnum.Character;
        int tagId = character ? _charTagId : _cwTagId;
        CreateStoryDTO dto = character
            ? BuildCreateDto(characters: [new() { CharacterTagId = tagId }])
            : BuildCreateDto(extraFlatTags: [new() { TagId = tagId, TagTypeEnum = from }]);

        using IServiceScope scope = Factory.Services.CreateScope();
        IStoryWriteService writes = scope.ServiceProvider.GetRequiredService<IStoryWriteService>();
        Func<Task> save = edit
            ? () => writes.UpdateStoryAsync(new()
            {
                StoryId = storyId, Title = dto.Title, ShortDescription = dto.ShortDescription, LongDescription = dto.LongDescription,
                Rating = dto.Rating, PostApprovalStatus = dto.PostApprovalStatus,
                StoryTags = dto.StoryTags, StoryCharacters = dto.StoryCharacters
            })
            : () => writes.CreateStoryAsync(dto);

        await WhileUncommittedAsync($"UPDATE tags SET tag_type_id = {(short)to} WHERE tag_id = {tagId}", async () =>
            (await save.Should().ThrowAsync<StoryValidationException>()).Which.Errors.Should().Equal(character
                ? $"Tag(s) {tagId} aren't character tags."
                : $"Tag(s) {tagId} are character tags — add them as characters, not as tags."));

        (await StoryCountAsync()).Should().Be(edit ? 1 : 0);
        (await CountAsync($"""
            SELECT (SELECT COUNT(*) FROM story_characters WHERE character_tag_id = {tagId})::int
                 + (SELECT COUNT(*) FROM story_tags WHERE tag_id = {tagId})::int AS "Value"
            """)).Should().Be(0);
    }

    private async Task<int> StoryCountAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Stories
            .CountAsync(s => s.AuthorId == _authorId);
    }

    // ── Pairing persistence ────────────────────────────────────────────────────

    [Fact]
    public async Task CreateStory_WithPairing_PersistsCharacterPairingAndMembers()
    {
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(
            characters:
            [
                new StoryCharacterDto { CharacterTagId = _charTagId },
                new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId }
            ],
            pairings:
            [
                new StoryCharacterPairingDto
                {
                    PairingType = CharacterPairingType.Romantic,
                    Priority = TagPriority.Primary,
                    MemberIndexes = [0, 1]
                }
            ]);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        StoryCharacterPairing? pairing = await db.Set<StoryCharacterPairing>()
            .Include(p => p.Members)
            .FirstOrDefaultAsync(p => p.StoryId == storyId);

        pairing.Should().NotBeNull();
        pairing!.PairingType.Should().Be(CharacterPairingType.Romantic);
        pairing.Members.Should().HaveCount(2, "both character members must be persisted");
    }

    [Fact]
    public async Task CreateStory_PairingBetweenTwoOcsOfOneSpecies_ResolvesTheRightRows()
    {
        // The whole reason members are index-based: tag ids can't tell Saura from Spiky.
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(
            characters:
            [
                new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = true, CustomName = "Saura" },
                new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = true, CustomName = "Spiky" }
            ],
            pairings:
            [
                new StoryCharacterPairingDto { PairingType = CharacterPairingType.Platonic, MemberIndexes = [0, 1] }
            ]);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        StoryCharacterPairing? pairing = await db.Set<StoryCharacterPairing>()
            .Include(p => p.Members).ThenInclude(m => m.StoryCharacter)
            .FirstOrDefaultAsync(p => p.StoryId == storyId);

        pairing.Should().NotBeNull();
        pairing!.Members.Select(m => m.StoryCharacter.CustomName)
            .Should().BeEquivalentTo(["Saura", "Spiky"], "the pairing links the two distinct same-species rows");
    }

    // ── Round-trip ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetStoryForEditAsync_ReturnsAllStructuredData_AfterCreate()
    {
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(
            characters:
            [
                new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, Priority = TagPriority.Supporting, IsOc = true, CustomName = "Pixel" },
                new StoryCharacterDto { CharacterTagId = _charTagId }
            ],
            extraFlatTags:
            [
                new StoryTagDTO
                {
                    TagId = _settingTagWithCustomNameId, TagTypeEnum = TagTypeEnum.Setting,
                    CustomName = "Custom Region"
                }
            ],
            pairings:
            [
                new StoryCharacterPairingDto
                {
                    PairingType = CharacterPairingType.Platonic,
                    MemberIndexes = [0, 1]
                }
            ]);

        using IServiceScope scope = Factory.Services.CreateScope();
        IStoryReadService readService = scope.ServiceProvider.GetRequiredService<IStoryReadService>();

        StoryUpdateDTO? editDto = await readService.GetStoryForEditAsync(storyId);

        editDto.Should().NotBeNull();
        editDto!.StoryCharacters.Should().HaveCount(2);
        editDto.StoryCharacters.Should().ContainSingle(c => c.CharacterTagId == _charTagAllowCustomNameId && c.IsOc && c.CustomName == "Pixel");
        editDto.StoryTags.Should().ContainSingle(t => t.TagId == _settingTagWithCustomNameId && t.CustomName == "Custom Region");
        editDto.StoryCharacterPairings.Should().HaveCount(1);
        editDto.StoryCharacterPairings[0].PairingType.Should().Be(CharacterPairingType.Platonic);
        // Round-trip contract: member indexes point into the hydrated StoryCharacters list.
        editDto.StoryCharacterPairings[0].MemberIndexes.Should().BeEquivalentTo([0, 1]);
    }

    /// <summary>A pairing's members get their ids before the characters it leaves out, a stored tag that is put first keeps
    /// its row, and a row written again stands last in its table: none of them says where the author put it.</summary>
    [Fact]
    public async Task AStorysTagsCharactersAndPairings_ComeBackInTheOrderTheAuthorPutThem_AfterEachSave()
    {
        SetActiveUser(_authorId);
        int storyId = await SaveAsync(null, ["Bulba", "Nina", "Saura"], [[1, 2], [0, 1]], [_genreTagId, _settingTagWithCustomNameId, _settingTagId]);
        await ShouldComeBackAsync(["Bulba", "Nina", "Saura"], [[1, 2], [0, 1]], [_genreTagId, _settingTagWithCustomNameId, _settingTagId]);

        await SaveAsync(storyId, ["Saura", "Bulba", "Nina"], [[1, 2], [0, 2]], [_settingTagId, _genreTagId, _settingTagWithCustomNameId]);
        await ShouldComeBackAsync(["Saura", "Bulba", "Nina"], [[1, 2], [0, 2]], [_settingTagId, _genreTagId, _settingTagWithCustomNameId]);

        async Task<int> SaveAsync(int? id, string[] names, int[][] pairings, int[] tags)
        {
            CreateStoryDTO dto = BuildCreateDto(
                [.. names.Select(n => new StoryCharacterDto { CharacterTagId = _charTagAllowCustomNameId, IsOc = true, CustomName = n })],
                [.. pairings.Select(p => new StoryCharacterPairingDto { MemberIndexes = [.. p] })],
                flatTagsInsteadOfTheDefaults: [.. tags.Select(t => new StoryTagDTO { TagId = t, TagTypeEnum = t == _genreTagId ? TagTypeEnum.Genre : TagTypeEnum.Setting })]);
            using IServiceScope scope = Factory.Services.CreateScope();
            IStoryWriteService writes = scope.ServiceProvider.GetRequiredService<IStoryWriteService>();
            if (id is not int storyId) return await writes.CreateStoryAsync(dto);
            await writes.UpdateStoryAsync(new StoryUpdateDTO
            {
                StoryId = storyId, Title = dto.Title, ShortDescription = dto.ShortDescription, LongDescription = dto.LongDescription,
                Rating = dto.Rating, PostApprovalStatus = dto.PostApprovalStatus,
                StoryTags = dto.StoryTags, StoryCharacters = dto.StoryCharacters, StoryCharacterPairings = dto.StoryCharacterPairings
            });
            return storyId;
        }

        async Task ShouldComeBackAsync(string[] names, int[][] pairings, int[] tags)
        {
            using IServiceScope scope = Factory.Services.CreateScope();
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlAsync($"""
                UPDATE story_character_pairings SET priority = priority
                    WHERE story_character_pairing_id = (SELECT MIN(story_character_pairing_id) FROM story_character_pairings);
                UPDATE story_character_pairing_members m SET story_character_id = c.story_character_id
                    FROM story_characters c WHERE c.story_character_id = m.story_character_id AND c.custom_name = {names[pairings[0][0]]};
                """);
            IStoryReadService reads = scope.ServiceProvider.GetRequiredService<IStoryReadService>();

            StoryEditDTO edit = (await reads.GetStoryForEditAsync(storyId))!;
            edit.StoryCharacters.Select(c => c.CustomName).Should().Equal(names);
            edit.StoryCharacterPairings.Select(p => p.MemberIndexes).Should().BeEquivalentTo(pairings, o => o.WithStrictOrdering());
            edit.StoryTags.Select(t => t.TagId).Should().Equal(tags);

            StoryDetailsDTO details = (await reads.GetStoryByIdAsync(storyId))!;
            details.Characters.Select(c => c.CustomName).Should().Equal(names);
            details.Pairings.Select(p => p.MemberNames).Should().BeEquivalentTo(
                pairings.Select(p => p.Select(i => names[i])), o => o.WithStrictOrdering());
            details.Tags.Select(t => t.TagId).Should().Equal([.. tags, .. names.Select(_ => _charTagAllowCustomNameId)]);

            (await reads.GetListingsByIdsAsync([storyId])).Single().Tags.Select(t => t.TagId).Should().Equal(tags);
        }
    }

    // ── Discovery character filter ─────────────────────────────────────────────

    [Fact]
    public async Task GetListingsAsync_IncludeByCharacterTagId_MatchesViaStoryCharacters()
    {
        SetActiveUser(_authorId);
        int storyWithChar = await CreateStoryViaServiceAsync(
            characters: [new StoryCharacterDto { CharacterTagId = _charTagId }]);
        int storyWithoutChar = await CreateStoryViaServiceAsync();

        using IServiceScope scope = Factory.Services.CreateScope();
        IStoryReadService readService = scope.ServiceProvider.GetRequiredService<IStoryReadService>();

        var (items, _) = await readService.GetListingsAsync(new StoryFilterDto
        {
            IncludedTagIds = [_charTagId],
            PageSize = 10_000,
            Page = 1
        });

        int[] ids = items.Select(i => i.StoryId).ToArray();
        ids.Should().Contain(storyWithChar, "story with character via StoryCharacters must appear");
        ids.Should().NotContain(storyWithoutChar, "story without that character must not appear");
    }

    [Fact]
    public async Task SanityCheck_CharacterFilter_CharacterIsNotInStoryTags()
    {
        // Confirms the filter test above is meaningful: the character tag lives only in StoryCharacters,
        // not in StoryTags, so without the OR branch in ApplyFilters the filter would miss it.
        SetActiveUser(_authorId);
        int storyId = await CreateStoryViaServiceAsync(
            characters: [new StoryCharacterDto { CharacterTagId = _charTagId }]);

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        bool inFlatTags = await db.Set<StoryTag>()
            .AnyAsync(st => st.StoryId == storyId && st.TagId == _charTagId);

        inFlatTags.Should().BeFalse("character tag must not appear in StoryTags — confirms the filter test exercises the OR branch");
    }

    // ── Seeding / service helpers ──────────────────────────────────────────────

    private async Task<int> CreateStoryViaServiceAsync(
        IReadOnlyList<StoryCharacterDto>? characters = null,
        IReadOnlyList<StoryCharacterPairingDto>? pairings = null,
        IReadOnlyList<StoryTagDTO>? extraFlatTags = null,
        IReadOnlyList<StoryTagDTO>? flatTagsInsteadOfTheDefaults = null)
    {
        CreateStoryDTO dto = BuildCreateDto(characters, pairings, extraFlatTags, flatTagsInsteadOfTheDefaults);

        using IServiceScope scope = Factory.Services.CreateScope();
        IStoryWriteService writeService = scope.ServiceProvider.GetRequiredService<IStoryWriteService>();
        return await writeService.CreateStoryAsync(dto);
    }

    private CreateStoryDTO BuildCreateDto(
        IReadOnlyList<StoryCharacterDto>? characters = null,
        IReadOnlyList<StoryCharacterPairingDto>? pairings = null,
        IReadOnlyList<StoryTagDTO>? extraFlatTags = null,
        IReadOnlyList<StoryTagDTO>? flatTagsInsteadOfTheDefaults = null)
    {
        List<IStoryTag> flatTags = flatTagsInsteadOfTheDefaults is not null
            ? [.. flatTagsInsteadOfTheDefaults]
            :
            [
                new StoryTagDTO { TagId = _settingTagId, TagTypeEnum = TagTypeEnum.Setting, Priority = TagPriority.Primary },
                new StoryTagDTO { TagId = _genreTagId, TagTypeEnum = TagTypeEnum.Genre, Priority = TagPriority.Primary },
                ..( extraFlatTags ?? [])
            ];

        return new CreateStoryDTO
        {
            Title = $"Tagging Test Story {Guid.NewGuid():N}",
            ShortDescription = "Integration test",
            Rating = Rating.T,
            LongDescription = "Integration test long description",
            PostApprovalStatus = StoryStatusEnum.InProgress,
            StoryTags = flatTags,
            StoryCharacters = (characters ?? []).ToList(),
            StoryCharacterPairings = (pairings ?? []).ToList()
        };
    }

    private async Task SeedBaseTagsAsync()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string s = Guid.NewGuid().ToString("N")[..8];
        Tag setting            = new() { TagName = $"Setting-{s}",     TagTypeId = TagTypeEnum.Setting };
        Tag settingCustomName  = new() { TagName = $"SettingDet-{s}",  TagTypeId = TagTypeEnum.Setting, AllowCustomName = true };
        Tag genre              = new() { TagName = $"Genre-{s}",       TagTypeId = TagTypeEnum.Genre };
        Tag character          = new() { TagName = $"Char-{s}",        TagTypeId = TagTypeEnum.Character };
        Tag characterCustomName = new() { TagName = $"CharOC-{s}",     TagTypeId = TagTypeEnum.Character, AllowCustomName = true };
        Tag cw                 = new() { TagName = $"CW-{s}",          TagTypeId = TagTypeEnum.ContentWarning };

        db.Tags.AddRange(setting, settingCustomName, genre, character, characterCustomName, cw);
        await db.SaveChangesAsync();

        _settingTagId               = setting.TagId;
        _settingTagWithCustomNameId = settingCustomName.TagId;
        _genreTagId                 = genre.TagId;
        _charTagId                  = character.TagId;
        _charTagAllowCustomNameId   = characterCustomName.TagId;
        _cwTagId                    = cw.TagId;
    }
}
