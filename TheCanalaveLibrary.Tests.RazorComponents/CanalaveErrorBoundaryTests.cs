using Bunit;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Containment tests for <see cref="CanalaveErrorBoundary"/> (error-handling.md §"Layered error
/// boundaries"): a child fault renders the fallback instead of propagating (the circuit-survival
/// guarantee at component scope), the fault is logged at Error with the island label unless the
/// server already logged it, Try again
/// re-renders the child, and navigation auto-recovers a faulted island.
/// </summary>
public class CanalaveErrorBoundaryTests : BunitContext
{
    private readonly CapturingLoggerProvider _logs = new();

    public CanalaveErrorBoundaryTests()
    {
        Services.AddLogging(b => b.AddProvider(_logs));
    }

    // A child whose lifecycle throws while ShouldThrow is true.
    private sealed class ThrowingChild : ComponentBase
    {
        [Parameter] public bool ShouldThrow { get; set; }

        protected override void OnParametersSet()
        {
            if (ShouldThrow) throw new InvalidOperationException("boom");
        }

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
            => builder.AddContent(0, "child-content");
    }

    private IRenderedComponent<CanalaveErrorBoundary> RenderBoundary(bool childThrows, bool compact = false)
        => Render<CanalaveErrorBoundary>(p => p
            .Add(b => b.Label, "test-island")
            .Add(b => b.Compact, compact)
            .AddChildContent<ThrowingChild>(c => c.Add(t => t.ShouldThrow, childThrows)));

    [Fact]
    public void ChildFault_RendersFallback_InsteadOfPropagating()
    {
        IRenderedComponent<CanalaveErrorBoundary> cut = RenderBoundary(childThrows: true);

        cut.Markup.Should().Contain("Try again");
        cut.Markup.Should().NotContain("child-content");
        cut.Find("[role='alert']").Should().NotBeNull();
    }

    [Fact]
    public void ChildFault_IsLoggedAtError_WithIslandLabel()
    {
        RenderBoundary(childThrows: true);

        _logs.Entries.Should().ContainSingle(e =>
            e.Level == LogLevel.Error && e.Message.Contains("test-island"));
    }

    // A child whose lifecycle throws a server fault carrying the given trace id.
    private sealed class ServerFaultChild : ComponentBase
    {
        [Parameter] public string? TraceId { get; set; }

        protected override void OnParametersSet() => throw new ServerFaultException(TraceId);
    }

    [Fact]
    public void ServerFault_IsNotLoggedAgain_AndShowsTheServerTraceId()
    {
        IRenderedComponent<CanalaveErrorBoundary> cut = Render<CanalaveErrorBoundary>(p => p
            .Add(b => b.Label, "test-island")
            .AddChildContent<ServerFaultChild>(c => c.Add(t => t.TraceId, "abc123servertrace")));

        cut.Markup.Should().Contain("Error ID: abc123servertrace");
        _logs.Entries.Should().BeEmpty();
    }

    [Fact]
    public void ServerFault_WithoutTraceId_IsNotLoggedAgain_AndShowsNoId()
    {
        IRenderedComponent<CanalaveErrorBoundary> cut = Render<CanalaveErrorBoundary>(p => p
            .Add(b => b.Label, "test-island")
            .AddChildContent<ServerFaultChild>(c => c.Add(t => t.TraceId, null)));

        cut.Markup.Should().Contain("Something went wrong").And.NotContain("Error ID");
        _logs.Entries.Should().BeEmpty();
    }

    private sealed class SessionExpiredChild : ComponentBase
    {
        protected override void OnParametersSet() => throw new SessionExpiredException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASessionThatHasEnded_IsSaidWithALinkToSignIn_AndIsNoError(bool compact)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("/bookshelves/favorites");

        IRenderedComponent<CanalaveErrorBoundary> cut = Render<CanalaveErrorBoundary>(p => p
            .Add(b => b.Compact, compact)
            .AddChildContent<SessionExpiredChild>());

        cut.Find("[role='alert']").TextContent.Should().Contain("Your session has expired");
        cut.Find("a").GetAttribute("href").Should().Be("/Account/Login?ReturnUrl=%2Fbookshelves%2Ffavorites");
        cut.Markup.Should().NotContain("Something went wrong").And.NotContain("This section hit an error");
        _logs.Entries.Should().BeEmpty();
    }

    [Fact]
    public void HealthyChild_RendersNormally_NoFallback()
    {
        IRenderedComponent<CanalaveErrorBoundary> cut = RenderBoundary(childThrows: false);

        cut.Markup.Should().Contain("child-content");
        cut.Markup.Should().NotContain("Try again");
        _logs.Entries.Should().BeEmpty();
    }

    [Fact]
    public void CompactFault_RendersOneLinerFallback()
    {
        IRenderedComponent<CanalaveErrorBoundary> cut = RenderBoundary(childThrows: true, compact: true);

        cut.Markup.Should().Contain("This section hit an error.");
    }

    [Fact]
    public void TryAgain_RecoversAndReRendersChild_WhenFaultCleared()
    {
        IRenderedComponent<CanalaveErrorBoundary> cut = RenderBoundary(childThrows: true);
        cut.Markup.Should().Contain("Try again");

        // Clear the fault condition, then user-gesture recover.
        cut.Render(p => p
            .AddChildContent<ThrowingChild>(c => c.Add(t => t.ShouldThrow, false)));
        cut.Find("button").Click();

        cut.Markup.Should().Contain("child-content");
        cut.Markup.Should().NotContain("Try again");
    }

    [Fact]
    public void Navigation_AutoRecoversAFaultedIsland()
    {
        IRenderedComponent<CanalaveErrorBoundary> cut = RenderBoundary(childThrows: true);
        cut.Markup.Should().Contain("Try again");

        // Fault condition gone (new page's content), then a navigation event lands.
        cut.Render(p => p
            .AddChildContent<ThrowingChild>(c => c.Add(t => t.ShouldThrow, false)));
        Services.GetRequiredService<NavigationManager>().NavigateTo("/somewhere-else");

        cut.Markup.Should().Contain("child-content");
        cut.Markup.Should().NotContain("Try again");
    }
}

/// <summary>Minimal capturing logger for render-tier tests (FakeLogger lives in the Unit tier).</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public sealed record Entry(LogLevel Level, string Message, Exception? Exception);

    public List<Entry> Entries { get; } = [];

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(Entries);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(List<Entry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => entries.Add(new Entry(logLevel, formatter(state, exception), exception));
    }
}
