using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server.Data.Configurations;

// --- CHAPTER ---
public sealed class ChapterConfiguration : IEntityTypeConfiguration<Chapter>
{
    public void Configure(EntityTypeBuilder<Chapter> builder)
    {
        // A story cannot have two chapters with the same number
        builder.HasIndex(e => new { e.StoryId, e.ChapterNumber }).IsUnique();

        // A published chapter carries its first-publish anchor (owner ruling, WU-StoryLifecycle;
        // routed here to WU-SchemaHardening). One direction only: the anchor is never moved, so an
        // unpublished chapter keeps it.
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_chapters_first_published_date", "NOT is_published OR first_published_date IS NOT NULL"));

        // 1. Define the 1-to-many for "all versions"
        builder.HasMany(c => c.ChapterContents)
            .WithOne(cc => cc.Chapter)
            .HasForeignKey(cc => cc.ChapterId)
            .OnDelete(DeleteBehavior.Cascade);

        // 2. Define the separate 1-to-1 for "primary version".
        // PrimaryContentId is nullable (long?) so the Chapter row can be inserted before its first
        // ChapterContent, breaking the circular FK dependency (see Chapter.PrimaryContentId doc).
        // IsRequired(false) generates nullable: true in the migration (WU17).
        // OnDelete Restrict: once a primary version is set, it cannot be deleted until another
        // version is promoted first (SetPrimaryVersionAsync).
        builder.HasOne(c => c.PrimaryContent)
            .WithMany() // No inverse navigation property
            .HasForeignKey(c => c.PrimaryContentId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        // RESTRICT (owner ruling): the service deletes TPT base rows first via TptDelete; the DB refuses a partial delete.
        builder.HasMany(c => c.ChapterComments)
            .WithOne(cc => cc.Chapter)
            .HasForeignKey(cc => cc.ChapterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(c => c.UserChapterInteractions)
            .WithOne(uci => uci.Chapter)
            .HasForeignKey(uci => uci.ChapterId)
            .OnDelete(DeleteBehavior.Cascade);

        // Future indexes for querying...
    }
}

public sealed class ChapterContentConfiguration : IEntityTypeConfiguration<ChapterContent>
{
    public void Configure(EntityTypeBuilder<ChapterContent> builder)
    {
        builder.Property(e => e.Rating).HasConversion<short?>();
        // NULL, the story's own rating, passes: a CHECK refuses only what is false.
        builder.ToTable(t => t.HasCheckConstraint("ck_chapter_contents_rating", DefinedEnum.In<Rating>("rating")));

        //sort order can't be duplicated for a chapter
        builder.HasIndex(e => new { e.ChapterId, e.SortOrder }).IsUnique();
        // Future indexes for querying (e.g., by AuthorId)...
    }
}

public sealed class UserChapterInteractionConfiguration : IEntityTypeConfiguration<UserChapterInteraction>
{
    public void Configure(EntityTypeBuilder<UserChapterInteraction> builder)
    {
        builder.HasKey(e => new { e.UserId, e.ChapterId });
        // ReadingProgressBuffer.Record refuses a progress outside 0 to 1, so the flush's one-statement
        // batch never carries a value this fails on. NaN fails it too.
        builder.ToTable(t => t.HasCheckConstraint(
            "ck_user_chapter_interactions_read_progress", "read_progress BETWEEN 0 AND 1"));
        // Future indexes for querying (e.g., by ChapterId, IsRead)...
    }
}
