using System.Globalization;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// Integration tests for <see cref="ServerTagWriteService"/> (WU27.5). Covers mod-gate,
/// create/update happy paths, duplicate-name validation, parent assignment + hierarchy guard, the
/// type a tag keeps while other rows rest on it, delete (unused succeeds, in-use blocked). Uses Testcontainers Postgres via
/// <see cref="IntegrationTestBase"/>. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class TagWriteServiceTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    // ── Gate: non-mod is rejected ─────────────────────────────────────────────

    [Fact]
    public async Task CreateTagAsync_NonMod_ThrowsUnauthorized()
    {
        int userId = await SeedUserAsync("NonMod");
        SetActiveUser(userId); // IsModerator = false, IsAdmin = false

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();

        Func<Task> act = () => svc.CreateTagAsync(new CreateTagDto
        {
            TagName = "ShouldBeBlocked",
            TagTypeId = TagTypeEnum.Genre
        });

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task UpdateTagAsync_NonMod_ThrowsUnauthorized()
    {
        int userId = await SeedUserAsync("NonMod");
        SetActiveUser(userId);

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();

        Func<Task> act = () => svc.UpdateTagAsync(new UpdateTagDto
        {
            TagId = 999,
            TagName = "X",
            TagTypeId = TagTypeEnum.Genre
        });

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact]
    public async Task DeleteTagAsync_NonMod_ThrowsUnauthorized()
    {
        int userId = await SeedUserAsync("NonMod");
        SetActiveUser(userId);

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();

        await svc.Invoking(s => s.DeleteTagAsync(999))
            .Should().ThrowAsync<UnauthorizedAccessException>();
    }

    // ── Create happy path ─────────────────────────────────────────────────────

    [Fact]
    public async Task CreateTagAsync_ValidDto_ReturnsNewTagId()
    {
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        TagSaveResult result = await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Gengar-{suffix}",
            TagTypeId = TagTypeEnum.Character,
            IsFanon = false
        });
        int tagId = result.TagId;

        tagId.Should().BeGreaterThan(0);
        Tag? saved = await db.Tags.FindAsync(tagId);
        saved.Should().NotBeNull();
        saved!.TagName.Should().Be($"Gengar-{suffix}");
        saved.TagTypeId.Should().Be(TagTypeEnum.Character);
    }

    // ── Duplicate name within type is rejected ────────────────────────────────

    [Theory]
    [InlineData("Eevee", "Eevee")]
    [InlineData("Eevee", " eevee ")] // stored trimmed, so looked for trimmed
    [InlineData("İlek", "İlek")] // a letter .NET leaves as it is where the server has no language set, and Postgres does not
    public async Task CreateTagAsync_DuplicateNameInType_ThrowsValidation(string first, string second)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();

        await svc.CreateTagAsync(new CreateTagDto { TagName = first, TagTypeId = TagTypeEnum.Character });

        // Second create with the same name in the same type must fail.
        Func<Task> act = () => svc.CreateTagAsync(new CreateTagDto { TagName = second, TagTypeId = TagTypeEnum.Character });
        await act.Should().ThrowAsync<TagValidationException>().WithMessage("*already exists*");
    }

    [Fact]
    public async Task CreateTagAsync_SameNameDifferentType_Succeeds()
    {
        // Composite uniqueness: "Paris" as Character AND Setting is allowed.
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Paris-{suffix}", TagTypeId = TagTypeEnum.Character
        });

        // Same name, different type — must succeed.
        Func<Task> act = () => svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Paris-{suffix}", TagTypeId = TagTypeEnum.Setting
        });
        await act.Should().NotThrowAsync();
    }

    // ── Parent assignment ─────────────────────────────────────────────────────

    [Fact]
    public async Task CreateTagAsync_WithValidParent_PersistsParentTagId()
    {
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        int parentId = (await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Parent-{suffix}", TagTypeId = TagTypeEnum.Genre
        })).TagId;

        int childId = (await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Child-{suffix}", TagTypeId = TagTypeEnum.Genre, ParentTagId = parentId
        })).TagId;

        Tag? child = await db.Tags.FindAsync(childId);
        child!.ParentTagId.Should().Be(parentId);
    }

    [Fact]
    public async Task CreateTagAsync_TwoLevelParent_ThrowsValidation()
    {
        // A tag whose chosen parent already has a parent violates one-level-deep rule.
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        int grandparentId = (await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Grandparent-{suffix}", TagTypeId = TagTypeEnum.Genre
        })).TagId;
        int parentId = (await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Parent-{suffix}", TagTypeId = TagTypeEnum.Genre, ParentTagId = grandparentId
        })).TagId;

        Func<Task> act = () => svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Child-{suffix}", TagTypeId = TagTypeEnum.Genre, ParentTagId = parentId
        });
        await act.Should().ThrowAsync<TagValidationException>().WithMessage("*one level deep*");
    }

    // ── Update ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UpdateTagAsync_ValidDto_PersistsChanges()
    {
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        int tagId = (await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Original-{suffix}", TagTypeId = TagTypeEnum.Genre
        })).TagId;

        await svc.UpdateTagAsync(new UpdateTagDto
        {
            TagId = tagId,
            TagName = $"Renamed-{suffix}",
            TagTypeId = TagTypeEnum.Genre,
            IsFanon = true
        });

        Tag? updated = await db.Tags.FindAsync(tagId);
        updated!.TagName.Should().Be($"Renamed-{suffix}");
        updated.IsFanon.Should().BeTrue();
    }

    // ── What rests on a tag's type or on its having no parent ─────────────────

    /// <summary>Seeds a tag and what holds it at its type, and returns the tag's id.</summary>
    private async Task<int> SeedHeldTagAsync(string holder)
    {
        int storyId = await SeedStoryAsync();
        TagTypeEnum type = holder == "flat" ? TagTypeEnum.Genre : TagTypeEnum.Character;
        Tag tag = new() { TagName = "Held", TagTypeId = type }, other = new() { TagName = "Other", TagTypeId = type };
        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.AddRange(tag, other);
        db.Add(holder switch
        {
            "link base" => new FanonLink { NormalizedName = "riley", BaseTag = tag, TargetTag = other, DateLinked = DateTime.UtcNow },
            "link target" => new FanonLink { NormalizedName = "riley", BaseTag = other, TargetTag = tag, DateLinked = DateTime.UtcNow },
            "child" => new Tag { TagName = "Child", TagTypeId = type, ParentTag = tag },
            "character" => new StoryCharacter { StoryId = storyId, CharacterTag = tag },
            _ => (object)new StoryTag { StoryId = storyId, Tag = tag },
        });
        await db.SaveChangesAsync();
        return tag.TagId;
    }

    /// <summary>Runs one write of the service as a moderator, in a scope of its own.</summary>
    private async Task AsModeratorAsync(Func<ITagWriteService, Task> write)
    {
        SetActiveUser(FakeActiveUserContext.Moderator(await SeedUserAsync()));
        using IServiceScope scope = Factory.Services.CreateScope();
        await write(scope.ServiceProvider.GetRequiredService<ITagWriteService>());
    }

    [Theory]
    [InlineData("link base", TagTypeEnum.Setting, "*linked custom name*")]
    [InlineData("link target", TagTypeEnum.Setting, "*linked custom name*")]
    [InlineData("child", TagTypeEnum.Setting, "*child tags*")]
    [InlineData("character", TagTypeEnum.Setting, "*as a character*")]
    [InlineData("flat", TagTypeEnum.Character, "*not a character*")]
    public async Task UpdateTagAsync_TypeThatOtherRowsRestOn_IsRefused(string holder, TagTypeEnum newType, string message)
    {
        int tagId = await SeedHeldTagAsync(holder);

        await AsModeratorAsync(async tags =>
        {
            await tags.Awaiting(t => t.UpdateTagAsync(new() { TagId = tagId, TagName = "Held", TagTypeId = newType }))
                .Should().ThrowAsync<TagValidationException>().WithMessage(message);
            TagTypeEnum kept = holder == "flat" ? TagTypeEnum.Genre : TagTypeEnum.Character;
            await tags.UpdateTagAsync(new() { TagId = tagId, TagName = "Renamed", TagTypeId = kept });
        });

        (await CountAsync($"SELECT COUNT(*)::int AS \"Value\" FROM tags WHERE tag_id = {tagId} AND tag_name = 'Renamed'"))
            .Should().Be(1, "what holds the type holds nothing else");
    }

    [Fact]
    public async Task UpdateTagAsync_TypeChangeBetweenAStorysOtherTags_IsStored()
    {
        int tagId = await SeedHeldTagAsync("flat");

        await AsModeratorAsync(tags => tags.UpdateTagAsync(new() { TagId = tagId, TagName = "Held", TagTypeId = TagTypeEnum.ContentWarning }));

        (await CountAsync($"SELECT tag_type_id::int AS \"Value\" FROM tags WHERE tag_id = {tagId}"))
            .Should().Be((int)TagTypeEnum.ContentWarning);
    }

    [Fact]
    public async Task UpdateTagAsync_ParentForATagWithChildren_IsRefused()
    {
        int tagId = await SeedHeldTagAsync("child");
        int otherId = await CountAsync($"SELECT tag_id AS \"Value\" FROM tags WHERE tag_name = 'Other'");

        await AsModeratorAsync(async tags => await tags
            .Awaiting(t => t.UpdateTagAsync(new() { TagId = tagId, TagName = "Held", TagTypeId = TagTypeEnum.Character, ParentTagId = otherId }))
            .Should().ThrowAsync<TagValidationException>().WithMessage("*has child tags*"));
    }

    /// <summary>A link, a child tag or a story's row stored by another member at that moment is seen by the change of type.</summary>
    [Theory]
    [InlineData("INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id, tag_type_id) VALUES ('riley', {0}, {1}, 0)")]
    [InlineData("INSERT INTO tags (tag_name, tag_type_id, is_fanon, allow_custom_name, parent_tag_id) VALUES ('Child', 0, false, false, {0})")]
    [InlineData("INSERT INTO story_characters (story_id, character_tag_id, priority, is_oc) VALUES ({2}, {0}, 0, false)")]
    [InlineData("INSERT INTO story_tags (story_id, tag_id, priority) VALUES ({2}, {0}, 0)", TagTypeEnum.Genre, TagTypeEnum.Character)]
    public async Task UpdateTagAsync_TypeThatARowStoredMeanwhileRestsOn_IsRefused(
        string insert, TagTypeEnum from = TagTypeEnum.Character, TagTypeEnum to = TagTypeEnum.Setting)
    {
        int storyId = await SeedStoryAsync();
        Tag tag = new() { TagName = "Held", TagTypeId = from }, other = new() { TagName = "Other", TagTypeId = from };
        using (IServiceScope scope = Factory.Services.CreateScope())
        {
            ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(tag, other);
            await db.SaveChangesAsync();
        }

        await AsModeratorAsync(tags => WhileUncommittedAsync(string.Format(insert, tag.TagId, other.TagId, storyId), async () =>
            await tags.Awaiting(t => t.UpdateTagAsync(new() { TagId = tag.TagId, TagName = "Held", TagTypeId = to }))
                .Should().ThrowAsync<TagValidationException>().WithMessage("Cannot change the type of*")));
    }

    [Fact]
    public async Task CreateTagAsync_ParentGivenAnotherTypeMeanwhile_IsRefused()
    {
        await AsModeratorAsync(async tags =>
        {
            int parentId = (await tags.CreateTagAsync(new() { TagName = "Parent", TagTypeId = TagTypeEnum.Character })).TagId;
            await WhileUncommittedAsync($"UPDATE tags SET tag_type_id = {(short)TagTypeEnum.Setting} WHERE tag_id = {parentId}", async () =>
                await tags.Awaiting(t => t.CreateTagAsync(new() { TagName = "Child", TagTypeId = TagTypeEnum.Character, ParentTagId = parentId }))
                    .Should().ThrowAsync<TagValidationException>().WithMessage("*same type*"));
        });
    }

    /// <summary>A link or a story being stored can hold a tag's parent and want the tag next: an edit of the tag that
    /// waited for the parent would deadlock with it.</summary>
    [Fact]
    public async Task UpdateTagAsync_ParentHeldByARowBeingStored_DoesNotWaitForIt()
    {
        int parentId = await SeedHeldTagAsync("child");
        int childId = await CountAsync($"SELECT tag_id AS \"Value\" FROM tags WHERE tag_name = 'Child'");
        await using NpgsqlConnection storing = new(ConnectionString);
        await storing.OpenAsync();
        await using NpgsqlTransaction transaction = await storing.BeginTransactionAsync();
        await using NpgsqlCommand hold = new($"SELECT 1 FROM tags WHERE tag_id = {parentId} FOR KEY SHARE", storing, transaction);
        await hold.ExecuteNonQueryAsync();

        await AsModeratorAsync(tags => tags
            .UpdateTagAsync(new() { TagId = childId, TagName = "Renamed", TagTypeId = TagTypeEnum.Character, ParentTagId = parentId })
            .WaitAsync(TimeSpan.FromSeconds(10)));
    }

    // ── Delete ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DeleteTagAsync_UnusedTag_Succeeds()
    {
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        int tagId = (await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"Unused-{suffix}", TagTypeId = TagTypeEnum.Genre
        })).TagId;

        await svc.DeleteTagAsync(tagId);

        (await db.Tags.FindAsync(tagId)).Should().BeNull();
    }

    [Fact]
    public async Task DeleteTagAsync_TagInUseByStory_ThrowsValidation()
    {
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        string suffix = Guid.NewGuid().ToString("N")[..8];

        // Seed the tag and a story with a StoryTag referencing it.
        using IServiceScope setupScope = Factory.Services.CreateScope();
        ApplicationDbContext db = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        Tag tag = new() { TagName = $"InUse-{suffix}", TagTypeId = TagTypeEnum.Genre };
        db.Tags.Add(tag);
        await db.SaveChangesAsync();

        int storyId = await SeedStoryAsync();
        using IServiceScope storyScope = Factory.Services.CreateScope();
        ApplicationDbContext storyDb = storyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        storyDb.StoryTags.Add(new StoryTag
        {
            StoryId = storyId,
            TagId = tag.TagId,
            Priority = TagPriority.Primary
        });
        await storyDb.SaveChangesAsync();

        // Now try to delete.
        using IServiceScope deleteScope = Factory.Services.CreateScope();
        ITagWriteService svc = deleteScope.ServiceProvider.GetRequiredService<ITagWriteService>();

        Func<Task> act = () => svc.DeleteTagAsync(tag.TagId);
        await act.Should().ThrowAsync<TagValidationException>().WithMessage("*referenced*");
    }

    [Fact]
    public async Task DeleteTagAsync_TagWithChildren_ThrowsValidation()
    {
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();

        string suffix = Guid.NewGuid().ToString("N")[..8];
        int parentId = (await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"ParentToDelete-{suffix}", TagTypeId = TagTypeEnum.Genre
        })).TagId;
        await svc.CreateTagAsync(new CreateTagDto
        {
            TagName = $"ChildTag-{suffix}", TagTypeId = TagTypeEnum.Genre, ParentTagId = parentId
        });

        Func<Task> act = () => svc.DeleteTagAsync(parentId);
        await act.Should().ThrowAsync<TagValidationException>().WithMessage("*child tag*");
    }

    /// <summary>What the delete names as using the tag, keyed by the foreign key that would otherwise refuse it
    /// with a 500 or, for a child tag, clear the child's parent. Story characters and then fanon links
    /// were each left out of its check.</summary>
    private static readonly Dictionary<string, (string Insert, string Use, TagTypeEnum Type)> TagUses = new()
    {
        ["story_characters.character_tag_id"] = (
            "INSERT INTO story_characters (story_id, character_tag_id, priority, is_oc) VALUES ({1}, {0}, 0, false)",
            "1 story character", TagTypeEnum.Character),
        ["story_tags.tag_id"] = (
            "INSERT INTO story_tags (story_id, tag_id, priority) VALUES ({1}, {0}, 0)", "1 story", TagTypeEnum.Genre),
        ["tags.parent_tag_id"] = (
            "INSERT INTO tags (tag_name, tag_type_id, is_fanon, allow_custom_name, parent_tag_id) VALUES ('Child', 0, false, false, {0})",
            "1 child tag", TagTypeEnum.Character),
        ["saved_tag_selection_entries.tag_id"] = ("""
            WITH mine AS (INSERT INTO saved_tag_selections (user_id, nickname, is_public)
                          SELECT MIN(id), 'Mine', false FROM "AspNetUsers" RETURNING saved_tag_selection_id)
            INSERT INTO saved_tag_selection_entries (saved_tag_selection_id, tag_id, is_excluded)
            SELECT saved_tag_selection_id, {0}, false FROM mine
            """, "1 saved selection", TagTypeEnum.Character),
        ["fanon_links.base_tag_id+tag_type_id"] = ("""
            WITH other AS (INSERT INTO tags (tag_name, tag_type_id, is_fanon, allow_custom_name) VALUES ('Other', 0, false, false) RETURNING tag_id)
            INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id, tag_type_id) SELECT 'riley', {0}, tag_id, 0 FROM other
            """, "1 linked custom name", TagTypeEnum.Character),
        ["fanon_links.target_tag_id+tag_type_id"] = ("""
            WITH other AS (INSERT INTO tags (tag_name, tag_type_id, is_fanon, allow_custom_name) VALUES ('Other', 0, false, false) RETURNING tag_id)
            INSERT INTO fanon_links (normalized_name, base_tag_id, target_tag_id, tag_type_id) SELECT 'riley', tag_id, {0}, 0 FROM other
            """, "1 linked custom name", TagTypeEnum.Character),
    };

    public static TheoryData<string> TagUseNames => new(TagUses.Keys);

    [Fact]
    public void DeleteTagAsync_EveryForeignKeyThatKeepsATag_IsATagUse()
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        IEnumerable<string> keys = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Model.GetRelationalModel().Tables
            .SelectMany(t => t.ForeignKeyConstraints)
            .Where(fk => fk.PrincipalTable.Name == "tags" && fk.OnDeleteAction != ReferentialAction.Cascade)
            .Select(fk => $"{fk.Table.Name}.{string.Join('+', fk.Columns.Select(c => c.Name))}");

        TagUses.Keys.Should().BeEquivalentTo(keys);
    }

    /// <summary>A use of the tag that another member stores at that moment is counted by the delete.</summary>
    [Theory]
    [MemberData(nameof(TagUseNames))]
    public async Task DeleteTagAsync_TagThatARowStoredMeanwhileUses_IsRefused(string name)
    {
        (string insert, string use, TagTypeEnum type) = TagUses[name];
        int storyId = await SeedStoryAsync();
        await AsModeratorAsync(async tags =>
        {
            int tagId = (await tags.CreateTagAsync(new() { TagName = "Used", TagTypeId = type })).TagId;
            await WhileUncommittedAsync(string.Format(insert, tagId, storyId), async () =>
                await tags.Awaiting(t => t.DeleteTagAsync(tagId))
                    .Should().ThrowAsync<TagValidationException>().WithMessage($"*referenced by {use}."));
        });
    }

    [Fact]
    public async Task DeleteTagAsync_TagDeletedMeanwhile_ThrowsKeyNotFound() =>
        await AsModeratorAsync(async tags =>
        {
            int tagId = (await tags.CreateTagAsync(new() { TagName = "Unused", TagTypeId = TagTypeEnum.Genre })).TagId;
            await WhileUncommittedAsync($"DELETE FROM tags WHERE tag_id = {tagId}", async () =>
                await tags.Awaiting(t => t.DeleteTagAsync(tagId)).Should().ThrowAsync<KeyNotFoundException>());
        });

    [Fact]
    public async Task DeleteTagAsync_TagNotFound_ThrowsKeyNotFound()
    {
        int modId = await SeedUserAsync("Mod");
        SetActiveUser(FakeActiveUserContext.Moderator(modId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ITagWriteService svc = scope.ServiceProvider.GetRequiredService<ITagWriteService>();

        await svc.Invoking(s => s.DeleteTagAsync(int.MaxValue))
            .Should().ThrowAsync<KeyNotFoundException>();
    }
}
