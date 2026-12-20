using FieldSales.Tablet;
using FieldSales.Tablet.Core;
using FieldSales.Tablet.Components.Layout;
using FieldSales.Tablet.Components.Pages;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace FieldSales.Tablet.Components.Tests;

[Trait("Category", "Integration")]
public sealed partial class TabletSessionScreenTests
{
    [Fact]
    public async Task Should_HideTheWorkspaceAndSignOutAction_When_TheSessionEnds()
    {
        await using Screen screen = new(typeof(MainLayout));
        await screen.Open(new() { [nameof(MainLayout.Body)] = (RenderFragment)(b => b.AddContent(0, "Private shop details")) });
        Assert.Contains("Private shop details", screen.Renderer.Text(screen.Id));
        screen.Tablet.Enter = () => Task.FromResult(new TabletEntry(EntryScreen.SignIn, null, "Sign in") { SessionVersion = 1 });
        await screen.Renderer.Dispatcher.InvokeAsync(screen.Tablet.ChangeSession);
        Assert.DoesNotContain("Private shop details", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Skip to main content", screen.Renderer.Text(screen.Id));
        Assert.Empty(screen.Renderer.Buttons(screen.Id));
        Assert.Contains("/", screen.Navigation.Destinations);
    }

    [Fact] // WCAG 2.2 SC 2.4.1: Blazor routes a plain #main link, so the skip link moves focus itself.
    public async Task Should_SkipPastTheAppBarToTheMainContent_When_TheSkipLinkIsFollowed()
    {
        await using Screen screen = new(typeof(MainLayout));
        await screen.Open(new() { [nameof(MainLayout.Body)] = (RenderFragment)(b => b.AddContent(0, "Private shop details")) });

        string markup = screen.Renderer.Markup(screen.Id);
        Assert.StartsWith("<a class=\"skip-link\" href=\"#main\">Skip to main content</a><div class=\"app-bar\">", markup);
        Assert.Contains("<main id=\"main\" tabindex=\"-1\">Private shop details</main>", markup);

        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.ClickLink(screen.Id, "Skip to main content"));
        Assert.Equal(["main"], screen.JS.Focused);
    }

