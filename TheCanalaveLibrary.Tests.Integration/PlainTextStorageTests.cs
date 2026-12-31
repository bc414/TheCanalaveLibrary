using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.Server;

namespace TheCanalaveLibrary.Tests.Integration;

/// <summary>
/// A plain text is stored without the null character, which Postgres refuses (a 500), and without the marks that
/// force a direction, which turn around the sentence that quotes it; one that then repeats another, or that is of
/// nothing but invisible characters, is refused, and an optional one its service knows for blank is none.
/// <see cref="TextColumnLengthTests"/> sends such texts to the bounded columns a tracked save writes; these are what it
/// cannot see: a write that goes around that save, a text inside a JSON column, rich text, a search, a comparison with
/// what is stored, and what the refusals say.
/// Tier: Integration, since Postgres is what refuses the character and holds the unique names.
/// </summary>
[Collection("Postgres")]
public class PlainTextStorageTests(PostgresFixture postgres) : IntegrationTestBase(postgres)
{
    /// <summary>"Typed" with an isolate around it and its spaces, as a copied name can come, an override and a null
    /// character.</summary>
    private const string Typed = "\u2068 Ty\0ped \u202E\u2069";
    private const string Kept = "Typed";

    private int _userId; // the author and a moderator

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _userId = await SeedUserAsync("author");
        SetActiveUser(FakeActiveUserContext.Moderator(_userId));
    }

    [Fact]
    public async Task AGroupAndASeries_AreMadeOverHttp_WithoutThem()
    {
        using HttpClient client = Factory.CreateClient();

        (await client.PostAsJsonAsync("/api/groups", new CreateGroupDto { GroupName = Typed, Description = Typed }))
            .IsSuccessStatusCode.Should().BeTrue();
        (await client.PostAsJsonAsync("/api/series", new CreateSeriesDto { Name = Typed, Description = Typed }))
            .IsSuccessStatusCode.Should().BeTrue();

        (await ReadAsync(db => db.Groups.Select(g => g.GroupName + "|" + g.Description))).Should().Be($"{Kept}|{Kept}");
        (await ReadAsync(db => db.Series.Select(s => s.Name + "|" + s.Description))).Should().Be($"{Kept}|{Kept}");
    }

    [Theory]
    [InlineData("/api/stories/search-by-title?term=a%00b")]
    [InlineData("/api/user-profiles/search?term=a%00b")]
    [InlineData("/api/tags/chips/search?type=Genre&term=a%00b")]
    public async Task ASearchForOne_IsAnswered(string url)
    {
        using HttpClient client = Factory.CreateClient();
        (await client.GetAsync(url)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Writes that go around the context's save ─────────────────────────────────

    [Fact]
    public async Task ABlogPostsEdit_StoresItsTitleWithoutThem()
    {
        int postId = await SeedProfileBlogPostAsync(_userId);
        await CallAsync<IBlogPostWriteService>(s =>
            s.UpdateBlogPostAsync(new() { BlogPostId = postId, Title = Typed, Content = "<p>text</p>" }));
        (await ReadAsync(db => db.BlogPosts.Select(p => p.Title))).Should().Be(Kept);
    }

    [Fact]
    public async Task ASiteAnnouncementsEdit_StoresItsTitleWithoutThem()
    {
        int postId = await SeedSiteBlogPostAsync(_userId);
        await CallAsync<IBlogPostWriteService>(s =>
            s.UpdateSiteBlogPostAsync(new() { BlogPostId = postId, Title = Typed, Content = "<p>text</p>" }));
        (await ReadAsync(db => db.BlogPosts.Select(p => p.Title))).Should().Be(Kept);
    }

    [Fact]
    public async Task ATagsEdit_StoresItsTextsWithoutThem()
    {
        int tagId = await SeedTagAsync("Before");
        await CallAsync<ITagWriteService>(s => s.UpdateTagAsync(new()
        {
            TagId = tagId, TagName = Typed, TagTypeId = TagTypeEnum.Genre, Description = Typed, SpriteIdentifier = Typed,
        }));
        (await ReadAsync(db => db.Tags.Select(t => t.TagName + "|" + t.Description + "|" + t.SpriteIdentifier)))
            .Should().Be($"{Kept}|{Kept}|{Kept}");
    }

    [Fact]
    public async Task ARemoval_StoresItsReasonWithoutThem_OnEveryReportItCloses()
    {
        int storyId = await SeedStoryAsync(await SeedUserAsync("reported"));
        long primary = await SeedReportAsync(ReportedEntityType.Story, storyId, await SeedUserAsync("reporter"));
        long sibling = await SeedReportAsync(ReportedEntityType.Story, storyId, await SeedUserAsync("another"));

        await CallAsync<IModerationWriteService>(s => s.ResolveWithRemovalAsync(primary, Typed));

        (await ReadAsync(db => db.Stories.Select(s => s.TakedownReason))).Should().Be(Kept);
        (await ReadAsync(db => db.Reports.Where(r => r.ReportId == primary).Select(r => r.ActionTaken))).Should().Be(Kept);
        (await ReadAsync(db => db.Reports.Where(r => r.ReportId == sibling).Select(r => r.ActionTaken)))
            .Should().Be($"Closed with report #{primary}: {Kept}");
    }

    [Fact]
    public async Task ARejectedStory_StoresItsReasonWithoutThem()
    {
        int storyId = await SeedStoryAsync(_userId, status: StoryStatusEnum.PendingApproval);
        await CallAsync<IModerationWriteService>(s => s.RejectStoryAsync(storyId, Typed));
        (await ReadAsync(db => db.Stories.Select(s => s.TakedownReason))).Should().Be(Kept);
    }

    [Fact]
    public async Task ARejectedVerification_StoresItsReasonWithoutThem_OnEitherTier()
    {
        UserExternalIdentity account = new()
        {
            UserId = _userId, ExternalPlatformId = 1, ProfileUrl = "https://a.test/", Handle = "handle",
            VerificationStatus = VerificationStatusEnum.Unverified, DateRequested = DateTime.UtcNow,
        };
        StoryExternalLink link = new()
        {
            StoryId = await SeedStoryAsync(_userId), ExternalPlatformId = 1, Url = "https://a.test/1",
            VerificationStatus = VerificationStatusEnum.Unverified, DateVerificationRequested = DateTime.UtcNow,
        };
        await CallAsync<ApplicationDbContext>(db =>
        {
            db.AddRange(account, link);
            return db.SaveChangesAsync();
        });

        await CallAsync<IExternalVerificationWriteService>(s =>
            s.RejectAccountVerificationAsync(account.UserExternalIdentityId, new(account.ProfileUrl, account.Handle), Typed));
        await CallAsync<IExternalVerificationWriteService>(s => s.RejectLinkVerificationAsync(link.StoryExternalLinkId, Typed));

        (await ReadAsync(db => db.UserExternalIdentities.Select(i => i.RejectionReason))).Should().Be(Kept);
        (await ReadAsync(db => db.StoryExternalLinks.Select(l => l.RejectionReason))).Should().Be(Kept);
    }

    [Fact]
    public async Task AnOutsideAccountsAddressAndHandle_AreCheckedAndStoredWithoutThem()
    {
        string longest = new('a', ExternalVerificationConstants.MaxHandleLength);
        await CallAsync<IExternalVerificationWriteService>(s => s.SubmitAccountForVerificationAsync(
            new(1, "\u202Ahttps://archiveofourown.org/\u202C", $"\u2068 {longest} \u2069", null)));
        (await ReadAsync(db => db.UserExternalIdentities.Select(i => i.ProfileUrl + "|" + i.Handle)))
            .Should().Be($"https://archiveofourown.org/|{longest}");
    }

    [Fact]
    public async Task AReadersFontName_IsStoredWithoutThem()
    {
        await CallAsync<IUserSettingsService>(s => s.UpdateReaderSettingsAsync(
            new(Typed, 16, 1.5f, 800, false, 20, DefaultSortOrder.DatePublished)));
        (await ReadAsync(db => db.Users.Where(u => u.Id == _userId).Select(u => u.ReaderSettings.FontName))).Should().Be(Kept);
    }

    [Fact]
    public async Task APasskeysNameAndTransports_AreStoredWithoutThem()
    {
        await SeedPasskeyAsync(Typed, ["usb\0"]);
        await CallAsync<ApplicationDbContext>(async db =>
        {
            IdentityPasskeyData stored = (await db.UserPasskeys.SingleAsync()).Data;
            stored.Name.Should().Be(Kept);
            stored.Transports.Should().Equal("usb");
        });
    }

    /// <summary>The page shows no refusal of the save, so its form refuses such a name itself.</summary>
    [Theory]
    [InlineData("\u202E", HttpStatusCode.OK, "Before")]
    [InlineData("\u200B", HttpStatusCode.OK, "Before")]
    [InlineData("\u2068 My \u202Ekey \u2069", HttpStatusCode.Redirect, "My key")]
    public async Task APasskeysNewName_IsStoredWithoutThem_AndRefusedByItsForm_WhenItHoldsNothingElse(
        string sent, HttpStatusCode answer, string stored)
    {
        const string page = "/Account/Manage/RenamePasskey/AQID"; // the seeded passkey's id
        await SeedPasskeyAsync("Before");
        IPAddress address = new(Guid.NewGuid().ToByteArray()); // its own, for the edge limit on account posts
        using HttpClient client = new(new CookieContainerHandler
        {
            InnerHandler = Factory.Server.CreateHandler(http => http.Connection.RemoteIpAddress = address),
        }) { BaseAddress = new("https://localhost") };
        string form = await client.GetStringAsync(page);

        using HttpResponseMessage response = await client.PostAsync(page, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["_handler"] = "rename-passkey",
            ["__RequestVerificationToken"] =
                Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value,
            ["Input.Name"] = sent,
        }));

        response.StatusCode.Should().Be(answer);
        if (answer == HttpStatusCode.OK)
            (await response.Content.ReadAsStringAsync()).Should().Contain("The Name field is required.");
        (await ReadAsync(db => db.UserPasskeys.Select(p => p.Data.Name))).Should().Be(stored);
    }

    private Task SeedPasskeyAsync(string name, string[]? transports = null) => CallAsync<UserManager<User>>(async users =>
    {
        User user = (await users.FindByIdAsync(_userId.ToString()))!;
        await users.AddOrUpdatePasskeyAsync(user,
            new UserPasskeyInfo([1, 2, 3], [1], DateTimeOffset.UtcNow, 0, transports, true, false, false, [2], [3]) { Name = name });
    });

    // ── Rich text ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RichText_KeepsItsDirectionMarks_AndLosesTheNullCharacter()
    {
        const string rich = "<p>\u2067\u05D0\u05D1\u2069 and \u202Bx\u202C</p>";
        string sent = rich.Replace("and", "a\0nd");
        int storyId = await SeedStoryAsync(_userId);
        int vouchedId = await SeedUserAsync("vouched");

        await CallAsync<IBlogPostWriteService>(s => s.CreateProfileBlogPostAsync(new() { Title = "Title", Content = sent }));
        await CallAsync<IChapterWriteService>(s => s.CreateChapterAsync(new()
        {
            StoryId = storyId, ChapterText = sent, TopAuthorsNote = sent, BottomAuthorsNote = sent,
        }));
        await CallAsync<IUserSettingsService>(s => s.UpdateProfileAsync(new(null, sent)));
        await CallAsync<IFollowingWriteService>(s => s.VouchAsync(vouchedId, sent));

        (await ReadAsync(db => db.BlogPosts.Select(p => p.Content))).Should().Be(rich);
        (await ReadAsync(db => db.ChapterContents.Select(c => c.ChapterText + c.TopAuthorsNote + c.BottomAuthorsNote)))
            .Should().Be(rich + rich + rich);
        (await ReadAsync(db => db.UserProfiles.Where(p => p.UserId == _userId).Select(p => p.Text))).Should().Be(rich);
        (await ReadAsync(db => db.Vouches.Select(v => v.VouchText))).Should().Be(rich);
    }

    // ── What a save derives from or compares: a story's title and links, a poll's texts ──

    [Fact]
    public async Task AStorysSlug_IsMadeFromItsTitleAsItIsStored()
    {
        CreateStoryDTO dto = new()
        {
            Title = "\u2068My \0Ti\u202Etle\u2069", ShortDescription = "short", LongDescription = "<p>long</p>",
            StoryTags = await SeedStoryTagsAsync(),
        };
        await CallAsync<IStoryWriteService>(s => s.CreateStoryAsync(dto));
        (await ReadAsync(db => db.StoryDetails.Select(d => d.Slug))).Should().Be("my-title");
    }

    [Fact]
    public async Task AStorysLink_KeepsItsVerification_WhenItsAddressIsSentAgainWithAMark()
    {
        StoryExternalLink link = new()
        {
            StoryId = await SeedStoryAsync(_userId), ExternalPlatformId = 1, Url = "https://archiveofourown.org/works/1",
            VerificationStatus = VerificationStatusEnum.Verified,
        };
        await CallAsync<ApplicationDbContext>(db =>
        {
            db.Add(link);
            return db.SaveChangesAsync();
        });
        StoryUpdateDTO dto = new()
        {
            StoryId = link.StoryId, Title = "Title", ShortDescription = "short", LongDescription = "<p>long</p>",
            StoryTags = await SeedStoryTagsAsync(),
            ExternalLinks =
            [
                new() { ExternalPlatformId = 1, Url = $"\u202A{link.Url}\u202C" },
                new() { ExternalPlatformId = 1, Url = link.Url },
            ],
        };

        await CallAsync<IStoryWriteService>(s => s.UpdateStoryAsync(dto));

        (await ReadAsync(db => db.StoryExternalLinks.Select(l => l.StoryExternalLinkId + "|" + l.Url + "|" + l.VerificationStatus)))
            .Should().Be($"{link.StoryExternalLinkId}|{link.Url}|{(short)VerificationStatusEnum.Verified}");
    }

    /// <summary>An edit of a poll with votes tells every voter, so one that stores what was there is none.</summary>
    [Fact]
    public async Task APollsTexts_SentAgainWithMarks_AreNoEdit()
    {
        (int pollId, int first, int second) = (0, 0, 0);
        await CallAsync<IPollWriteService>(async s =>
        {
            pollId = await s.CreateSitePollAsync(new()
            {
                PollName = Kept, Description = Kept, Options = [new(null, Kept), new(null, "Other")],
            });
            PollOptionResultDto[] options = (await s.GetPollAsync(pollId))!.Options;
            (first, second) = (options[0].PollOptionId, options[1].PollOptionId);
            await s.VoteAsync(pollId, [first], voteAnonymously: false, PollAnonymityMode.Anonymous);
        });

        await CallAsync<IPollWriteService>(s => s.UpdatePollAsync(pollId, new()
        {
            PollName = Typed, Description = Typed, Options = [new(first, Typed), new(second, "Other")],
        }));

        (await ReadAsync(db => db.Polls.Select(p => p.PollName + "|" + p.Description + "|" + p.LastEditedAt)))
            .Should().Be($"{Kept}|{Kept}|");
    }

    // ── A text with nothing visible in it, and one that then repeats another ─────

    /// <summary>By its service's own check, as an empty one is, or by <see cref="PlainText.Stored"/>, which the save asks,
    /// and a service before a write that goes around the save: where the column takes none, it would otherwise be stored
    /// as none past that service's own check.</summary>
    [Theory]
    [InlineData("\u202E\0")]
    [InlineData("\u200B")]
    public async Task ATextOfNothingVisible_IsRefused(string nothing)
    {
        int postId = await SeedProfileBlogPostAsync(_userId);
        int tagId = await SeedTagAsync("Before");
        int otherId = await SeedUserAsync("other");
        int storyId = await SeedStoryAsync(_userId);
        int recommendationId = await SeedRecommendationAsync(otherId, storyId);
        int pendingId = await SeedStoryAsync(otherId, status: StoryStatusEnum.PendingApproval);
        List<IStoryTag> storyTags = await SeedStoryTagsAsync();

        int groupId = 0;
        await CallAsync<IGroupWriteService>(async s => groupId = await s.CreateGroupAsync(new() { GroupName = "Before" }));

        (await RefusalAsync<IGroupWriteService>(s => s.CreateGroupAsync(new() { GroupName = nothing })))
            .Should().Be("Group name must not be empty.");
        (await RefusalAsync<ISeriesWriteService>(s => s.CreateSeriesAsync(new() { Name = nothing })))
            .Should().Be("Series name must not be empty.");
        (await RefusalAsync<IStoryArcWriteService>(s => s.CreateArcAsync(new(storyId, nothing, 1, 1, []))))
            .Should().Be("Arc title is required.");
        (await RefusalAsync<IFanonWriteService>(s => s.LinkGroupAsync(new(nothing, tagId, tagId))))
            .Should().Be("A fanon link needs a non-empty group name.");
        (await RefusalAsync<IStoryWriteService>(s => s.UpdateStoryAsync(new()
        {
            StoryId = storyId, Title = "Title", ShortDescription = nothing, LongDescription = "<p>long</p>", StoryTags = storyTags,
        }))).Should().Be("Short description is required");
        (await RefusalAsync<IRecommendationWriteService>(s => s.RequestRevisionAsync(recommendationId, nothing, SeededRecommendation)))
            .Should().Be("A revision request needs a note telling the recommender what to fix.");
        (await RefusalAsync<IModerationWriteService>(s => s.SetCanAutoApproveAsync(otherId, false, 1, nothing)))
            .Should().Be("A reason is required.");
        (await RefusalAsync<IModerationWriteService>(s => s.ReinstateUserAsync(otherId, nothing))).Should().Be("A reason is required.");
        (await RefusalAsync<IModerationWriteService>(s => s.AssignGroupAdminAsync(groupId, otherId, nothing)))
            .Should().StartWith("Notes are required");

        (await RefusalAsync<IGroupWriteService>(s => s.CreateGroupAsync(new() { GroupName = "Group", Description = nothing })))
            .Should().Be("Description holds nothing but invisible characters. Clear it or type something.");
        await RefusalAsync<IBlogPostWriteService>(s =>
            s.UpdateBlogPostAsync(new() { BlogPostId = postId, Title = nothing, Content = "<p>text</p>" }));
        await RefusalAsync<ITagWriteService>(s =>
            s.UpdateTagAsync(new() { TagId = tagId, TagName = nothing, TagTypeId = TagTypeEnum.Genre }));
        await RefusalAsync<IExternalVerificationWriteService>(s =>
            s.SubmitAccountForVerificationAsync(new(1, "https://archiveofourown.org/", nothing, null)));
        await RefusalAsync<IModerationWriteService>(s =>
            s.ApplyAccountActionToUserAsync(otherId, 1, ModeratorActionType.WarnUser, nothing));
        await RefusalAsync<IModerationWriteService>(s => s.RejectStoryAsync(pendingId, nothing));
    }

    /// <summary>Where its service stores a blank one as none, or as a default. A poll with votes that had none tells no
    /// voter of an edit that sends one.</summary>
    [Theory]
    [InlineData("\u202E\0")]
    [InlineData("\u200B")]
    public async Task AnOptionalText_OfNothingVisible_IsNone(string nothing)
    {
        int storyId = await SeedStoryAsync(_userId);
        int tagId = await SeedTagAsync("A tag");

        await CallAsync<IChapterWriteService>(s => s.CreateChapterAsync(new()
        {
            StoryId = storyId, ChapterText = "<p>text</p>", Title = nothing, VersionName = nothing,
            TopAuthorsNote = $"<p>{nothing}</p>", BottomAuthorsNote = "<p><strong><span class=\"ql-cursor\">\uFEFF</span></strong></p>",
        }));
        await CallAsync<ISavedTagSelectionWriteService>(s => s.CreateAsync(new("Nickname", nothing, false, [tagId], [])));
        await CallAsync<IPollWriteService>(async s =>
        {
            int pollId = await s.CreateSitePollAsync(new()
            {
                PollName = "Poll", Description = nothing, Options = [new(null, "One"), new(null, "Two")],
            });
            PollOptionResultDto[] options = (await s.GetPollAsync(pollId))!.Options;
            await s.VoteAsync(pollId, [options[0].PollOptionId], voteAnonymously: false, PollAnonymityMode.Anonymous);
            await s.UpdatePollAsync(pollId, new()
            {
                PollName = "Poll", Description = nothing, Options = [.. options.Select(o => new PollOptionEditDto(o.PollOptionId, o.Text))],
            });
        });

        (await ReadAsync(db => db.Chapters.Select(c => c.Title))).Should().Be("Chapter 1");
        (await ReadAsync(db => db.ChapterContents.Select(c => c.VersionName + "|" + c.TopAuthorsNote + "|" + c.BottomAuthorsNote)))
            .Should().Be("||");
        (await ReadAsync(db => db.SavedTagSelections.Select(s => s.Description))).Should().BeNull();
        (await ReadAsync(db => db.Polls.Select(p => p.Description + "|" + p.LastEditedAt))).Should().Be("|");
    }

    [Fact]
    public async Task ANameThatThenRepeatsAnother_IsRefused_WhateverItsCase()
    {
        const string again = "\u2068 typed \u2069";
        int storyId = await SeedStoryAsync(_userId);
        int tagId = await SeedTagAsync(Kept);
        int otherTagId = await SeedTagAsync("Other");
        await CallAsync<ICustomListWriteService>(s => s.CreateListAsync(Kept, false));
        await CallAsync<ISeriesWriteService>(s => s.CreateSeriesAsync(new() { Name = Kept }));
        await CallAsync<IStoryArcWriteService>(s => s.CreateArcAsync(new(storyId, Kept, 1, 1, [])));
        await CallAsync<IFanonWriteService>(s => s.LinkGroupAsync(new(Kept, otherTagId, tagId)));
        int groupId = 0;
        await CallAsync<IGroupWriteService>(async s => groupId = await s.CreateGroupAsync(new() { GroupName = Kept }));
        await CallAsync<IGroupWriteService>(s => s.CreateFolderAsync(new() { GroupId = groupId, Name = Kept, MaxRating = Rating.E }));

        await RefusalAsync<ICustomListWriteService>(s => s.CreateListAsync(again, false));
        await RefusalAsync<ISeriesWriteService>(s => s.CreateSeriesAsync(new() { Name = again }));
        await RefusalAsync<IStoryArcWriteService>(s => s.CreateArcAsync(new(storyId, again, 2, 2, [])));
        await RefusalAsync<ITagWriteService>(s => s.CreateTagAsync(new() { TagName = again, TagTypeId = TagTypeEnum.Genre }));
        await RefusalAsync<ITagWriteService>(s =>
            s.UpdateTagAsync(new() { TagId = otherTagId, TagName = again, TagTypeId = TagTypeEnum.Genre }));
        await RefusalAsync<IFanonWriteService>(s => s.LinkGroupAsync(new(again, otherTagId, tagId)));

        (await RefusalAsync<IPollWriteService>(s =>
                s.CreateSitePollAsync(new() { PollName = "Poll", Options = [new(null, Kept), new(null, Typed)] })))
            .Should().Be("Options must be unique within the poll.");

        // These two their service compares as typed, and answers what the unique index then refuses.
        (await RefusalAsync<IGroupWriteService>(s => s.CreateGroupAsync(new() { GroupName = Typed })))
            .Should().StartWith("A group named").And.EndWith("already exists.");
        (await RefusalAsync<IGroupWriteService>(s =>
                s.CreateFolderAsync(new() { GroupId = groupId, Name = Typed, MaxRating = Rating.E })))
            .Should().StartWith("A folder named").And.EndWith("already exists here.");
    }

    private async Task<List<IStoryTag>> SeedStoryTagsAsync() =>
    [
        new StoryTagDTO { TagId = await SeedTagAsync("A setting", TagTypeEnum.Setting), TagTypeEnum = TagTypeEnum.Setting },
        new StoryTagDTO { TagId = await SeedTagAsync("A genre"), TagTypeEnum = TagTypeEnum.Genre },
    ];

    private async Task<int> SeedTagAsync(string name, TagTypeEnum type = TagTypeEnum.Genre)
    {
        Tag tag = new() { TagName = name, TagTypeId = type };
        await CallAsync<ApplicationDbContext>(db =>
        {
            db.Tags.Add(tag);
            return db.SaveChangesAsync();
        });
        return tag.TagId;
    }

    private async Task CallAsync<T>(Func<T, Task> call) where T : notnull
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        await call(scope.ServiceProvider.GetRequiredService<T>());
    }

    private async Task<string> RefusalAsync<T>(Func<T, Task> call) where T : notnull =>
        (await FluentActions.Awaiting(() => CallAsync(call)).Should().ThrowAsync<CanalaveValidationException>())
            .Which.Errors.Should().ContainSingle().Which;

    /// <summary>The one row's text as it is stored.</summary>
    private async Task<string?> ReadAsync(Func<ApplicationDbContext, IQueryable<string?>> query)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()).SingleAsync();
    }
}
