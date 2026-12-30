using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server.Data.Configurations;

// --- USER (The most complex entity) ---
public sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        // WU-SiteDailyStat: CreatedUtc sources new_users/total_users; LastActiveUtc
        // is signal-buffered (never a tracked write from request code — see UserActivityBuffer).
        builder.Property(u => u.CreatedUtc).HasDefaultValueSql("CURRENT_TIMESTAMP");
        builder.HasIndex(u => u.CreatedUtc).HasDatabaseName("ix_users_created_utc");

        // Story-approval trust (WU-StoryLifecycle, owner ruling). DB defaults are REQUIRED, not cosmetic:
        // SeedTool COPYs AspNetUsers with an explicit column list that omits both columns. The
        // sentinel must be TRUE for CanAutoApprove: EF omits a value equal to the sentinel and lets the
        // DB default fill it, so a false sentinel would turn an explicit false into true. EF Core 10
        // already infers Sentinel = true from HasDefaultValue(true) (probed 2026-09-30); HasSentinel
        // states it explicitly. User's `= true` initializer is the load-bearing half — see
        // layer1-data-model.md §"Column Conventions".
        builder.Property(u => u.ApprovedStorySubmissions).HasDefaultValue(0);
        builder.Property(u => u.CanAutoApprove).HasDefaultValue(true).HasSentinel(true);

        // New-message email preference (owner ruling, WU-PrivateMessageEmail): the same bool-true
        // shape. The DB default also backfills existing users on when the column is added, and covers
        // SeedTool's COPY, which omits the column like the two above.
        builder.Property(u => u.EmailOnNewMessage).HasDefaultValue(true).HasSentinel(true);

        // A suspension end date exists only while Suspended (kept by
        // ServerModerationWriteService.ApplyStatus). One direction only: whether
        // Suspended requires a date is the service's call, not the schema's.
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_users_suspension",
            $"account_status = {(short)AccountStatusEnum.Suspended} OR suspended_until_utc IS NULL"));

        // The reader's page size stays inside Paging's ceiling, or their pager counts pages no read serves.
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_users_default_pagination_size",
            $"(reader_settings->>'DefaultPaginationSize')::int BETWEEN 1 AND {Paging.MaxSize}"));

        // The settings groups' other fixed domains, the ones UserSettingsValidations refuses; it alone refuses a default
        // search sort that is defined but not among its DefaultSearchSorts.
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("ck_users_font_name",
                $"length(reader_settings->>'FontName') <= {UserSettingsValidations.MaxFontNameLength}");
            t.HasCheckConstraint("ck_users_font_size",
                $"(reader_settings->>'FontSize')::int BETWEEN {UserSettingsValidations.MinFontSize} AND {UserSettingsValidations.MaxFontSize}");
            t.HasCheckConstraint("ck_users_line_height",
                $"(reader_settings->>'LineHeight')::real BETWEEN {UserSettingsValidations.MinLineHeight} AND {UserSettingsValidations.MaxLineHeight}");
            t.HasCheckConstraint("ck_users_text_width",
                $"(reader_settings->>'TextWidth')::int BETWEEN {UserSettingsValidations.MinTextWidth} AND {UserSettingsValidations.MaxTextWidth}");
            t.HasCheckConstraint("ck_users_default_search_sort",
                DefinedEnum.In<DefaultSortOrder>("(reader_settings->>'DefaultSearchSort')::int"));
            t.HasCheckConstraint("ck_users_reading_background",
                DefinedEnum.In<ReadingBackgroundEnum>("(reader_settings->>'ReadingBackground')::int"));
            t.HasCheckConstraint("ck_users_saved_tag_selection_sort",
                DefinedEnum.In<SavedTagSelectionSortEnum>("(reader_settings->>'SavedTagSelectionSort')::int"));
            t.HasCheckConstraint("ck_users_profile_visibility",
                DefinedEnum.In<ProfileVisibility>("(privacy_settings->>'ProfileVisibility')::int"));
            t.HasCheckConstraint("ck_users_allow_profile_comments",
                DefinedEnum.In<SocialInteractionPermission>("(privacy_settings->>'AllowProfileComments')::int"));
            t.HasCheckConstraint("ck_users_allow_private_messages",
                DefinedEnum.In<SocialInteractionPermission>("(privacy_settings->>'AllowPrivateMessages')::int"));
            t.HasCheckConstraint("ck_users_default_story_rating",
                DefinedEnum.In<Rating>("(author_settings->>'DefaultStoryRating')::int"));
        });

        // 1-to-1 Cascade (Personal data that MUST be deleted with the user)
        builder.HasOne(u => u.UserStat)
            .WithOne(s => s.User)
            .HasForeignKey<UserStat>(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        // 1-to-Many Cascade (Personal data owned by the user)
        builder.HasMany(u => u.CustomLists)
            .WithOne(l => l.User)
            .HasForeignKey(l => l.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.UserBadges)
            .WithOne(b => b.User)
            .HasForeignKey(b => b.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.UserNotificationSettings)
            .WithOne(s => s.User)
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.ConversationParticipants)
            .WithOne(p => p.User)
            .HasForeignKey(p => p.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.UserChapterInteractions)
            .WithOne(i => i.User)
            .HasForeignKey(i => i.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.UserStoryInteractions)
            .WithOne(i => i.User)
            .HasForeignKey(i => i.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.GroupMembers)
            .WithOne(m => m.User)
            .HasForeignKey(m => m.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.UserStoryInteractionFilterSettings)
            .WithOne(s => s.User)
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.RecommendationSuccesses)
            .WithOne(r => r.User)
            .HasForeignKey(r => r.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.StoryAcknowledgments)
            .WithOne(a => a.AcknowledgedUser)
            .HasForeignKey(a => a.AcknowledgedUserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.CoAuthors)
            .WithOne(c => c.CoAuthorUser)
            .HasForeignKey(c => c.CoAuthorUserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(u => u.BetaReaders)
            .WithOne(b => b.BetaReaderUser)
            .HasForeignKey(b => b.BetaReaderUserId)
            .OnDelete(DeleteBehavior.Cascade);

        // 1-to-Many SetNull (Anonymize created content)
        // This policy is CRITICAL for breaking all "diamond" conflicts.
        builder.HasMany(u => u.Stories)
            .WithOne(s => s.Author)
            .HasForeignKey(s => s.AuthorId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.BaseComments)
            .WithOne(c => c.Author)
            .HasForeignKey(c => c.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.BlogPosts)
            .WithOne(b => b.Author)
            .HasForeignKey(b => b.AuthorId)
            .OnDelete(DeleteBehavior.SetNull);

        // Polls are content (owner ruling): an embedded poll survives its owner anonymized, with
        // its options and other users' votes. Was a convention-only CASCADE that took them all.
        builder.HasMany<BasePoll>()
            .WithOne(p => p.Owner)
            .HasForeignKey(p => p.OwnerId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.Recommendations)
            .WithOne(r => r.Recommender)
            .HasForeignKey(r => r.RecommenderId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.Series)
            .WithOne(s => s.Author)
            .HasForeignKey(s => s.AuthorId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.Groups)
            .WithOne(g => g.Creator)
            .HasForeignKey(g => g.CreatorId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.GroupStories)
            .WithOne(gs => gs.AddedByUser)
            .HasForeignKey(gs => gs.AddedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.PrivateMessages)
            .WithOne(p => p.SenderUser)
            .HasForeignKey(p => p.SenderUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.CommunitySpotlights)
            .WithOne(cs => cs.SponsoringUser)
            .HasForeignKey(cs => cs.SponsoringUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.ChapterContents)
            .WithOne(cc => cc.Author)
            .HasForeignKey(cc => cc.AuthorId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.ReportReporterUsers)
            .WithOne(r => r.ReporterUser)
            .HasForeignKey(r => r.ReporterUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(u => u.ReportModeratorUsers)
            .WithOne(r => r.ModeratorUser)
            .HasForeignKey(r => r.ModeratorUserId)
            .OnDelete(DeleteBehavior.SetNull);

        // Pinned Story (WU40): the user's single self-chosen calling-card story.
        // SetNull — deleting the story silently unpins it. No inverse nav on Story (the
        // Story→User authorship relationship is already mapped via u.Stories/AuthorId above).
        builder.HasOne(u => u.PinnedStory)
            .WithMany()
            .HasForeignKey(u => u.PinnedStoryId)
            .OnDelete(DeleteBehavior.SetNull);

        // 1-to-Many Restrict (Lookup tables or conflicts)
        builder.HasMany(u => u.UserProfileComments)
            .WithOne(c => c.ProfileUser)
            .HasForeignKey(c => c.ProfileUserId)
            .OnDelete(DeleteBehavior.Restrict); // CONFLICT: Solved with C# code.

        // --- DIRECT CONFLICTS (require C# code) ---
        builder.HasMany(u => u.FollowedUserUsers)
            .WithOne(f => f.User)
            .HasForeignKey(f => f.UserId)
            .OnDelete(DeleteBehavior.Cascade); // The "follower"

        builder.HasMany(u => u.FollowedUserFollowedUserNavigations)
            .WithOne(f => f.FollowedUserNavigation)
            .HasForeignKey(f => f.FollowedUserId)
            .OnDelete(DeleteBehavior.Restrict); // CONFLICT: The "followed"

        builder.HasMany(u => u.NotificationRecipientUsers)
            .WithOne(n => n.RecipientUser)
            .HasForeignKey(n => n.RecipientUserId)
            .OnDelete(DeleteBehavior.Cascade); // Required FK

        builder.HasMany(u => u.NotificationSourceUsers)
            .WithOne(n => n.SourceUser)
            .HasForeignKey(n => n.SourceUserId)
            .OnDelete(DeleteBehavior.Restrict); // CONFLICT: Nullable FK

        // Identity indexes. These unnamed HasIndex calls silently MERGE with Identity's built-in
        // UserNameIndex/EmailIndex (same property set) — flipping EmailIndex from Identity's
        // default non-unique to UNIQUE. That is deliberate site policy (one account per email),
        // and Program.cs sets options.User.RequireUniqueEmail = true so UserManager validates it
        // BEFORE the DB constraint throws (ratified 2026-07-18).
        builder.HasIndex(e => e.NormalizedUserName).IsUnique();
        builder.HasIndex(e => e.NormalizedEmail).IsUnique();

        // WU39: filtered — most users never generate a code (lazy, on first use).
        builder.HasIndex(e => e.VerificationCode).IsUnique()
            .HasFilter("\"verification_code\" IS NOT NULL");

        // Future indexes for querying (e.g., on show_mature_content)...

        // --- JSON complex types (EF Core 10 ComplexProperty + ToJson) ---
        builder.ComplexProperty(u => u.ReaderSettings, b =>
        {
            b.ToJson();
            b.Property(s => s.DefaultSearchSort).HasConversion<short>();
            b.Property(s => s.ReadingBackground).HasConversion<short>();
        });

        builder.ComplexProperty(u => u.PrivacySettings, b =>
        {
            b.ToJson();
            b.Property(s => s.ProfileVisibility).HasConversion<short>();
            b.Property(s => s.AllowProfileComments).HasConversion<short>();
            b.Property(s => s.AllowPrivateMessages).HasConversion<short>();
        });

        builder.ComplexProperty(u => u.AuthorSettings, b =>
        {
            b.ToJson();
            b.Property(s => s.DefaultStoryRating).HasConversion<short>();
        });
    }
}

public sealed class ApplicationRoleConfiguration : IEntityTypeConfiguration<ApplicationRole>
{
    public void Configure(EntityTypeBuilder<ApplicationRole> builder)
    {
        builder.HasIndex(e => e.NormalizedName).IsUnique();
        // Future indexes for querying...

        builder.HasData(
            new { Id = (int)SiteRoles.User, Name = "User", NormalizedName = "USER", ConcurrencyStamp = "1" },
            new { Id = (int)SiteRoles.Moderator, Name = "Moderator", NormalizedName = "MODERATOR", ConcurrencyStamp = "2" },
            new { Id = (int)SiteRoles.Admin, Name = "Admin", NormalizedName = "ADMIN", ConcurrencyStamp = "3" }
        );
    }
}