    [Fact]
    public async Task Should_IgnoreTheOldEntryResult_When_LogoutWinsAnOverlappingGuard()
    {
        TaskCompletionSource<TabletEntry> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using Screen screen = new(typeof(MainLayout));
        screen.Tablet.Enter = () => pending.Task;
        Task opening = screen.Open(new() { [nameof(MainLayout.Body)] = (RenderFragment)(b => b.AddContent(0, "Private shop details")) });
        await screen.Renderer.Dispatcher.InvokeAsync(() =>
        {
            screen.Tablet.Enter = () => Task.FromResult(new TabletEntry(EntryScreen.SignIn, null, "Sign in") { SessionVersion = 1 });
            screen.Tablet.ChangeSession();
        });
        pending.SetResult(new(EntryScreen.Home, "colm", ""));
        await opening;
        Assert.DoesNotContain("Private shop details", screen.Renderer.Text(screen.Id));
        Assert.Empty(screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_RequestOnlyTheObservedSessionToEnd_When_TheAppBarSignOutIsUsed()
    {
        await using Screen screen = new(typeof(MainLayout));
        long? requested = null;
        screen.Tablet.End = version =>
        {
            requested = version;
            screen.Tablet.Enter = () => Task.FromResult(new TabletEntry(EntryScreen.SignIn, null, "Sign in") { SessionVersion = 1 });
            screen.Tablet.ChangeSession();
            return Task.FromResult(true);
        };
        await screen.Open(new() { [nameof(MainLayout.Body)] = (RenderFragment)(b => b.AddContent(0, "Private shop details")) });
        await screen.Click("Sign out");
        Assert.Equal(0L, requested);
        Assert.DoesNotContain("Private shop details", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_NotNavigateOrRedisplayData_When_AnOldSyncCompletesAfterSessionChange()
    {
        TaskCompletionSource<SyncOutcome> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => pending.Task;
        await screen.Open(new());
        Task syncing = screen.Click("Sync now");
        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Tablet.SessionVersion++);
        pending.SetResult(new(SyncStatus.Completed, "Last synced 08:30", null));
        await syncing;
        Assert.Empty(screen.Navigation.Destinations);
        Assert.DoesNotContain("08:30", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_ShowTheUnsentCountWithWhatIsReady_When_WorkIsWaitingOnTheSyncScreen()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.ReadSummary = rep => rep == "colm" ? new UnsentSummary(4, 1, 2) : new UnsentSummary(0, 0, 0);
        await screen.Open(new());
        Assert.Contains("Unsent: 4 · 2 ready to send · 1 in progress", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_SayNothingAboutUnsentWork_When_NothingIsWaitingOnTheSyncScreen()
    {
        await using Screen screen = new(typeof(Sync));
        await screen.Open(new());
        Assert.DoesNotContain("Unsent", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_KeepSyncUsable_When_TheUnsentCountCannotBeRead()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.ReadSummary = _ => throw new IOException("The saved work could not be read.");
        await screen.Open(new());
        Assert.Contains("Sync now", screen.Renderer.Buttons(screen.Id));
        Assert.DoesNotContain("Unsent", screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_CancelPageWork_When_TheSyncScreenIsDisposed()
    {
        TaskCompletionSource<SyncOutcome> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using Screen screen = new(typeof(Sync));
        CancellationToken pageWork = default;
        screen.Tablet.SyncWork = (_, ct) => { pageWork = ct; return pending.Task; };
        await screen.Open(new());
        Task syncing = screen.Click("Sync now");
        await screen.Renderer.Dispatcher.InvokeAsync(() => screen.Renderer.Remove(screen.Id));
        Assert.True(pageWork.IsCancellationRequested);
        pending.SetResult(new(SyncStatus.Completed, "Last synced 08:30", null));
        await syncing;
        Assert.Empty(screen.Navigation.Destinations);
    }

    // WI-039 C1: "Sending 2 of 3" while items go, then the download.
    [Fact]
    public async Task Should_ShowSendingNOfTotal_When_UploadsAreInProgress()
    {
        TaskCompletionSource<SyncOutcome> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => pending.Task;
        await screen.Open(new());
        Task syncing = screen.Click("Sync now");
        await screen.Until(() => screen.Tablet.Progress is not null);

        screen.Tablet.Progress!.Report(new(2, 3));
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Sending 2 of 3…"));
        Assert.DoesNotContain("Downloading your day…", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("Sync now", screen.Renderer.Buttons(screen.Id));

        screen.Tablet.Progress.Report(UploadProgress.Finished);
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Downloading your day…"));
        Assert.DoesNotContain("Sending", screen.Renderer.Text(screen.Id));

        pending.SetResult(new(SyncStatus.Completed, "Last synced 07:42", null) { Upload = new(3, 3) });
        await syncing;
        Assert.Equal(["/home"], screen.Navigation.Destinations);
    }

    // Found on the Samsung: before the first report (session check, token) the screen read "Downloading your day…" first.
    [Theory]
    [InlineData(2, "Sending 1 of 2…", "Downloading your day…")]
    [InlineData(0, "Downloading your day…", "Sending")]
    public async Task Should_ShowWhatGoesFirst_When_SyncStartsBeforeAnyReport(int waiting, string shown, string notShown)
    {
        TaskCompletionSource<SyncOutcome> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.CountWaiting = rep => rep == "colm" ? waiting : 0;
        screen.Tablet.SyncWork = (_, _) => pending.Task;
        await screen.Open(new());
        Task syncing = screen.Click("Sync now");

        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains(shown));
        Assert.DoesNotContain(notShown, screen.Renderer.Text(screen.Id));

        pending.SetResult(new(SyncStatus.Completed, "Last synced 07:42", null) { Upload = new(waiting, waiting) });
        await syncing;
    }

    // WI-040 C1: a poor connection is said once, whether or not the day then downloaded, and the rep stays on Sync to read it.
    [Theory]
    [InlineData(SyncStatus.NoConnection)]
    [InlineData(SyncStatus.Completed)]
    public async Task Should_ShowTheCauseOnce_When_SomeItemsWereNotSent(SyncStatus status)
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(status,
            status == SyncStatus.Completed ? "Last synced 17:05" : SyncMessages.NoConnection, null) { Upload = new(3, 1, UploadStop.ConnectionLost) });
        await screen.Open(new());

        await screen.Click("Sync now");

        Assert.Empty(screen.Navigation.Destinations);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "2 items not sent — poor connection\\. They'll send next Sync\\."));
        Assert.DoesNotContain(SyncMessages.NoConnection, text);
        Assert.Contains("Sync now", screen.Renderer.Buttons(screen.Id));
    }

    // WI-040 C2: an expired sign-in offers Sign in in place of Sync now, and says how many items are waiting for it.
    [Fact]
    public async Task Should_ShowSignInInsteadOfSyncNow_When_SyncNeedsSignInAgain()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null)
            { Upload = new(3, 0, UploadStop.SignInRequired) });
        await screen.Open(new());

        await screen.Click("Sync now");

        Assert.Empty(screen.Navigation.Destinations);
        Assert.Contains("Sign in again to send 3 items", screen.Renderer.Text(screen.Id));
        Assert.Contains("Sign in", screen.Renderer.Buttons(screen.Id));
        Assert.DoesNotContain("Sync now", screen.Renderer.Buttons(screen.Id));
    }

    // WI-040 C3: Sign in starts the connected sign-in once and shows what it says. Signing in doesn't start a Sync (WI-041 resumes it).
    [Fact]
    public async Task Should_StartTheConnectedSignInAndShowItsAnswer_When_ITapSignIn()
    {
        TaskCompletionSource<SignInAnswer> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int syncs = 0, signIns = 0;
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) =>
        {
            syncs++;
            return Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null) { Upload = new(3, 0, UploadStop.SignInRequired) });
        };
        screen.Tablet.SignIn = () => { signIns++; return answer.Task; };
        await screen.Open(new());
        await screen.Click("Sync now");

