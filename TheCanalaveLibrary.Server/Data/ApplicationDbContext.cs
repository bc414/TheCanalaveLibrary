using System.Reflection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server;

// Explicit constructors, not primary-constructor syntax — settled WU12. This is the official EF Core
// pattern for a DbContext that is BOTH directly registered (AddDbContext<ApplicationDbContext>) AND a
// base class another registered context inherits from (ReadOnlyApplicationDbContext): a PUBLIC ctor
// typed to DbContextOptions<ApplicationDbContext> (what DI uses when constructing this type directly —
// without it, multiple registered DbContext types make the *non-generic* DbContextOptions an ambiguous
// "last AddDbContext<T> call wins" mapping), plus a PROTECTED ctor taking the non-generic DbContextOptions
// (invisible to DI's constructor selection, so it can't create ambiguity) that only a subclass can reach,
// letting ReadOnlyApplicationDbContext pass its OWN DbContextOptions<ReadOnlyApplicationDbContext> up
// through it. A primary constructor can't be declared protected, hence the explicit form here.
public class ApplicationDbContext : IdentityDbContext<User, ApplicationRole, int>, IDataProtectionKeyContext
{
    // protected so ReadOnlyApplicationDbContext can close over it in its own OnModelCreating to
    // register the display/visibility query filters (ContentRating, GroupAudience, StoryStatus,
    // IsTakenDown). The write context (this class) carries no filters — it sees ground truth. See
    // content-safety.md "Content Rating Filtering" for the principle.
    protected readonly IActiveUserContext _activeUser;

    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options, IActiveUserContext activeUser)
        : this((DbContextOptions)options, activeUser)
    {
    }

    protected ApplicationDbContext(DbContextOptions options, IActiveUserContext activeUser)
        : base(options)
    {
        _activeUser = activeUser;
    }

    /// <summary>
    /// The Identity store's schema version: 3 is the first with the passkey table, without which the
    /// store refuses every passkey read. Program.cs sets it in IdentityOptions, where Identity reads it.
    /// </summary>
    public static readonly Version IdentitySchemaVersion = IdentitySchemaVersions.Version3;

    // Identity reads the schema version from the application service provider's IdentityOptions, so a
    // context built outside the app's DI (the design-time factory, test fixtures) would build the
    // version-1 model, which neither the migrations nor the app's model match.
    private static readonly IServiceProvider OutsideDiServices = new ServiceCollection()
        .Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchemaVersion)
        .BuildServiceProvider();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (optionsBuilder.Options.FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider is null)
            optionsBuilder.UseApplicationServiceProvider(OutsideDiServices);

        // A failed command or save that nothing handles is logged at Error once, by whatever catches
        // its exception last (logging.md §"Unhandled exceptions"), and one a service answers by design
        // is no failure, so EF's own two lines drop to Debug: at Error they made every constraint race
        // a service answers by design look like a failure.
        optionsBuilder.ConfigureWarnings(w => w.Log(
            (RelationalEventId.CommandError, LogLevel.Debug),
            (CoreEventId.SaveChangesFailed, LogLevel.Debug)));

        optionsBuilder.AddInterceptors(NullCharacterInterceptor.Instance);
    }

    /// <summary>
    /// A save outside a <see cref="WriteTransaction"/> commits as one: EF's own replays a save whose commit
    /// landed but whose acknowledgement was lost, adding its rows again or failing on what it changed.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (Database.CurrentTransaction is not null || !ChangeTracker.HasChanges())
            return await SaveTrackedAsync(acceptAllChangesOnSuccess, cancellationToken);

        // Accepted only once committed: a retry after a rollback still has every change to write.
        int written = await WriteTransaction.CommitOnceAsync(
            this, ct => SaveTrackedAsync(acceptAllChangesOnSuccess: false, ct), cancellationToken);
        if (acceptAllChangesOnSuccess) ChangeTracker.AcceptAllChanges();
        return written;
    }

    /// <summary>
    /// The same for a synchronous save, which is how the Data Protection store writes a key: one stored twice
    /// makes the whole key ring unreadable. On the thread pool, so blocking cannot deadlock a circuit.
    /// </summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        Task.Run(() => SaveChangesAsync(acceptAllChangesOnSuccess)).GetAwaiter().GetResult();

    /// <summary>
    /// EF refuses to save an account whose concurrency stamp changed since it was read. That check is Identity's own
    /// (<see cref="CanalaveUserStore.UpdateAsync"/>, which sets a new stamp): any other save, a setting or a
    /// moderator's, stores only the columns it changed, so it locks the account and takes the stamp as it is now.
    /// </summary>
    private async Task<int> SaveTrackedAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        List<IProperty> cleaned = PlainText.CleanTracked(ChangeTracker);
        foreach (EntityEntry<User> account in ChangeTracker.Entries<User>().Where(e => e.State == EntityState.Modified))
        {
            PropertyEntry<User, string?> stamp = account.Property(u => u.ConcurrencyStamp);
            if (stamp.IsModified) continue;
            List<string?> stored = await Database.SqlQuery<string?>(
                $"""SELECT concurrency_stamp AS "Value" FROM "AspNetUsers" WHERE id = {account.Entity.Id} FOR NO KEY UPDATE""").ToListAsync(cancellationToken);
            if (stored.Count == 0) throw new RowDeletedException($"User {account.Entity.Id} not found.");
            stamp.CurrentValue = stamp.OriginalValue = stored[0];
            stamp.IsModified = false; // a retry of this save takes it again
        }
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        // Of what the site saves, only an account has a concurrency stamp, whose mismatch Identity answers itself. Any
        // other row that a statement did not find was deleted since it was read.
        catch (DbUpdateConcurrencyException ex) when (!ex.Entries.Any(e => e.Entity is User))
        {
            throw new RowDeletedException("A row this save changes was deleted after it was read.", ex);
        }
        // Some services, the groups' for one, compare a name with those stored as it was typed, so one that repeats
        // another only once it is cleaned gets past them.
        catch (DbUpdateException ex) when (cleaned.Find(c => c.GetContainingIndexes().Any(i =>
            DbErrors.IsViolationOf(ex, PostgresErrorCodes.UniqueViolation, i.GetDatabaseName()!))) is { } column)
        {
            throw PlainText.Repeated(column, ex);
        }
    }

    #region DbSets


    //The fundamentals
    //Users is in base class
    public DbSet<UserProfile> UserProfiles { get; set; }

    // Data Protection keyring (WU-DataProtection) — never delete rows; old keys must remain
    // decryptable. Respawn ignores this table in integration tests. See security.md.
    public DbSet<DataProtectionKey> DataProtectionKeys { get; set; }

    //Stories
    public DbSet<Story> Stories { get; set; } //Metadata table
    public DbSet<StoryListing> StoryListings { get; set; } //Warm table for paginated projections on search results
    public DbSet<StoryDetail> StoryDetails { get; set; } //Content table, vertically partitioned
    public DbSet<StoryStatus> StoryStatuses { get; set; } //Enum lookup table

    //Chapters
    public DbSet<Chapter> Chapters { get; set; } //Metadata table
    public DbSet<ChapterContent> ChapterContents { get; set; } //Content, multiple versions, and vertically partitioned

    //User relationships
    public DbSet<FollowedUser> FollowedUsers { get; set; }
    public DbSet<Vouch> Vouches { get; set; } //Scarce endorsement w/ optional VouchText (was a bool on FollowedUser)

    //Likes / votes — explicit junctions (no DateLiked; denormalized counts on the parent)
    public DbSet<CommentLike> CommentLikes { get; set; }
    public DbSet<BlogPostLike> BlogPostLikes { get; set; }
    public DbSet<PollVote> PollVotes { get; set; }

    //Recommendations
    public DbSet<Recommendation> Recommendations { get; set; }
    public DbSet<RecommendationDetail> RecommendationDetails { get; set; }
    public DbSet<RecommendationStatus> RecommendationStatuses { get; set; }
    public DbSet<RecommendationSuccess> RecommendationSuccesses { get; set; }
    public DbSet<RecommendationLike> RecommendationLikes { get; set; }

    //Tags
    public DbSet<TagType> TagTypes { get; set; }
    public DbSet<Tag> Tags { get; set; } //The tags must be prepopulated here by site staff
    public DbSet<StoryTag> StoryTags { get; set; } //Contains the tags on a story which are not character or setting
    public DbSet<FanonLink> FanonLinks { get; set; } //WU-TagFanon: custom-name group → official tag links
    public DbSet<TagAdoptionState> TagAdoptionStates { get; set; } //WU-TagFanon: per-(author, tag) notify-once + dismiss
    public DbSet<StoryCharacter> StoryCharacters { get; set; } //Contains the characters in a story
    public DbSet<StoryCharacterPairing> StoryCharacterPairings { get; set; }
    public DbSet<StoryCharacterPairingMember> StoryCharacterPairingMembers { get; set; }
    public DbSet<SavedTagSelection> SavedTagSelections { get; set; }
    public DbSet<SavedTagSelectionEntry> SavedTagSelectionEntries { get; set; }

    //Groups
    public DbSet<Group> Groups { get; set; }
    public DbSet<GroupMember> GroupMembers { get; set; }
    public DbSet<GroupStory> GroupStories { get; set; }
    public DbSet<GroupFolder> GroupFolders { get; set; }

    //Story Lists
    public DbSet<CustomList> CustomLists { get; set; }
    public DbSet<CustomListEntry> CustomListEntries { get; set; }

    //Blogs
    public DbSet<BaseBlogPost> BlogPosts { get; set; }
    public DbSet<ProfileBlogPost> ProfileBlogPosts { get; set; }
    public DbSet<GroupBlogPost> GroupBlogPosts { get; set; }
    public DbSet<SiteBlogPost> SiteBlogPosts { get; set; }

    //Advanced Search
    public DbSet<SearchMode> SearchModes { get; set; } //discovery surfaces (SearchPage, TreeSearch, etc.)
    public DbSet<UserStoryInteractionFilterType> UserStoryInteractionFilterTypes { get; set; } //catalog of filterable interaction kinds

    public DbSet<DefaultUserStoryInteractionFilterSetting> DefaultUserStoryInteractionFilterSettings { get; set; } //system default matrix: (SearchMode × filter kind) → IsEnabled
    public DbSet<UserStoryInteractionFilterSetting> UserStoryInteractionFilterSettings { get; set; } //sparse per-user overrides of the default matrix

    //massive table that stores interaction history - ignored, favorited, followed, read it later, completed/in progress
    public virtual DbSet<UserStoryInteraction> UserStoryInteractions { get; set; }
    public virtual DbSet<UserStoryInteractionDate> UserStoryInteractionDates { get; set; }
    public virtual DbSet<UserStoryRecommendationSource> UserStoryRecommendationSources { get; set; }

    //stores which chapters have been read and read progress for returning to last read portion
    public DbSet<UserChapterInteraction> UserChapterInteractions { get; set; }

    // NOTE: Data-mart / cache tables (AlsoFavoritedScore, AlsoRecommendedScore, UserStoryTreeSearchEntry)
    // are NOT EF-modeled — raw-SQL, worker-built swap tables with no DbSets or migrations
    // (layer8-data-marts.md). DailyStoryStat was dropped entirely.
    //
    // SiteDailyStat (below) is the one documented exception: an append-only ground-truth
    // time-series (not a rebuildable mart) that gets a normal DbSet + migration so the /mod/stats
    // dashboard can read it with LINQ. The daily worker (SiteDailyStatAggregator) still writes it
    // only via raw INSERT … ON CONFLICT, never through this DbSet's change tracker. See
    // layer8-data-marts.md §"site_daily_stats".
    public DbSet<SiteDailyStat> SiteDailyStats { get; set; }

    //Comments
    public DbSet<BaseComment> BaseComments { get; set; }
    public DbSet<ChapterComment> ChapterComments { get; set; }
    public DbSet<BlogPostComment> BlogPostComments { get; set; }
    public DbSet<GroupComment> GroupComments { get; set; }           // WU32 — typed set for per-context group comment queries
    public DbSet<UserProfileComment> UserProfileComments { get; set; } // WU30 — typed set for profile-wall comment queries

    //Polls
    public DbSet<BasePoll> Polls { get; set; }
    public DbSet<PollOption> PollOptions { get; set; }

    //ContentGate (WU-AccessGate) — durable per-item mature-content consent
    public DbSet<UserContentReveal> UserContentReveals { get; set; }

    //Notifications
    public DbSet<Notification> Notifications { get; set; }
    public DbSet<NotificationCategory> NotificationCategories { get; set; }
    public DbSet<NotificationType> NotificationTypes { get; set; }
    public DbSet<UserNotificationSetting> UserNotificationSettings { get; set; } //user specific override for a setting

    //Private Messaging
    public DbSet<Conversation> Conversations { get; set; }
    public DbSet<ConversationParticipant> ConversationParticipants { get; set; }
    public DbSet<PrivateMessage> PrivateMessages { get; set; }

    //Reporting
    public DbSet<Report> Reports { get; set; }
    public DbSet<ReportReason> ReportReasons { get; set; }
    public DbSet<ReportStatus> ReportStatuses { get; set; }

    //User Settings
    public DbSet<Theme> Themes { get; set; }

    //Badges and badge metrics
    public DbSet<Badge> Badges { get; set; }
    public DbSet<UserBadge> UserBadges { get; set; }

    //Advanced story customization
    public DbSet<Series> Series { get; set; } //Series are for splitting a concept across multiple stories
    public DbSet<SeriesEntry> SeriesEntries { get; set; }
    public DbSet<StoryArc> StoryArcs { get; set; } //StoryArcs are the opposite of using series; when the story is too long and needs to be broken down within the story

    //"Also posted on" external links (reframe, WU38d) + seeded platform lookup
    public DbSet<StoryExternalLink> StoryExternalLinks { get; set; }
    public DbSet<ExternalPlatform> ExternalPlatforms { get; set; }
    public DbSet<UserExternalIdentity> UserExternalIdentities { get; set; }

    //Collaboration
    public DbSet<StoryAcknowledgment> StoryAcknowledgments { get; set; }
    public DbSet<AcknowledgmentRole> AcknowledgmentRoles { get; set; }
    public DbSet<BetaReader> BetaReaders { get; set; }
    public DbSet<CoAuthor> CoAuthors { get; set; }
    public DbSet<StoryLineage> StoryLineages { get; set; }
    public DbSet<StoryLineageType> StoryLineageTypes { get; set; }

    //Statistics
    public DbSet<UserStat> UserStats { get; set; }

    //Community Spotlight
    public DbSet<CommunitySpotlight> CommunitySpotlights { get; set; }
    public DbSet<SpotlightSlot> SpotlightSlots { get; set; }

    //Site settings (cross-cutting: mod-editable runtime knobs)
    public DbSet<SiteSetting> SiteSettings { get; set; }

    #endregion

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder); // first — sets up the Identity model

        // All entity configuration lives in IEntityTypeConfiguration<T> classes under Data/Configurations/,
        // grouped one file per folder-cluster but all colocated here (not split into feature cluster
        // folders) — see skills/canalave-conventions/layer1-data-model.md §"Fluent API Organization".
        modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());

        // No display/visibility query filters here. The write context sees ground truth — it must load
        // entities by id regardless of rating, takedown state, or audience gating. All named filters
        // (ContentRating, GroupAudience, StoryStatus, IsTakenDown) live on
        // ReadOnlyApplicationDbContext.OnModelCreating, which closes over _activeUser (exposed as
        // protected above). See content-safety.md "Content Rating Filtering" for the principle and
        // rationale.
    }
}
