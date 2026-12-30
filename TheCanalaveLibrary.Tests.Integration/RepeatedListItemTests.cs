using System.Collections;
using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A write sent one item of a list twice refuses it by name or takes it, and never lets two rows of its save meet on
/// one key: the database answers that with a 500, and EF with the exception that reads as a 401. That was fixed one
/// list at a time (a pairing's members, a story's characters, a saved selection's tags) while a story's other tags
/// still held the mistake, so every list of every write is in <see cref="Writes"/>, and a new list, or a new write of
/// one already here, fails the inventory until it is placed. Tier: Integration.
/// </summary>
[Collection("Postgres")]
public class RepeatedListItemTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    private int _userId, _storyId, _settingTagId, _genreTagId, _characterTagId, _otherCharacterTagId;

    /// <summary>Keyed by the write and the path to its list, with the refusal of a repeated item, or null where it is
    /// taken.</summary>
    private static readonly Dictionary<string, (string? Refusal, Func<RepeatedListItemTests, IServiceProvider, Task> Write)> Writes = new()
    {
        ["IStoryWriteService.CreateStoryAsync.dto.StoryTags"] = ("listed more than once", (t, s) => t.CreateStoryAsync(s, d => d.StoryTags.Add(d.StoryTags[0]))),
        ["IStoryWriteService.UpdateStoryAsync.dto.StoryTags"] = ("listed more than once", (t, s) => t.UpdateStoryAsync(s, d => d.StoryTags.Add(d.StoryTags[0]))),
        ["IStoryWriteService.CreateStoryAsync.dto.StoryCharacters"] = ("need distinct custom names", (t, s) => t.CreateStoryAsync(s, d => d.StoryCharacters.Add(d.StoryCharacters[0]))),
        ["IStoryWriteService.UpdateStoryAsync.dto.StoryCharacters"] = ("need distinct custom names", (t, s) => t.UpdateStoryAsync(s, d => d.StoryCharacters.Add(d.StoryCharacters[0]))),
        ["IStoryWriteService.CreateStoryAsync.dto.StoryCharacterPairings"] = (null, (t, s) => t.CreateStoryAsync(s, d => d.StoryCharacterPairings = [Pair(0, 1), Pair(0, 1)])),
        ["IStoryWriteService.UpdateStoryAsync.dto.StoryCharacterPairings"] = (null, (t, s) => t.UpdateStoryAsync(s, d => d.StoryCharacterPairings = [Pair(0, 1), Pair(0, 1)])),
        ["IStoryWriteService.CreateStoryAsync.dto.StoryCharacterPairings.MemberIndexes"] = ("the same character twice", (t, s) => t.CreateStoryAsync(s, d => d.StoryCharacterPairings = [Pair(0, 0, 1)])),
        ["IStoryWriteService.UpdateStoryAsync.dto.StoryCharacterPairings.MemberIndexes"] = ("the same character twice", (t, s) => t.UpdateStoryAsync(s, d => d.StoryCharacterPairings = [Pair(0, 0, 1)])),
        ["IStoryWriteService.CreateStoryAsync.dto.ExternalLinks"] = (null, (t, s) => t.CreateStoryAsync(s, d => d.ExternalLinks = [Link, Link])),
        ["IStoryWriteService.UpdateStoryAsync.dto.ExternalLinks"] = (null, (t, s) => t.UpdateStoryAsync(s, d => d.ExternalLinks = [Link, Link])),
        ["IStoryArcWriteService.CreateArcAsync.dto.ChapterIds"] = ("renumbered", async (t, s) =>
        {
            int chapterId = await t.SeedChapterAsync(t._storyId);
            await Get<IStoryArcWriteService>(s).CreateArcAsync(new(t._storyId, "Arc", 1, 1, [chapterId, chapterId]));
        }),
        ["IStoryArcWriteService.UpdateArcAsync.dto.ChapterIds"] = ("renumbered", async (t, s) =>
        {
            int chapterId = await t.SeedChapterAsync(t._storyId);
            int arcId = await Get<IStoryArcWriteService>(s).CreateArcAsync(new(t._storyId, "Arc", 1, 1, [chapterId]));
            await Get<IStoryArcWriteService>(s).UpdateArcAsync(new(arcId, "Arc", 1, 1, [chapterId, chapterId]));
        }),
        ["IChapterWriteService.CreateImportedChaptersAsync.dto.Drafts"] = (null, (t, s) => t.ImportAsync(s, Draft(), Draft())),
        ["IChapterWriteService.CreateImportedChaptersAsync.dto.Drafts.Warnings"] = (null, (t, s) => t.ImportAsync(s, Draft(Warning, Warning))),
        ["IPollWriteService.CreateSitePollAsync.dto.Options"] = ("unique within the poll", (_, s) =>
            Get<IPollWriteService>(s).CreateSitePollAsync(Poll(new(null, "Yes"), new(null, "Yes")))),
        ["IPollWriteService.CreateBlogPostPollAsync.dto.Options"] = ("unique within the poll", async (t, s) =>
            await Get<IPollWriteService>(s).CreateBlogPostPollAsync(
                await t.SeedProfileBlogPostAsync(t._userId), Poll(new(null, "Yes"), new(null, "Yes")))),
        ["IPollWriteService.UpdatePollAsync.dto.Options"] = ("unique within the poll", async (_, s) =>
        {
            (int pollId, int option) = await CreatePollAsync(s);
            await Get<IPollWriteService>(s).UpdatePollAsync(pollId, Poll(new(option, "Yes"), new(option, "Yes")));
        }),
        ["IPollWriteService.VoteAsync.optionIds"] = (null, async (_, s) =>
        {
            (int pollId, int option) = await CreatePollAsync(s);
            await Get<IPollWriteService>(s).VoteAsync(pollId, [option, option], voteAnonymously: false, PollAnonymityMode.Anonymous);
        }),
        ["ISavedTagSelectionWriteService.CreateAsync.input.IncludedTagIds"] = (null, (t, s) => t.CreateSelectionAsync(s, [t._genreTagId, t._genreTagId], [])),
        ["ISavedTagSelectionWriteService.CreateAsync.input.ExcludedTagIds"] = (null, (t, s) => t.CreateSelectionAsync(s, [], [t._genreTagId, t._genreTagId])),
        ["ISavedTagSelectionWriteService.UpdateAsync.update.IncludedTagIds"] = (null, async (t, s) => await Get<ISavedTagSelectionWriteService>(s).UpdateAsync(
            await t.CreateSelectionAsync(s, [t._genreTagId], []), new(IncludedTagIds: [t._settingTagId, t._settingTagId]))),
        ["ISavedTagSelectionWriteService.UpdateAsync.update.ExcludedTagIds"] = (null, async (t, s) => await Get<ISavedTagSelectionWriteService>(s).UpdateAsync(
            await t.CreateSelectionAsync(s, [t._genreTagId], []), new(ExcludedTagIds: [t._settingTagId, t._settingTagId]))),
        ["IBadgeWriteService.SetDisplayOrderAsync.display.OrderedVisibleKeys"] = (null, (t, s) =>
            t.SetBadgeDisplayAsync(s, new([SiteBadges.BetaReader, SiteBadges.BetaReader], []))),
        ["IBadgeWriteService.SetDisplayOrderAsync.display.HiddenKeys"] = (null, (t, s) =>
            t.SetBadgeDisplayAsync(s, new([], [SiteBadges.BetaReader, SiteBadges.BetaReader]))),
        ["IChapterReadMarkWriteService.SetAllChaptersReadAsync.listedChapterIds"] = (null, async (t, s) =>
        {
            int chapterId = await t.SeedChapterAsync(t._storyId);
            await Get<IChapterReadMarkWriteService>(s).SetAllChaptersReadAsync(t._storyId, [chapterId, chapterId], isRead: true);
        }),
    };

    public static TheoryData<string> Lists => new(Writes.Keys);

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _userId = await SeedUserAsync("author");
        _storyId = await SeedStoryAsync(_userId);
        SetActiveUser(FakeActiveUserContext.Moderator(_userId));

        using IServiceScope scope = Factory.Services.CreateScope();
        ApplicationDbContext db = Get<ApplicationDbContext>(scope.ServiceProvider);
        Tag[] tags =
        [
            new() { TagName = "Setting", TagTypeId = TagTypeEnum.Setting }, new() { TagName = "Genre", TagTypeId = TagTypeEnum.Genre },
            new() { TagName = "Riley", TagTypeId = TagTypeEnum.Character }, new() { TagName = "Cynthia", TagTypeId = TagTypeEnum.Character },
        ];
        db.Tags.AddRange(tags);
        await db.SaveChangesAsync();
        (_settingTagId, _genreTagId, _characterTagId, _otherCharacterTagId) = (tags[0].TagId, tags[1].TagId, tags[2].TagId, tags[3].TagId);
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task AnItemSentTwice_IsRefusedByName_OrTaken(string list)
    {
        (string? refusal, Func<RepeatedListItemTests, IServiceProvider, Task> write) = Writes[list];
        using IServiceScope scope = Factory.Services.CreateScope();

        Func<Task> act = () => write(this, scope.ServiceProvider);

        if (refusal is null)
            await act.Should().NotThrowAsync();
        else
            (await act.Should().ThrowAsync<CanalaveValidationException>()).Which.Errors.Should().ContainSingle(e => e.Contains(refusal));
    }

    [Fact]
    public void EveryListAWriteTakes_IsInTheTable()
    {
        HashSet<string> lists = [];
        foreach (ParameterInfo parameter in typeof(IStoryWriteService).Assembly.GetTypes()
                     .Where(t => t.IsInterface && t.Name.EndsWith("Service") && !t.Name.EndsWith("ReadService")
                         && t != typeof(IContentImportService)) // it parses a file and stores nothing
                     .SelectMany(t => t.GetMethods()).SelectMany(m => m.GetParameters()))
            Collect(parameter.ParameterType, $"{parameter.Member.DeclaringType!.Name}.{parameter.Member.Name}.{parameter.Name}");

        lists.Should().BeEquivalentTo(Writes.Keys);

        void Collect(Type type, string name)
        {
            if (type.IsAssignableTo(typeof(IDictionary))) type = type.GetGenericArguments()[1]; // holds a key once
            if (type != typeof(string) && type.IsAssignableTo(typeof(IEnumerable)))
            {
                lists.Add(name);
                type = type.IsArray ? type.GetElementType()! : type.GetGenericArguments()[0];
            }
            if (type.Assembly != typeof(IStoryWriteService).Assembly || type.IsEnum) return;
            foreach (PropertyInfo property in type.GetProperties())
                Collect(property.PropertyType, $"{name}.{property.Name}");
        }
    }

    private static T Get<T>(IServiceProvider services) where T : notnull => services.GetRequiredService<T>();

    private static PollEditDto Poll(params PollOptionEditDto[] options) => new() { PollName = "Poll", Options = [.. options] };

    private static async Task<(int PollId, int OptionId)> CreatePollAsync(IServiceProvider services)
    {
        IPollWriteService polls = Get<IPollWriteService>(services);
        int pollId = await polls.CreateSitePollAsync(Poll(new(null, "Yes"), new(null, "No")));
        return (pollId, (await polls.GetPollAsync(pollId))!.Options[0].PollOptionId);
    }

    private static StoryExternalLinkEditDto Link => new() { ExternalPlatformId = 1, Url = "https://archiveofourown.org/" };

    private static StoryCharacterPairingDto Pair(params int[] members) =>
        new() { PairingType = CharacterPairingType.Romantic, MemberIndexes = [.. members] };

    private static ImportWarning Warning => new(ImportWarningKind.ImagesDropped, "Images were dropped.");

    private static ImportedChapterDraft Draft(params ImportWarning[] warnings) => new("Chapter", "<p>text</p>", 1, warnings);

    private Task<int> ImportAsync(IServiceProvider services, params ImportedChapterDraft[] drafts) =>
        Get<IChapterWriteService>(services).CreateImportedChaptersAsync(new(_storyId, drafts));

    private async Task SetBadgeDisplayAsync(IServiceProvider services, BadgeDisplayDto display)
    {
        IBadgeWriteService badges = Get<IBadgeWriteService>(services);
        await badges.AwardAsync(_userId, SiteBadges.BetaReader, 1);
        await badges.SetDisplayOrderAsync(display);
    }

    private Task<int> CreateSelectionAsync(IServiceProvider services, int[] included, int[] excluded) =>
        Get<ISavedTagSelectionWriteService>(services).CreateAsync(new("Selection", null, false, included, excluded));

    private Task CreateStoryAsync(IServiceProvider services, Action<CreateStoryDTO> change) =>
        Get<IStoryWriteService>(services).CreateStoryAsync(Filled(new CreateStoryDTO(), change));

    private Task UpdateStoryAsync(IServiceProvider services, Action<StoryUpdateDTO> change) =>
        Get<IStoryWriteService>(services).UpdateStoryAsync(Filled(new StoryUpdateDTO { StoryId = _storyId }, change));

    private T Filled<T>(T dto, Action<T> change) where T : IEditableStoryProperties
    {
        (dto.Title, dto.ShortDescription, dto.LongDescription) = ("Title", "short", "<p>long</p>");
        dto.StoryTags =
        [
            new StoryTagDTO { TagId = _settingTagId, TagTypeEnum = TagTypeEnum.Setting },
            new StoryTagDTO { TagId = _genreTagId, TagTypeEnum = TagTypeEnum.Genre },
        ];
        dto.StoryCharacters = [new() { CharacterTagId = _characterTagId }, new() { CharacterTagId = _otherCharacterTagId }];
        change(dto);
        return dto;
    }
}