        Task signingIn = screen.Click("Sign in");
        Task again = screen.Click("Sign in"); // A second tap while the browser is open starts nothing more.
        screen.Tablet.Resume(); // Coming back from the browser resumes the app, which reloads the page.
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Last synced 07:42"));
        answer.SetResult(new(null, "Sign-in needs a connection. Try again when you have signal."));
        await Task.WhenAll(signingIn, again);

        Assert.Equal((1, 1), (signIns, syncs));
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Sign-in needs a connection. Try again when you have signal.", text);
        Assert.Contains("Sign in again to send 3 items", text);
        Assert.Contains("Sign in", screen.Renderer.Buttons(screen.Id));
    }

    // WI-040 C4: when the work went but the day didn't download, the rep reads both, and no claim that saved work is unchanged.
    [Fact]
    public async Task Should_ShowWhatWasSent_When_TheDayDidNotDownload()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(SyncStatus.NoConnection, SyncMessages.NoConnection, null) { Upload = new(3, 3) });
        await screen.Open(new());

        await screen.Click("Sync now");

        Assert.Empty(screen.Navigation.Destinations);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("3 items sent.", text);
        Assert.Contains("Your day didn't download — no connection.", text);
        Assert.DoesNotContain(SyncMessages.NoConnection, text);
        Assert.Contains("Sync now", screen.Renderer.Buttons(screen.Id));
    }

    // WI-040, found on the Samsung: returning from the sign-in browser rebuilds the page. The new page shows the same sentence and
    // Sign in, and the answer of the sign-in the old page started.
    [Fact]
    public async Task Should_KeepTheSignInStateAndShowTheAnswer_When_ThePageIsRebuiltDuringSignIn()
    {
        TaskCompletionSource<SignInAnswer> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null)
            { Upload = new(2, 0, UploadStop.SignInRequired) });
        screen.Tablet.SignIn = () => answer.Task;
        await screen.Open(new());
        await screen.Click("Sync now");
        Task signingIn = screen.Click("Sign in");

        await screen.Rebuild();

        Assert.Contains("Sign in again to send 2 items", screen.Renderer.Text(screen.Id));
        Assert.Contains("Sign in", screen.Renderer.Buttons(screen.Id));
        answer.SetResult(new(null, "Sign-in needs a connection. Try again when you have signal."));
        await signingIn;
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Sign-in needs a connection. Try again when you have signal."));
        Assert.DoesNotContain("Sync now", screen.Renderer.Buttons(screen.Id));
    }

    // A sign-in that succeeds starts a new session, and the page it reopens says nothing about the old one.
    [Fact]
    public async Task Should_StartWithSyncNow_When_TheSessionChangedSinceTheNotice()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null)
            { Upload = new(2, 0, UploadStop.SignInRequired) });
        await screen.Open(new());
        await screen.Click("Sync now");

        screen.Tablet.ChangeSession();
        await screen.Rebuild();

        Assert.DoesNotContain("Sign in again", screen.Renderer.Text(screen.Id));
        Assert.Contains("Sync now", screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_ForgetTheNotice_When_IGoBackToHome()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.Home = new("Last synced 07:42", [new(Guid.NewGuid(), "Swords Shop", "Swords", "Swords Pharmacy")]);
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(SyncStatus.Completed, "Last synced 17:05", null)
            { Upload = new(3, 1, UploadStop.ConnectionLost) });
        await screen.Open(new());
        await screen.Click("Sync now");
        await screen.Rebuild();
        Assert.Contains("2 items not sent — poor connection.", screen.Renderer.Text(screen.Id)); // Kept across a rebuild.

        await screen.Click("Back to Home");
        await screen.Rebuild();

        Assert.DoesNotContain("not sent", screen.Renderer.Text(screen.Id));
    }

    // WI-041 C4 (T1.3): Sync is deliberate. Signal returning, the app resuming, the page being rebuilt or a new session on its own
    // never starts one.
    [Fact]
    public async Task Should_NotStartASync_When_SignalReturnsOrTheAppResumes()
    {
        int syncs = 0;
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) =>
        {
            syncs++;
            return Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null) { Upload = new(3, 0, UploadStop.SignInRequired) });
        };
        await screen.Open(new());
        await screen.Click("Sync now");

        screen.Tablet.Connected = false;
        screen.Tablet.Resume();
        screen.Tablet.Connected = true;
        screen.Tablet.Resume();
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains("Last synced 07:42"));
        await screen.Rebuild();
        screen.Tablet.ChangeSession();
        await screen.Rebuild();

        Assert.Equal(1, syncs);
        Assert.Contains("Sync now", screen.Renderer.Buttons(screen.Id));
    }

    // WI-041 C1 (US-004 S2): a successful sign-in as the same rep resumes the Sync the rep started, once. The answer can reach the
    // app before the layout rebuilds the page, while no page is open, or after the new page has opened.
    [Theory]
    [InlineData("before")]
    [InlineData("between")]
    [InlineData("after")]
    public async Task Should_ResumeTheSyncOnce_When_SignInSucceedsForTheSameRep(string answerArrives)
    {
        TaskCompletionSource<SignInAnswer> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int syncs = 0;
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(++syncs == 1
            ? new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null) { Upload = new(3, 0, UploadStop.SignInRequired) }
            : new SyncOutcome(SyncStatus.Completed, "Last synced 09:15", null) { Upload = new(3, 3) });
        screen.Tablet.SignIn = () => answer.Task;
        await screen.Open(new());
        await screen.Click("Sync now");
        Task signingIn = screen.Click("Sign in");

        screen.Tablet.ChangeSession(); // The sign-in completed and started a new session for the same rep.
        if (answerArrives != "before") await screen.Close();
        if (answerArrives == "after") await screen.Reopen();
        answer.SetResult(new("colm", null));
        await signingIn;
        if (answerArrives == "before") await screen.Rebuild();
        if (answerArrives == "between") await screen.Reopen();

        await screen.Until(() => screen.Navigation.Destinations.Contains("/home")); // Everything went, so the rep lands on Home.
        await screen.Rebuild();
        Assert.Equal(2, syncs); // The tap, then the one resume; a later page doesn't resume again.
    }

    // WI-041 C2 (US-004 S3): a failed or cancelled sign-in resumes nothing; the sentence, Sign in and the count stay.
    [Theory]
    [InlineData("Sign-in needs a connection. Try again when you have signal.")]
    [InlineData(null)]
    public async Task Should_NotResume_When_SignInFailsOrIsCancelled(string? problem)
    {
        int syncs = 0;
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.ReadSummary = _ => new UnsentSummary(3, 0, 1);
        screen.Tablet.SyncWork = (_, _) =>
        {
            syncs++;
            return Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null) { Upload = new(3, 0, UploadStop.SignInRequired) });
        };
        screen.Tablet.SignIn = () => Task.FromResult(new SignInAnswer(null, problem));
        await screen.Open(new());
        await screen.Click("Sync now");

        await screen.Click("Sign in");
        await screen.Rebuild(); // Back from the browser.

        Assert.Equal(1, syncs);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Sign in again to send 3 items", text);
        Assert.Contains("Unsent: 3", text);
        Assert.Contains("Sign in", screen.Renderer.Buttons(screen.Id));
    }

    // WI-041 C3: another rep signing in on this tablet doesn't send the first rep's Sync.
    [Fact]
    public async Task Should_NotResume_When_AnotherRepSignsIn()
    {
        int syncs = 0;
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) =>
        {
            syncs++;
            return Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null) { Upload = new(3, 0, UploadStop.SignInRequired) });
        };
        screen.Tablet.SignIn = () => { screen.Tablet.ChangeSession(); return Task.FromResult(new SignInAnswer("aoife", null)); };
        await screen.Open(new());
        await screen.Click("Sync now");

        await screen.Click("Sign in");
        await screen.Rebuild();

        Assert.Equal(1, syncs);
    }

    // WI-041 C5 (US-004 S3): without signal, Sign in explains that a connection is needed instead of opening the browser, and the
    // explanation survives the page being rebuilt. Nothing else changes.
    [Fact]
    public async Task Should_ExplainThatSignInNeedsAConnection_When_ITapSignInWithoutSignal()
    {
        int signIns = 0;
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.ReadSummary = _ => new UnsentSummary(3, 0, 1);
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null)
            { Upload = new(3, 0, UploadStop.SignInRequired) });
        screen.Tablet.SignIn = () => { signIns++; return Task.FromResult(new SignInAnswer(null, null)); };
        await screen.Open(new());
        await screen.Click("Sync now");
        screen.Tablet.Connected = false;

        await screen.Click("Sign in");
        await screen.Rebuild();

        Assert.Equal(0, signIns);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("Sign-in needs a connection. Try again when you have signal.", text);
        Assert.Contains("Sign in again to send 3 items", text);
        Assert.Contains("Unsent: 3", text);
        Assert.Contains("Sign in", screen.Renderer.Buttons(screen.Id));
    }

    // WI-041 C6 (I-03): the rep is told that signing in carries on with this Sync.
    [Fact]
    public async Task Should_SayThisSyncResumesAfterSignIn_When_SyncNeedsSignInAgain()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(SyncStatus.SignInRequired, SyncMessages.SignInRequired, null)
            { Upload = new(3, 0, UploadStop.SignInRequired) });
        await screen.Open(new());
        Assert.DoesNotContain("resumes automatically", screen.Renderer.Text(screen.Id));

        await screen.Click("Sync now");

        Assert.Contains("After sign-in, this Sync resumes automatically.", screen.Renderer.Text(screen.Id));
    }

    // WI-041 C7: a resume belongs to the session the sign-in started; a later session (after a sign-out) never picks it up.
    [Fact]
    public async Task Should_NotResume_When_TheResumeWasForAnEarlierSession()
    {
        int syncs = 0;
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => { syncs++; return Task.FromResult(new SyncOutcome(SyncStatus.Completed, "Last synced 09:15", null)); };
        screen.Tablet.SyncNotices.RequestResume("colm", screen.Tablet.SessionVersion);
        screen.Tablet.ChangeSession(); // Signed out, then in again.

        await screen.Open(new());

        Assert.Equal(0, syncs);
        Assert.Contains("Sync now", screen.Renderer.Buttons(screen.Id));
    }

    // WI-039 C2: the rep stays on Sync to see what didn't go; Home only when everything went.
    [Theory]
    [InlineData(SyncStatus.Completed, 3, 1, "2 items not sent. They'll send next Sync.", null)]
    [InlineData(SyncStatus.Completed, 2, 1, "1 item not sent. It'll send next Sync.", null)]
    [InlineData(SyncStatus.NoConnection, 2, 0, "2 items not sent. They'll send next Sync.", SyncMessages.NoConnection)]
    public async Task Should_StayOnSyncWithTheNotSentCount_When_SomeItemsWereNotSent(SyncStatus status, int total, int sent,
        string notSent, string? problem)
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(status, status == SyncStatus.Completed ? "Last synced 07:42" : problem!, null)
            { Upload = new(total, sent) });
        await screen.Open(new());

        await screen.Click("Sync now");

        Assert.Empty(screen.Navigation.Destinations);
        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains(notSent, text);
        if (problem is null) Assert.DoesNotContain(SyncMessages.NoConnection, text);
        else Assert.Contains(problem, text);
        Assert.Contains("Sync now", screen.Renderer.Buttons(screen.Id));
    }

    [Fact]
    public async Task Should_GoHome_When_EverythingWasSent()
    {
        await using Screen screen = new(typeof(Sync));
        screen.Tablet.SyncWork = (_, _) => Task.FromResult(new SyncOutcome(SyncStatus.Completed, "Last synced 07:42", null) { Upload = new(3, 3) });
        await screen.Open(new());

        await screen.Click("Sync now");

        Assert.Equal(["/home"], screen.Navigation.Destinations);
        Assert.DoesNotContain("not sent", screen.Renderer.Text(screen.Id));
    }

    private sealed class Screen : IAsyncDisposable
    {
        private readonly ServiceProvider services;
        public TabletApp Tablet { get; } = new();
        public TabletTestNavigation Navigation { get; } = new();
        public TabletTestRenderer Renderer { get; }
        public DialogJsRuntime JS { get; } = new();
        public int Id { get; private set; }
        private readonly Type component;
        public Screen(Type component)
        {
            this.component = component;
            services = new ServiceCollection().AddLogging().AddSingleton(Tablet)
                .AddSingleton<NavigationManager>(Navigation).AddSingleton<IJSRuntime>(JS).BuildServiceProvider();
            Renderer = new(services, services.GetRequiredService<ILoggerFactory>());
            Id = Renderer.Attach(component);
        }
        /// <summary>What the layout does on every resume: the page is removed and a new one opens in its place.</summary>
        public async Task Rebuild()
        {
            await Close();
            await Reopen();
        }
        public Task Close() => Renderer.Dispatcher.InvokeAsync(() => Renderer.Remove(Id));
        // A rebuilt page gets the same route parameters as the page it replaces.
        public Task Reopen()
        {
            Id = Renderer.Attach(component);
            return Open(opened);
        }
        private Dictionary<string, object?> opened = [];
        public Task Open(Dictionary<string, object?> parameters)
        {
            opened = parameters;
            return Renderer.Dispatcher.InvokeAsync(() => Renderer.Open(Id, parameters));
        }
        public Task Click(string text) => Renderer.Dispatcher.InvokeAsync(() => Renderer.Click(Id, text));
        public Task ClickLabelled(string label) => Renderer.Dispatcher.InvokeAsync(() => Renderer.ClickLabelled(Id, label));
        public Task ClickContaining(string text) => Renderer.Dispatcher.InvokeAsync(() => Renderer.ClickContaining(Id, text));
        public Task ClickLink(string text) => Renderer.Dispatcher.InvokeAsync(() => Renderer.ClickLink(Id, text));
        public Task Type(string elementId, string text) => Renderer.Dispatcher.InvokeAsync(() => Renderer.Type(Id, elementId, text));
        public Task Until(Func<bool> predicate) => Renderer.UntilAsync(predicate);
        public async ValueTask DisposeAsync()
        {
            try
            {
                await Renderer.DisposeAsync();
            }
            finally
            {
                await services.DisposeAsync();
            }
        }
    }
}
