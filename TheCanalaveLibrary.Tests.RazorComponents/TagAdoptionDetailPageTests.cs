using AngleSharp.Dom;
using Bunit;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>What the adoption page offers for each row, and says where it offers nothing. Its loads, presses and
/// refusals are tested with every page's. Tier: RazorComponents (bUnit).</summary>
public class TagAdoptionDetailPageTests : BunitContext
{
    [Fact]
    public void ARowThatWouldPutTheTagTwiceOnItsStory_OffersNoAdopt_AndSaysWhy()
    {
        this.AddAuthorization().SetAuthorized("author");
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        TagAdoptionPageDto page = new(new TagChipDto { TagId = 4, TagName = "Lucario", TagTypeId = TagTypeEnum.Character }, false,
        [
            new(6, "Free", "Trainer", "riley", null, Collides: false),
            new(7, "Carries", "Trainer", "riley", null, Collides: true, AlreadyCarried: true),
            new(8, "Two names", "Trainer", "riley", null, Collides: true),
            new(8, "Two names", "Riolu", "riley", null, Collides: true),
        ]);
        Services.AddSingleton(ScriptedProxy.Create<IFanonReadService>(out ScriptedProxy reads));
        reads.On(nameof(IFanonReadService.GetMyAdoptionPageAsync), _ => Task.FromResult<TagAdoptionPageDto?>(page));
        Services.AddSingleton(ScriptedProxy.Create<IFanonWriteService>(out ScriptedProxy writes));
        writes.On(nameof(IFanonWriteService.AdoptAsync), _ =>
        {
            page = page with { Rows = page.Rows.Skip(1).ToList() };
            return Task.FromResult(new AdoptResultDto(1, 0));
        });

        IRenderedComponent<TagAdoptionDetailPage> cut = Render<TagAdoptionDetailPage>(p => p.Add(c => c.TagId, 4));

        string[] rows = [.. cut.FindAll("a[href^='/story/']").Select(a => a.ParentElement!.TextContent)];
        rows.Should().HaveCount(4);
        rows[0].Should().Contain("Adopt").And.NotContain("duplicate");
        rows[1].Should().Contain("already carries Lucario").And.NotContain("Adopt");
        rows[2..].Should().OnlyContain(r => r.Contains("has another name for this tag") && !r.Contains("Adopt"));
        cut.FindAll("button").Should().NotContain(b => b.TextContent.Contains("Adopt on all"), "one row alone can be adopted");

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Adopt").Click();
        cut.FindAll("a[href^='/story/']").Select(a => a.TextContent)
            .Should().Equal(["Carries", "Two names", "Two names"], "a story listed twice is no key for its rows");
    }
}
