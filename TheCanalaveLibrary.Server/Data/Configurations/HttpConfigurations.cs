using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TheCanalaveLibrary.Core;

namespace TheCanalaveLibrary.Server.Data.Configurations;

/// <summary>Cascade-delete with the member: an answer can hold what they wrote, as a sent message's does.</summary>
public sealed class CreateAnswerConfiguration : IEntityTypeConfiguration<CreateAnswer>
{
    public void Configure(EntityTypeBuilder<CreateAnswer> builder)
    {
        builder.HasKey(a => a.RequestHash);
        builder.HasOne<User>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(a => new { a.UserId, a.DateAnswered }); // a member's newest, which are kept
    }
}
