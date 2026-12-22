using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// <see cref="ChapterFileImport"/> inside the chapter editor: a refusal that is not the parser's own, such as
/// an expired session, once replaced the editor and what was typed in it. Tier: RazorComponents (bUnit).
/// </summary>
public class ChapterFileImportTests : BunitContext
{
    [Fact]
    public void AnExpiredSession_EndsTheImport_AndSaysWhyBesideThePicker()
    {
        IContentImportService import = ScriptedProxy.Create<IContentImportService>(out ScriptedProxy script);
        script.On(nameof(IContentImportService.ParseSingleAsync), _ => Task.FromException<ImportedChapterDraft>(new SessionExpiredException()));
        Services.AddSingleton(import);
        IRenderedComponent<ChapterFileImport> cut = Render<ChapterFileImport>();

        cut.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("Text.", "chapter.txt"));

        cut.WaitForAssertion(() => cut.Find("[role='alert']").TextContent.Should().Contain("session has expired"));
        cut.SignInLinks().Should().Be(1);
        cut.Markup.Should().Contain("Import from file…");
    }
}
