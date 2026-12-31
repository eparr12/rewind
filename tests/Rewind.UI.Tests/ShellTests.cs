using System.Reflection;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Rewind.Core;
using Rewind.Core.Catalog;
using Rewind.Core.Checkout;
using Rewind.Core.CloseOut;
using Rewind.Core.Concessions;
using Rewind.Core.Data;
using Rewind.Core.Devices;
using Rewind.Core.Intake;
using Rewind.Core.Labels;
using Rewind.Core.LateFees;
using Rewind.Core.Members;
using Rewind.Core.Metadata;
using Rewind.Core.Returns;
using Rewind.Core.Shelves;
using Rewind.Core.Sounds;
using Rewind.UI.Dialogs;
using Rewind.UI.Errors;
using Rewind.UI.Screens;

namespace Rewind.UI.Tests;

public sealed class ShellTests : BunitContext
{
    // The error dialog, for a crash anywhere but Checkout (OBS-5).
    private const string GoesBackToCheckout =
        "This program has performed an illegal operation and will go back to Checkout.\n\nIf the problem persists, tell the Store Manager.";

    private readonly DialogService _dialogs;
    private readonly ScannerHub _scanner;
    private readonly ErrorHub _errors;
    private readonly FakeSoundPlayer _sounds = new();
    private readonly FakeBarcodeTitles _titles = new();
    private readonly FakeMovieIntake _intake = new();
    private readonly FakeMemberRoster _roster = new();
    private readonly FakeCheckoutCounter _counter = new();
    private readonly FakeConcessionBar _bar = new();
    private readonly FakeReturnDesk _desk = new();
    private readonly FakeCloseOutRegister _closeOut = new();
    private readonly FakeCatalogSearch _catalog = new();
    private readonly FakeDisplayShelves _shelves = new();
    private readonly FakeWatchHistory _history = new();
    private readonly ListLogger<Shell> _shellLog = new();
    private readonly ListLogger<ErrorHub> _errorLog = new();
    private readonly CountingBoundaryLogger _boundaryLog = new();

    public ShellTests()
    {
        var scanner = new ScannerHub(_sounds, NullLogger<ScannerHub>.Instance);
        _scanner = scanner;
        _dialogs = new DialogService(_sounds);
        _errors = new ErrorHub(_errorLog);

        // The services the shell and its children use, wired as Program.cs wires them.
        Services.AddSingleton(scanner);
        Services.AddSingleton<IScanner>(scanner);
        Services.AddSingleton(_dialogs);
        Services.AddSingleton(_errors);
        Services.AddSingleton<ILogger<Shell>>(_shellLog);
        Services.AddSingleton<IErrorBoundaryLogger>(_boundaryLog);
        Services.AddSingleton<ISoundPlayer>(_sounds);
        Services.AddSingleton<IHostApplicationLifetime>(new FakeApplicationLifetime());
        Services.AddSingleton<IMovieIntake>(_intake);
        Services.AddSingleton<IBarcodeTitles>(_titles);
        Services.AddSingleton<ILabelSheets>(new FakeLabelSheets());
        Services.AddSingleton<IMemberRoster>(_roster);
        Services.AddSingleton<IConcessionBar>(_bar);
        Services.AddSingleton<ILastBackup>(new FakeLastBackup());
        Services.AddSingleton<ILastNasCopy>(new FakeLastNasCopy());
        Services.AddSingleton<ICheckoutCounter>(_counter);
        Services.AddSingleton<IReturnDesk>(_desk);
        Services.AddSingleton<ICloseOutRegister>(_closeOut);
        Services.AddSingleton<ICatalogSearch>(_catalog);
        Services.AddSingleton<IDisplayShelves>(_shelves);
        Services.AddSingleton<IWatchHistory>(_history);
        Services.AddSingleton<TimeProvider>(new FakeTimeProvider()); // a spin's titles would take four real seconds (TEST-4)
        Services.AddSingleton(Options.Create(new RewindPaths()));

        // On its first render, the shell imports keyboard.js and starts its F-key listener, and
        // a dialog that closes hands the focus back through it (UI-3).
        var keyboard = JSInterop.SetupModule("./_content/Rewind.UI/js/keyboard.js");
        keyboard.SetupVoid("start", _ => true).SetVoidResult();
        keyboard.SetupVoid("restoreFocus").SetVoidResult();
    }

    [Fact]
    public async Task OnFunctionKey_F2_OpensReturn()
    {
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        Assert.True(cut.HasComponent<Return>());
        Assert.Equal("F2 Return", cut.Find("[role=tab][aria-selected=true]").TextContent);
    }

    [Fact]
    public async Task OnFunctionKey_F3_OpensAskTheClerk()
    {
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));

        Assert.True(cut.HasComponent<AskTheClerk>());
        Assert.Equal("F3 Ask the Clerk", cut.Find("[role=tab][aria-selected=true]").TextContent);
    }

    // ADR-0012: a case is back at its scan, so leaving Who watched? loses only the answer. F2 then opens a new
    // Return, and the case's next scan asks again.
    [Fact]
    public async Task OnFunctionKey_F1WhileWhoWatchedIsOpen_AsksAgainAtTheCasesNextScan()
    {
        var dad = new MemberRow(7, "Dad", "MEM-001", IsActive: true);
        _desk.Rentals["RV-00042"] = new ReturnedRental(5, "RV-00042", "Halloween", 1978, "Dad", DateTime.UnixEpoch, [dad]);
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));
        await cut.InvokeAsync(() => _scanner.Receive("RV-00042"));
        Assert.Single(cut.FindAll(".who-watched"));

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));
        await cut.InvokeAsync(() => _scanner.Receive("RV-00042"));

        Assert.Empty(_desk.Logs);
        Assert.Equal("RV-00042 was already back on the shelf.", cut.Find(".return-last").TextContent);
        Assert.Single(cut.FindAll(".who-watched"));
    }

    [Fact]
    public async Task OnFunctionKey_DialogOpen_StaysOnCheckout()
    {
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => { _ = _dialogs.ShowAsync(new Dialog(Store.Name, "Due back tonight.")); });

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        Assert.True(cut.HasComponent<Checkout>());
    }

    // SEC-6: BlazorWebView opens the default browser for a middle-click on an href link, and
    // MainForm can't stop it, so no screen may have one.
    [Theory]
    [InlineData("F1")]
    [InlineData("F2")]
    [InlineData("F3")]
    [InlineData("F4")]
    [InlineData("F5")]
    public async Task OnFunctionKey_AnyScreen_HasNoHrefLinks(string key)
    {
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey(key));

        Assert.Empty(cut.FindAll("a[href]"));
    }

    // A screen that throws as it opens shows the error dialog instead, and the other screen tests
    // here would still pass on the error's markup.
    [Theory]
    [InlineData("F1")]
    [InlineData("F2")]
    [InlineData("F3")]
    [InlineData("F4")]
    [InlineData("F5")]
    public async Task OnFunctionKey_AnyScreen_OpensWithoutAnError(string key)
    {
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey(key));

        Assert.Null(_dialogs.Current);
    }

    [Fact]
    public void Render_Tabs_AreAllTabStops()
    {
        var cut = Render<Shell>();

        var tabStops = cut.FindAll("[role=tab] a").Count(tab => tab.GetAttribute("tabindex") == "0");

        Assert.Equal(5, tabStops);
    }

    [Fact]
    public async Task KeyDown_EnterOnATab_OpensItsScreen()
    {
        var cut = Render<Shell>();
        var returnTab = cut.FindAll("[role=tab] a").Single(tab => tab.TextContent == "F2 Return");

        await returnTab.KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Assert.True(cut.HasComponent<Return>());
    }

    // UI-6: a screen that throws is caught by its ErrorBoundary, which shows the error dialog.
    [Fact]
    public async Task OnFunctionKey_ScreenThrows_ShowsErrorDialog()
    {
        ComponentFactories.Add<Return, ThrowingComponent>();
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        Assert.Equal(DialogIcon.Error, _dialogs.Current?.Icon);
    }

    // UI-11: a scan is handled away from Blazor's own events, so what it throws is passed to the
    // screen's ErrorBoundary rather than lost with the task nobody awaits.
    [Fact]
    public async Task Receive_IntakeThrowsOnTheScan_ShowsErrorDialog()
    {
        _titles.Lookup = Task.FromException<BarcodeTitle>(new InvalidOperationException("Something unexpected"));
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F4"));

        _scanner.Receive("032429258373");

        cut.WaitForAssertion(() => Assert.Equal(DialogIcon.Error, _dialogs.Current?.Icon));
    }

    // UI-6, OBS-5: Intake counts the cases on the shelf as it opens (Build Plan 2.6), so a database
    // Rewind can't read fails it at F4, with the error dialog and then Checkout, not at the first scan.
    [Fact]
    public async Task OnFunctionKey_IntakeCantCountTheShelf_ShowsErrorDialogThenCheckout()
    {
        _intake.OnShelf = Task.FromException<int>(new InvalidOperationException("Something unexpected"));
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F4"));
        cut.WaitForAssertion(() => Assert.Equal(DialogIcon.Error, _dialogs.Current?.Icon));

        await cut.InvokeAsync(() => _dialogs.Close(ok: true));

        cut.WaitForAssertion(() => Assert.True(cut.HasComponent<Checkout>()));
    }

    [Fact]
    public async Task CloseErrorDialog_ReturnCrashed_OpensCheckout()
    {
        ComponentFactories.Add<Return, ThrowingComponent>();
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        await cut.InvokeAsync(() => _dialogs.Close(ok: true));

        cut.WaitForAssertion(() => Assert.True(cut.HasComponent<Checkout>()));
        Assert.Equal("F1 Checkout", cut.Find("[role=tab][aria-selected=true]").TextContent);
    }

    // Going back to a Checkout that crashes as it opens would bring the error dialog straight
    // back, and the dialog blocks the F-keys, so the clerk could never get away from it.
    [Fact]
    public async Task CloseErrorDialog_CheckoutCrashed_LeavesCheckoutClosed()
    {
        ComponentFactories.Add<Checkout, ThrowingComponent>();
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => _dialogs.Close(ok: true));

        cut.WaitForAssertion(() =>
            Assert.Contains("Checkout closed after an error", cut.Find("[role=tabpanel]").TextContent, StringComparison.Ordinal));
        Assert.Null(_dialogs.Current);
    }

    [Fact]
    public async Task OnFunctionKey_AfterCheckoutCrashed_OpensTheScreen()
    {
        ComponentFactories.Add<Checkout, ThrowingComponent>();
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => _dialogs.Close(ok: true));
        cut.WaitForAssertion(() =>
            Assert.Contains("Checkout closed after an error", cut.Find("[role=tabpanel]").TextContent, StringComparison.Ordinal));

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F5"));

        Assert.True(cut.HasComponent<StoreManager>());
    }

    // A sale lives in Checkout's own fields (ADR-0003), and an error from outside the screen ends on
    // Checkout, so that must leave the Checkout on screen in place, not start another.
    [Fact]
    public async Task CloseErrorDialog_WinFormsErrorOverCheckout_KeepsTheSameCheckout()
    {
        var cut = Render<Shell>();
        var checkout = cut.FindComponent<Checkout>().Instance;
        await cut.InvokeAsync(() => _errors.Report(new InvalidOperationException("Test crash")));

        await CloseDialogAsync(cut);

        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    [Fact]
    public async Task CloseErrorDialog_ErrorFromAComponentOverCheckout_KeepsTheSameCheckout()
    {
        var cut = Render<Shell>();
        var checkout = cut.FindComponent<Checkout>().Instance;
        await cut.InvokeAsync(() => _errors.ReportFromComponent(nameof(Intake), new InvalidOperationException("Test crash")));

        await CloseDialogAsync(cut);

        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    [Fact]
    public async Task OnFunctionKey_F1OnCheckout_KeepsTheSameCheckout()
    {
        var cut = Render<Shell>();
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // Leaving Checkout is what drops a sale, as Intake drops a case (ADR-0005).
    [Fact]
    public async Task OnFunctionKey_LeavingCheckoutAndComingBack_OpensAnotherCheckout()
    {
        var cut = Render<Shell>();
        var checkout = cut.FindComponent<Checkout>().Instance;
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        Assert.NotSame(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // #48's reason, with a sale on the screen: the error isn't Checkout's, so the bill stays as it was.
    [Fact]
    public async Task CloseErrorDialog_ErrorReportedOverASale_KeepsTheSale()
    {
        var cut = await RenderWithASaleAsync();
        await cut.InvokeAsync(() => _errors.Report(new InvalidOperationException("Test crash")));

        await CloseDialogAsync(cut);

        Assert.Equal(["RV-00042 · Halloween (1978) · $2.00"], cut.FindAll(".checkout-ticket li").Select(line => line.TextContent));
    }

    [Fact]
    public async Task OnFunctionKey_LeavingASaleAndComingBack_DropsTheSale()
    {
        var cut = await RenderWithASaleAsync();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        Assert.Empty(cut.FindAll(".checkout-member"));
        Assert.Equal("Scan a member card to start a rental.", cut.Find(".checkout-prompt").TextContent);
    }

    // A crash inside Checkout costs the open sale, and the transaction means none of it was saved. F1 starts over.
    [Fact]
    public async Task OnFunctionKey_F1AfterASaveFailed_OpensAnEmptyCheckout()
    {
        var cut = await RenderWithASaleAsync();
        _counter.Completing = Task.FromException<SaleResult>(new InvalidOperationException("The save failed."));
        await cut.Find("#checkout-cash").InputAsync("10");
        var submit = cut.Find(".checkout-cash").SubmitAsync();
        await CloseDialogAsync(cut);
        await submit;

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        Assert.Equal("Scan a member card to start a rental.", cut.Find(".checkout-prompt").TextContent);
    }

    // UI-6, OBS-5: Checkout reads the snacks as it opens, so a database Rewind can't read fails it there, with the
    // error dialog and then the panel that says how to carry on.
    [Fact]
    public async Task Render_CheckoutCantReadTheSnacks_ShowsErrorDialogThenClosesCheckout()
    {
        _bar.Listing = Task.FromException<IReadOnlyList<ConcessionRow>>(new InvalidOperationException("The read failed."));
        var cut = Render<Shell>();
        cut.WaitForAssertion(() => Assert.Equal(DialogIcon.Error, _dialogs.Current?.Icon));

        await CloseDialogAsync(cut);

        Assert.Contains("Checkout closed after an error", cut.Find("[role=tabpanel]").TextContent, StringComparison.Ordinal);
    }

    // The bar starts listening before any screen does, whichever way the clerk got here, so its lookup hears the
    // card first. On the register SQLite answers at once, so a database that's failing has the error dialog up
    // before Checkout hears the scan, and Checkout ignores it, as it does under any dialog. That's one error, and
    // after OK the clerk has the Checkout they had, with Start never asked.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Receive_BarsLookupFailsOnACard_LeavesCheckoutIgnoringTheScan(bool leftAndCameBack)
    {
        _roster.Finding = Task.FromException<MemberRow?>(new InvalidOperationException("The lookup failed."));
        var cut = Render<Shell>();
        if (leftAndCameBack)
        {
            await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));
            await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        }

        var checkout = cut.FindComponent<Checkout>().Instance;
        await cut.InvokeAsync(() => _scanner.Receive("MEM-001"));

        await CloseDialogAsync(cut);

        Assert.Empty(_counter.Cards);
        Assert.Null(_dialogs.Current);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // Lookups that really wait could both be out when the database fails, and fail in either order. With the bar's
    // first, Checkout's dialog replaces it, which is #61's sequence, and that stays open. Either way, one OK leaves
    // the clerk a Checkout and working F-keys.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Receive_BarAndStartBothFailOnACard_LeavesCheckoutAndTheFKeysWorking(bool barFailsFirst)
    {
        var lookup = new TaskCompletionSource<MemberRow?>();
        var start = new TaskCompletionSource<SaleStart>();
        _roster.Finding = lookup.Task;
        _counter.Starting = start.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => _scanner.Receive("MEM-001"));
        Action failLookup = () => lookup.SetException(new InvalidOperationException("The lookup failed."));
        Action failStart = () => start.SetException(new InvalidOperationException("The start failed."));
        await cut.InvokeAsync(barFailsFirst ? failLookup : failStart);
        await cut.InvokeAsync(barFailsFirst ? failStart : failLookup);

        await CloseDialogAsync(cut);
        await cut.InvokeAsync(() => { }); // queued behind the second CrashNotice's closing

        Assert.Null(_dialogs.Current);
        Assert.True(cut.HasComponent<Checkout>());
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));
        Assert.True(cut.HasComponent<Return>());
    }

    // What the bar throws closes the bar and nothing else, so it can't cost the clerk a sale. App's
    // ErrorBoundary, the next one up, would replace the whole shell.
    [Fact]
    public async Task Click_StatusBarThrows_ShowsOneLineInItsPlace()
    {
        ComponentFactories.Add<StatusBar, ThrowsOnClick>();
        var cut = Render<Shell>();

        await cut.Find("button.throws").ClickAsync(new MouseEventArgs());

        Assert.Equal(["Status bar closed after an error. Tell the Store Manager."], cut.FindAll(".status-bar-field").Select(field => field.TextContent));
    }

    [Fact]
    public async Task Click_StatusBarThrows_ShowsErrorDialog()
    {
        ComponentFactories.Add<StatusBar, ThrowsOnClick>();
        var cut = Render<Shell>();

        await cut.Find("button.throws").ClickAsync(new MouseEventArgs());

        Assert.Equal(DialogIcon.Error, _dialogs.Current?.Icon);
    }

    // OBS-3, OBS-4: one line, naming the bar, and none from ErrorBoundary's own logger.
    [Fact]
    public async Task Click_StatusBarThrows_LogsItOnce()
    {
        ComponentFactories.Add<StatusBar, ThrowsOnClick>();
        var cut = Render<Shell>();

        await cut.Find("button.throws").ClickAsync(new MouseEventArgs());

        Assert.Equal(["Unhandled exception from StatusBar; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
    }

    [Fact]
    public async Task CloseErrorDialog_StatusBarCrashed_KeepsTheSameCheckout()
    {
        ComponentFactories.Add<StatusBar, ThrowsOnClick>();
        var cut = Render<Shell>();
        var checkout = cut.FindComponent<Checkout>().Instance;
        await cut.Find("button.throws").ClickAsync(new MouseEventArgs());

        await CloseDialogAsync(cut);

        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // OBS-5: recovery never reopens what just crashed, so a bar that can't draw doesn't bring the error
    // dialog back at each F-key, as a screen's boundary does when it's the screen the clerk asked for.
    [Fact]
    public async Task OnFunctionKey_AfterStatusBarCrashed_LeavesItClosed()
    {
        ComponentFactories.Add<StatusBar, ThrowsOnClick>();
        var cut = Render<Shell>();
        await cut.Find("button.throws").ClickAsync(new MouseEventArgs());
        await CloseDialogAsync(cut);

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        Assert.Empty(cut.FindAll("button.throws"));
    }

    // The real bar, and what #48 feared: a status it can't draw. StateHasChanged only queues the drawing,
    // so nothing in the bar could catch this, and Blazor hands it to the nearest ErrorBoundary.
    [Fact]
    public async Task StatusChanged_BarCantDrawTheStatus_ShowsOneLineInItsPlace()
    {
        var scanner = new FakeScanner();
        Services.AddSingleton<IScanner>(scanner);
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => scanner.SetStatusThatFails(new InvalidOperationException("Test crash")));

        Assert.Equal(["Status bar closed after an error. Tell the Store Manager."], cut.FindAll(".status-bar-field").Select(field => field.TextContent));
    }

    // A failed lookup isn't the bar failing, so it stays open, still saying what was scanned, and the next
    // scan looks again.
    [Fact]
    public async Task Receive_StatusBarLookupFails_LeavesTheBarOpen()
    {
        _roster.Finding = Task.FromException<MemberRow?>(new InvalidOperationException("The lookup failed."));
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => _scanner.Receive("MEM-001"));

        Assert.Equal("MEM-001 · Member card", cut.Find(".status-bar-field").TextContent);
    }

    // OBS-3: a line for each screen change, so the lines around an error say where the clerk was.
    [Fact]
    public async Task OnFunctionKey_AnotherScreen_LogsItOpening()
    {
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        Assert.Equal([(LogLevel.Information, "Opened Return", (Exception?)null)], _shellLog.Entries);
    }

    [Fact]
    public async Task KeyDown_EnterOnATab_LogsItOpening()
    {
        var cut = Render<Shell>();
        var returnTab = cut.FindAll("[role=tab] a").Single(tab => tab.TextContent == "F2 Return");

        await returnTab.KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(["Opened Return"], LoggedLines);
    }

    [Fact]
    public async Task OnFunctionKey_F1OnCheckout_LogsNothing()
    {
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        Assert.Empty(LoggedLines);
    }

    // "Opened Checkout" here would be false: the clerk never left the Checkout they had.
    [Fact]
    public async Task CloseErrorDialog_ErrorReportedOverCheckout_LogsNothing()
    {
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => _errors.Report(new InvalidOperationException("Test crash")));

        await CloseDialogAsync(cut);

        Assert.Empty(LoggedLines);
    }

    [Fact]
    public async Task CloseErrorDialog_ErrorReportedOverAnotherScreen_LogsCheckoutOpening()
    {
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));
        await cut.InvokeAsync(() => _errors.Report(new InvalidOperationException("Test crash")));

        await CloseDialogAsync(cut);

        Assert.Equal(["Opened Return", "Opened Checkout"], LoggedLines);
    }

    [Fact]
    public async Task CloseErrorDialog_ReturnCrashed_LogsCheckoutOpening()
    {
        ComponentFactories.Add<Return, ThrowingComponent>();
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        await CloseDialogAsync(cut);

        Assert.Equal(["Opened Return", "Opened Checkout"], LoggedLines);
    }

    // Checkout stays closed after its own crash (OBS-5), so nothing has opened yet.
    [Fact]
    public async Task CloseErrorDialog_CheckoutCrashed_LogsNothing()
    {
        ComponentFactories.Add<Checkout, ThrowingComponent>();
        var cut = Render<Shell>();

        await CloseDialogAsync(cut);

        Assert.Empty(LoggedLines);
    }

    // F1 on a Checkout that closed after its crash is a new one, on the same tab.
    [Fact]
    public async Task OnFunctionKey_F1AfterCheckoutCrashed_LogsItOpening()
    {
        ComponentFactories.Add<Checkout, ThrowingComponent>();
        var cut = Render<Shell>();
        await CloseDialogAsync(cut);

        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        Assert.Equal(["Opened Checkout"], LoggedLines);
    }

    // Done when (Build Plan 3.5), its second half: with no backup drive, the checklist is a Warning whose line says
    // what to do, with the error chord once, for the Warning, and no crash notice, since Close Out finished.
    [Fact]
    public async Task CloseOutRegister_NoBackupDrive_ShowsAWarningThatSaysToPlugTheDriveIn()
    {
        _closeOut.Running = Task.FromResult(FakeCloseOutRegister.NoDrive);
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F5"));
        var press = PressCloseOutAsync(cut);

        await CloseDialogAsync(cut); // OK on the question

        Assert.Equal(DialogIcon.Warning, _dialogs.Current?.Icon);
        Assert.Equal(
            new ChecklistLine("No backup drive is plugged in. Plug the backup drive in, then press Close Out Register again.", Ticked: false),
            ChecklistLines(cut)[^1]);
        Assert.Equal(1, _sounds.Played.Count(sound => sound == Sound.Error));
        await CloseDialogAsync(cut);
        await press;
        Assert.Null(_dialogs.Current);
        Assert.True(cut.HasComponent<StoreManager>());
        Assert.Empty(_errorLog.Entries);
        Assert.Equal(0, _boundaryLog.Count);
    }

    // UI-6: what Close Out throws while F5 is open goes to the screen's ErrorBoundary, as any screen's does. That's
    // only closing the night, before anything else has happened (ADR-0013).
    [Fact]
    public async Task CloseOutRegister_CoreThrows_ShowsErrorDialogThenCheckout()
    {
        _closeOut.Running = Task.FromException<CloseOutReport>(new InvalidOperationException("The night couldn't close."));
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F5"));
        var press = PressCloseOutAsync(cut);

        await CloseDialogAsync(cut); // OK on the question, and Core throws

        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Equal(1, _boundaryLog.Count);
        Assert.Empty(_errorLog.Entries);
        await CloseDialogAsync(cut);
        await press;
        Assert.True(cut.HasComponent<Checkout>());
    }

    // UI-11, OBS-5: once the clerk has left F5, what Close Out throws goes to ErrorHub, which logs it once and shows
    // the error dialog. Checkout, where the clerk went, didn't crash, so it stays open, with the sale they started.
    // Through the shell's ErrorBoundary, it would close (#83).
    [Fact]
    public async Task OnFunctionKey_F1WhileClosingOut_ReportsALateFailureToErrorHub()
    {
        var running = new TaskCompletionSource<CloseOutReport>();
        _closeOut.Running = running.Task;
        _counter.Sales["MEM-001"] = new OpenedSale("Dad", new LateFeeDrawRow(7, 3, 5, Card.Clear, null, DateTime.UnixEpoch), 200, null);
        _counter.Cases["RV-00042"] = new CaseToRent(1, "RV-00042", [new MovieInCase(10, "Halloween", 1978)]);
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F5"));
        var press = PressCloseOutAsync(cut);
        await CloseDialogAsync(cut); // OK on the question: Close Out runs
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        await cut.InvokeAsync(() => _scanner.Receive("MEM-001"));
        await cut.InvokeAsync(() => _scanner.Receive("RV-00042"));

        await cut.InvokeAsync(() => running.SetException(new InvalidOperationException("The night couldn't close.")));
        await press;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from StoreManager; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        await CloseDialogAsync(cut);
        Assert.Equal(["RV-00042 · Halloween (1978) · $2.00"], cut.FindAll(".checkout-ticket li").Select(line => line.TextContent));
    }

    // OBS-5: a save that fails after the clerk left Return has no screen to show it on, so it goes to ErrorHub.
    // Checkout, where the clerk went, didn't crash, so it stays open, with any sale on it.
    [Fact]
    public async Task OnFunctionKey_F1WhileWhoWatchedSaves_ReportsALateFailureToErrorHub()
    {
        var logged = new TaskCompletionSource<WatchLogStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        _desk.Rentals["RV-00042"] = new ReturnedRental(5, "RV-00042", "Halloween", 1978, "Dad", DateTime.UnixEpoch, [new MemberRow(7, "Dad", "MEM-001", IsActive: true)]);
        _desk.Logging = logged.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));
        await cut.InvokeAsync(() => _scanner.Receive("RV-00042"));
        await cut.Find(".who-watched select").ChangeAsync(new ChangeEventArgs { Value = "5" });
        var save = cut.Find(".who-watched-form").SubmitAsync();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        logged.SetException(new InvalidOperationException("The save failed."));
        await save;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from Return; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Equal("Scan a member card to start a rental.", cut.Find(".checkout-prompt").TextContent);
    }

    // The same for Checkout's Complete Sale, the other way round: the clerk went to Return.
    [Fact]
    public async Task OnFunctionKey_F2WhileTheSaleSaves_ReportsALateFailureToErrorHub()
    {
        var completing = new TaskCompletionSource<SaleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cut = await RenderWithASaleAsync();
        _counter.Completing = completing.Task;
        await cut.Find("#checkout-cash").InputAsync("10");
        var submit = cut.Find(".checkout-cash").SubmitAsync();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));

        completing.SetException(new InvalidOperationException("The save failed."));
        await submit;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from Checkout; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
    }

    // And from Intake's title box, where #77 saw the hole: a typed search that fails after the clerk went to Checkout.
    [Fact]
    public async Task OnFunctionKey_F1WhileATypedSearchRuns_ReportsALateFailureToErrorHub()
    {
        var searching = new TaskCompletionSource<TmdbSearch>(TaskCreationOptions.RunContinuationsAsynchronously);
        _intake.Search = searching.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F4"));
        await cut.Find("#intake-title").InputAsync("Halloween");
        var search = cut.Find(".intake-search").SubmitAsync();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        searching.SetException(new InvalidOperationException("The search failed."));
        await search;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from Intake; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Equal("Scan a member card to start a rental.", cut.Find(".checkout-prompt").TextContent);
    }

    // And from the picker: Enter on a match whose details fail after the clerk went to Checkout. Enter is the
    // picker's own event, which waits on Intake's pick, so the failure would come up through the picker to the
    // shell's ErrorBoundary as well.
    [Fact]
    public async Task OnFunctionKey_F1WhileAPickIsFetched_ReportsALateFailureToErrorHub()
    {
        var picking = new TaskCompletionSource<MoviePick>(TaskCreationOptions.RunContinuationsAsynchronously);
        _intake.Search = Task.FromResult(new TmdbSearch(TmdbStatus.Ok, [new TmdbMatch(948, "Halloween", 1978, "A masked killer comes home.", null)]));
        _intake.Pick = picking.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F4"));
        await cut.Find("#intake-title").InputAsync("Halloween");
        await cut.Find(".intake-search").SubmitAsync();
        var pick = cut.Find(".tmdb-picker tbody tr").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));

        picking.SetException(new InvalidOperationException("The pick failed."));
        await pick;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from Intake; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Equal("Scan a member card to start a rental.", cut.Find(".checkout-prompt").TextContent);
    }

    // UI-6: a search that fails while F3 is open goes to the screen's ErrorBoundary, as any screen's work does: the
    // error dialog, then Checkout.
    [Fact]
    public async Task Submit_AskTheClerksSearchFails_ShowsErrorDialogThenCheckout()
    {
        _catalog.Search = Task.FromException<SearchResult>(new InvalidOperationException("The search failed."));
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));
        var search = cut.Find(".ask-the-clerk-search").SubmitAsync();

        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Equal(1, _boundaryLog.Count);
        Assert.Empty(_errorLog.Entries);
        await CloseDialogAsync(cut);
        await search;
        Assert.True(cut.HasComponent<Checkout>());
    }

    // UI-11, OBS-5: #83's route, from a fourth screen. A search that fails after the clerk went to Checkout goes to
    // ErrorHub, which logs it once and shows the error dialog, and the Checkout the clerk went to stays open.
    [Fact]
    public async Task OnFunctionKey_F1WhileAskTheClerkSearches_ReportsALateFailureToErrorHub()
    {
        var searched = new TaskCompletionSource<SearchResult>();
        _catalog.Search = searched.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));
        var search = cut.Find(".ask-the-clerk-search").SubmitAsync();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => searched.SetException(new InvalidOperationException("The search failed.")));
        await search;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from AskTheClerk; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // UI-6: a spin that fails while F3 is open goes the same way as a search: the error dialog, then Checkout.
    [Fact]
    public async Task Submit_AskTheClerksSpinFails_ShowsErrorDialogThenCheckout()
    {
        _catalog.Spin = Task.FromException<SpinResult>(new InvalidOperationException("The spin failed."));
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));
        var spin = cut.Find(".cant-decide form").SubmitAsync();

        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Equal(1, _boundaryLog.Count);
        Assert.Empty(_errorLog.Entries);
        await CloseDialogAsync(cut);
        await spin;
        Assert.True(cut.HasComponent<Checkout>());
    }

    // UI-11, OBS-5: #83's route, for a spin. It waits in the busy line on a token of its own, and one that fails after
    // the clerk went to Checkout still goes to ErrorHub, which logs it once and shows the error dialog, and Checkout
    // stays open.
    [Fact]
    public async Task OnFunctionKey_F1WhileAskTheClerkSpins_ReportsALateFailureToErrorHub()
    {
        var spun = new TaskCompletionSource<SpinResult>();
        _catalog.Spin = spun.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));
        var spin = cut.Find(".cant-decide form").SubmitAsync();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => spun.SetException(new InvalidOperationException("The spin failed.")));
        await spin;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from AskTheClerk; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // UI-6, OBS-5: Ask the Clerk reads the genres and tonight's shelves as it opens, in one call, so a database Rewind
    // can't read fails it at F3, with the error dialog and then Checkout.
    [Fact]
    public async Task OnFunctionKey_AskTheClerkCantReadItsChoices_ShowsErrorDialogThenCheckout()
    {
        _catalog.Choices = Task.FromException<SearchChoices>(new InvalidOperationException("The read failed."));
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));

        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Equal(1, _boundaryLog.Count);
        Assert.Empty(_errorLog.Entries);
        await CloseDialogAsync(cut);
        Assert.True(cut.HasComponent<Checkout>());
    }

    // That read waits in the busy line, unlike the other screens' first reads (#97), so one that fails after the clerk
    // went on to Checkout takes #83's route too, and Checkout stays open.
    [Fact]
    public async Task OnFunctionKey_F1WhileAskTheClerkReadsItsChoices_ReportsALateFailureToErrorHub()
    {
        var choices = new TaskCompletionSource<SearchChoices>();
        _catalog.Choices = choices.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => choices.SetException(new InvalidOperationException("The read failed.")));
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from AskTheClerk; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // UI-6: a read of a movie's shelves and watch log that fails while F3 is open goes to the screen's ErrorBoundary: the
    // error dialog, then Checkout.
    [Fact]
    public async Task KeyDownEnter_AskTheClerksReadOfAMovieFails_ShowsErrorDialogThenCheckout()
    {
        _catalog.Opening = Task.FromException<OpenedMovie>(new InvalidOperationException("The read failed."));
        var cut = await RenderAskTheClerkWithAMovieAsync();

        var pick = PressEnterOnTheMovie(cut);

        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Equal(1, _boundaryLog.Count);
        Assert.Empty(_errorLog.Entries);
        await CloseDialogAsync(cut);
        await pick;
        Assert.True(cut.HasComponent<Checkout>());
    }

    // UI-11, OBS-5: #83's route, for the read of a movie's shelves and watch log. One that fails after the clerk went to
    // Checkout goes to ErrorHub, which logs it once and shows the error dialog, and Checkout stays open.
    [Fact]
    public async Task OnFunctionKey_F1WhileAskTheClerkReadsAMovie_ReportsALateFailureToErrorHub()
    {
        var reading = new TaskCompletionSource<OpenedMovie>();
        _catalog.Opening = reading.Task;
        var cut = await RenderAskTheClerkWithAMovieAsync();
        var pick = PressEnterOnTheMovie(cut);
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => reading.SetException(new InvalidOperationException("The read failed.")));
        await pick;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from AskTheClerk; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // UI-6: a read of a member's watch log that fails while F3 is open goes to the screen's ErrorBoundary: the error
    // dialog, then Checkout.
    [Fact]
    public async Task ClickShow_AskTheClerksReadOfAWatchLogFails_ShowsErrorDialogThenCheckout()
    {
        _history.Reading = Task.FromException<IReadOnlyList<MemberViewing>>(new InvalidOperationException("The read failed."));
        var cut = await RenderAskTheClerkWithAMemberAsync();

        var show = PressShowOnAskTheClerk(cut);

        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Equal(1, _boundaryLog.Count);
        Assert.Empty(_errorLog.Entries);
        await CloseDialogAsync(cut);
        await show;
        Assert.True(cut.HasComponent<Checkout>());
    }

    // UI-11, OBS-5: #83's route, for the read of a member's watch log. One that fails after the clerk went to Checkout
    // goes to ErrorHub, which logs it once and shows the error dialog, and Checkout stays open.
    [Fact]
    public async Task OnFunctionKey_F1WhileAskTheClerkReadsAWatchLog_ReportsALateFailureToErrorHub()
    {
        var reading = new TaskCompletionSource<IReadOnlyList<MemberViewing>>();
        _history.Reading = reading.Task;
        var cut = await RenderAskTheClerkWithAMemberAsync();
        var show = PressShowOnAskTheClerk(cut);
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => reading.SetException(new InvalidOperationException("The read failed.")));
        await show;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from AskTheClerk; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // UI-6: a save of a movie's shelves that fails while F3 is open goes to the screen's ErrorBoundary too.
    [Fact]
    public async Task ClickSave_AskTheClerksSaveOfAMoviesShelvesFails_ShowsErrorDialogThenCheckout()
    {
        _catalog.Opening = Task.FromResult(new OpenedMovie(
            [new(2, "Dad's Staff Picks", Season: null, HasTheMovie: false)], new MovieHistory([])));
        _shelves.SettingMovieShelves = Task.FromException<IReadOnlyList<MovieShelfRow>>(new InvalidOperationException("The save failed."));
        var cut = await RenderAskTheClerkWithAMovieAsync();
        await PressEnterOnTheMovie(cut);

        var save = PressSaveOnTheShelves(cut);

        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Equal(1, _boundaryLog.Count);
        Assert.Empty(_errorLog.Entries);
        await CloseDialogAsync(cut);
        await save;
        Assert.True(cut.HasComponent<Checkout>());
    }

    // UI-11, OBS-5: #83's route, for the save of a movie's shelves. One that fails after the clerk went to Checkout
    // goes to ErrorHub, which logs it once and shows the error dialog, and Checkout stays open.
    [Fact]
    public async Task OnFunctionKey_F1WhileAskTheClerkSavesAMoviesShelves_ReportsALateFailureToErrorHub()
    {
        var saving = new TaskCompletionSource<IReadOnlyList<MovieShelfRow>>();
        _catalog.Opening = Task.FromResult(new OpenedMovie(
            [new(2, "Dad's Staff Picks", Season: null, HasTheMovie: false)], new MovieHistory([])));
        _shelves.SettingMovieShelves = saving.Task;
        var cut = await RenderAskTheClerkWithAMovieAsync();
        await PressEnterOnTheMovie(cut);
        var save = PressSaveOnTheShelves(cut);
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => saving.SetException(new InvalidOperationException("The save failed.")));
        await save;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from AskTheClerk; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // UI-11, OBS-5: #83's route, from F5's Shelves tab, whose saves all wait in its busy line. A shelf's save that fails
    // after the Store Manager went to Checkout goes to ErrorHub, which logs it once and shows the error dialog, and the
    // Checkout they went to stays open.
    [Fact]
    public async Task OnFunctionKey_F1WhileAShelfSaves_ReportsALateFailureToErrorHub()
    {
        var adding = new TaskCompletionSource<SeasonalShelfChange>();
        _shelves.Adding = adding.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F5"));
        await StoreManagerTab(cut, "Shelves").ClickAsync(new MouseEventArgs());
        var submit = cut.Find(".shelves-add").SubmitAsync();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => adding.SetException(new InvalidOperationException("The save failed.")));
        await submit;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from ShelvesTab; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // And from one of F5's tabs to another: F5 stays open behind the error dialog, on the Snacks tab the Store Manager
    // went to. Through the shell's ErrorBoundary, F5 would close behind it (#97). OK then goes to Checkout, as it does
    // after every error ErrorHub reports (OBS-5).
    [Fact]
    public async Task ClickAnotherTab_WhileAShelfSaves_ReportsALateFailureToErrorHub()
    {
        var adding = new TaskCompletionSource<SeasonalShelfChange>();
        _shelves.Adding = adding.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F5"));
        await StoreManagerTab(cut, "Shelves").ClickAsync(new MouseEventArgs());
        var submit = cut.Find(".shelves-add").SubmitAsync();
        await StoreManagerTab(cut, "Snacks").ClickAsync(new MouseEventArgs());
        var storeManager = cut.FindComponent<StoreManager>().Instance;

        await cut.InvokeAsync(() => adding.SetException(new InvalidOperationException("The save failed.")));
        await submit;
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from ShelvesTab; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Same(storeManager, cut.FindComponent<StoreManager>().Instance);
        Assert.True(cut.HasComponent<SnacksTab>());
    }

    // The shelves' read waits in the busy line too, unlike the other tabs' first reads (#97), so one that fails after
    // the Store Manager went to Checkout takes #83's route, and Checkout stays open.
    [Fact]
    public async Task OnFunctionKey_F1WhileTheShelvesAreRead_ReportsALateFailureToErrorHub()
    {
        var reading = new TaskCompletionSource<IReadOnlyList<SeasonalShelfRow>>();
        _shelves.Listing = reading.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F5"));
        await StoreManagerTab(cut, "Shelves").ClickAsync(new MouseEventArgs());
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F1"));
        var checkout = cut.FindComponent<Checkout>().Instance;

        await cut.InvokeAsync(() => reading.SetException(new InvalidOperationException("The read failed.")));
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from ShelvesTab; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        await CloseDialogAsync(cut);
        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
    }

    // And to another F5 tab, here Printing: F5 stays open behind the error dialog, as for a save.
    [Fact]
    public async Task ClickAnotherTab_WhileTheShelvesAreRead_ReportsALateFailureToErrorHub()
    {
        var reading = new TaskCompletionSource<IReadOnlyList<SeasonalShelfRow>>();
        _shelves.Listing = reading.Task;
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F5"));
        await StoreManagerTab(cut, "Shelves").ClickAsync(new MouseEventArgs());
        await StoreManagerTab(cut, "Printing").ClickAsync(new MouseEventArgs());
        var storeManager = cut.FindComponent<StoreManager>().Instance;

        await cut.InvokeAsync(() => reading.SetException(new InvalidOperationException("The read failed.")));
        await cut.InvokeAsync(() => { });

        Assert.Equal(["Unhandled exception from ShelvesTab; reported to the shell"], _errorLog.Entries.Select(entry => entry.Message));
        Assert.Equal(0, _boundaryLog.Count);
        Assert.Equal(GoesBackToCheckout, _dialogs.Current?.Message);
        Assert.Same(storeManager, cut.FindComponent<StoreManager>().Instance);
        Assert.Single(cut.FindAll(".labels-and-cards"));
    }

    // Done when (Build Plan 4.5), its second half: Help shows TMDB's logo, which comes from Rewind's own files, so nothing
    // is fetched (SEC-6), and under it TMDB's notice, word for word as its API terms ask for it.
    [Fact]
    public async Task ClickHelp_OnCheckout_ShowsTmdbsLogoAndNotice()
    {
        var cut = Render<Shell>();

        await HelpButton(cut).ClickAsync(new MouseEventArgs());

        var logo = cut.Find(".dialog img");
        Assert.Equal(("_content/Rewind.UI/img/tmdb-logo.svg", "TMDB"), (logo.GetAttribute("src"), logo.GetAttribute("alt")));
        Assert.Equal(
            "This product uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.",
            logo.NextElementSibling?.TextContent);
    }

    // GIT-7: which build this is comes from the UI's own assembly, where the .NET SDK wrote the version, a plus sign and
    // the commit's full hash, or the version alone if these tests were built outside Git.
    [Fact]
    public async Task ClickHelp_ThisBuild_SaysItsVersionAndItsCommit()
    {
        var built = Assert.Single(typeof(Shell).Assembly.GetCustomAttributes<AssemblyInformationalVersionAttribute>()).InformationalVersion.Split('+');
        var cut = Render<Shell>();

        await HelpButton(cut).ClickAsync(new MouseEventArgs());

        var build = built.Length > 1 ? $", build {built[1][..7]}" : "";
        Assert.StartsWith($"Version {built[0]}{build}\n", cut.Find("#dialog-message").TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClickHelp_OnCheckout_PlaysNothing()
    {
        var cut = Render<Shell>();

        await HelpButton(cut).ClickAsync(new MouseEventArgs());

        Assert.NotNull(_dialogs.Current);
        Assert.Empty(_sounds.Played);
    }

    [Theory]
    [InlineData("OK")]
    [InlineData("Esc")]
    [InlineData("X")]
    public async Task CloseAbout_ByOkEscOrTheX_ClosesTheBox(string way)
    {
        var cut = Render<Shell>();
        await HelpButton(cut).ClickAsync(new MouseEventArgs());

        await (way switch
        {
            "OK" => cut.Find(".dialog button.default").ClickAsync(new MouseEventArgs()),
            "Esc" => cut.Find(".dialog").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }),
            _ => cut.Find(".dialog [aria-label=Close]").ClickAsync(new MouseEventArgs()),
        });

        Assert.Empty(cut.FindAll(".dialog"));
    }

    // F1 to F5 wait for the box to close, as for any dialog. From Return, so F1 would open another screen too, and each
    // screen that opens has a line in the log (OBS-3).
    [Fact]
    public async Task OnFunctionKey_AboutOpen_OpensNoScreen()
    {
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F2"));
        await HelpButton(cut).ClickAsync(new MouseEventArgs());

        foreach (var key in new[] { "F1", "F2", "F3", "F4", "F5" })
        {
            await cut.InvokeAsync(() => cut.Instance.OnFunctionKey(key));
        }

        Assert.Equal(["Opened Return"], LoggedLines);
        Assert.Equal("About Rewind Video", _dialogs.Current?.Title);
    }

    // A sale lives in Checkout's own fields (ADR-0003), and the box opens over the Checkout that has it.
    [Fact]
    public async Task CloseAbout_OverASale_KeepsTheSaleAndTheSameCheckout()
    {
        var cut = await RenderWithASaleAsync();
        var checkout = cut.FindComponent<Checkout>().Instance;
        await HelpButton(cut).ClickAsync(new MouseEventArgs());

        await CloseDialogAsync(cut);

        Assert.Same(checkout, cut.FindComponent<Checkout>().Instance);
        Assert.Equal(["RV-00042 · Halloween (1978) · $2.00"], cut.FindAll(".checkout-ticket li").Select(line => line.TextContent));
    }

    // SEC-6: nothing in the box links out, TMDB's logo included.
    [Fact]
    public async Task ClickHelp_AboutBox_HasNoHrefLinks()
    {
        var cut = Render<Shell>();

        await HelpButton(cut).ClickAsync(new MouseEventArgs());

        Assert.Single(cut.FindAll(".dialog"));
        Assert.Empty(cut.FindAll("a[href]"));
    }

    // UI-3: Tab goes through the row in the order it's drawn, the five tabs and then Help. Help is no tab of its own,
    // since it opens no screen.
    [Fact]
    public void Render_TabsRow_HasFiveTabsThenHelpAsTabStops()
    {
        var cut = Render<Shell>();

        var stops = cut.FindAll(".shell-tabs a[tabindex='0'], .shell-tabs button:not([disabled]):not([tabindex='-1'])");

        Assert.Equal(
            ["F1 Checkout", "F2 Return", "F3 Ask the Clerk", "F4 Intake", "F5 Store Manager", "Help"],
            stops.Select(stop => stop.TextContent));
        Assert.Equal(5, cut.FindAll("[role=tab]").Count);
    }

    // UI-3: in the browser, a press of the mouse button moves the focus, which would take it off the box a clerk is
    // typing in. Nothing in Rewind hears a press on Help, and Blazor cancels it, as on a dialog.
    [Fact]
    public async Task MouseDown_OnHelp_LeavesTheFocusWhereItIs()
    {
        var cut = Render<Shell>();

        await Assert.ThrowsAsync<MissingEventHandlerException>(() => HelpButton(cut).MouseDownAsync(new MouseEventArgs()));

        Assert.True(HelpButton(cut).HasAttribute("blazor:onmousedown:preventdefault"));
    }

    // UI-5: a new dialog takes an open one's place, as if the clerk had cancelled it, so Help is out of reach behind a
    // dialog, like the rest of the screen.
    [Fact]
    public async Task ShowAsync_AnyDialog_PutsHelpOutOfReach()
    {
        var cut = Render<Shell>();

        await cut.InvokeAsync(() => { _ = _dialogs.ShowAsync(new Dialog(Store.Name, "Due back tonight.")); });

        Assert.NotNull(HelpButton(cut).Closest("[inert]"));
    }

    private IEnumerable<string> LoggedLines => _shellLog.Entries.Select(entry => entry.Message);

    // Help, at the right end of the tabs' row.
    private static AngleSharp.Dom.IElement HelpButton(IRenderedComponent<Shell> cut) =>
        cut.FindAll("button").Single(button => button.TextContent == "Help");

    // One of F5's own tabs, which a click or Enter opens.
    private static AngleSharp.Dom.IElement StoreManagerTab(IRenderedComponent<Shell> cut, string name) =>
        cut.FindAll(".store-manager-tabs a").Single(tab => tab.TextContent == name);

    // Completes once the clerk answers F5's question, and the checklist if OK opened one.
    private static Task PressCloseOutAsync(IRenderedComponent<Shell> cut) =>
        cut.FindAll("button").Single(button => button.TextContent == "Close Out Register").ClickAsync(new MouseEventArgs());

    // The checklist as the clerk reads it, as DialogHostTests reads it: each label's words, and whether the box the
    // label is tied to is ticked.
    private static ChecklistLine[] ChecklistLines(IRenderedComponent<Shell> cut) =>
    [
        .. cut.FindAll(".dialog-checklist label").Select(label =>
            new ChecklistLine(label.TextContent, cut.Find($"#{label.GetAttribute("for")}").HasAttribute("checked"))),
    ];

    // The shell on F3, with a search that found The Nightmare Before Christmas.
    private async Task<IRenderedComponent<Shell>> RenderAskTheClerkWithAMovieAsync()
    {
        _catalog.Search = Task.FromResult(new SearchResult(
            SearchStatus.Searched, [new MovieHit(5, "The Nightmare Before Christmas", 1993, "PG", OnShelf: true, Thumb: null)], MoreMatched: false));
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));
        await cut.Find(".ask-the-clerk-search").SubmitAsync();
        return cut;
    }

    // Enter on the movie's row, which opens its shelves once Core has read them.
    private static Task PressEnterOnTheMovie(IRenderedComponent<Shell> cut) =>
        cut.Find(".movie-hits-list tbody tr").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

    // Save in the movie's shelves.
    private static Task PressSaveOnTheShelves(IRenderedComponent<Shell> cut) =>
        cut.FindAll(".movie-shelves button").Single(button => button.TextContent == "Save").ClickAsync(new MouseEventArgs());

    // The shell on F3, with one member in the names.
    private async Task<IRenderedComponent<Shell>> RenderAskTheClerkWithAMemberAsync()
    {
        _catalog.Choices = Task.FromResult(new SearchChoices([], [], [new MemberRow(7, "Dad", "MEM-001", IsActive: true)]));
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => cut.Instance.OnFunctionKey("F3"));
        return cut;
    }

    // Show, beside the names on F3, which opens the member's watch log once Core has read it.
    private static Task PressShowOnAskTheClerk(IRenderedComponent<Shell> cut) =>
        cut.Find(".ask-the-clerk-names button").ClickAsync(new MouseEventArgs());

    // The shell with one case on an open sale, scanned as the scanner would scan it.
    private async Task<IRenderedComponent<Shell>> RenderWithASaleAsync()
    {
        _counter.Sales["MEM-001"] = new OpenedSale("Dad", new LateFeeDrawRow(7, 3, 5, Card.Clear, null, DateTime.UnixEpoch), 200, null);
        _counter.Cases["RV-00042"] = new CaseToRent(1, "RV-00042", [new MovieInCase(10, "Halloween", 1978)]);
        var cut = Render<Shell>();
        await cut.InvokeAsync(() => _scanner.Receive("MEM-001"));
        await cut.InvokeAsync(() => _scanner.Receive("RV-00042"));
        return cut;
    }

    // Closes the dialog on screen, then a turn of the renderer's thread, so what its closing sets off has
    // run before the test looks.
    private async Task CloseDialogAsync(IRenderedComponent<Shell> cut)
    {
        await cut.InvokeAsync(() => _dialogs.Close(ok: true));
        await cut.InvokeAsync(() => { });
    }

    private sealed class CountingBoundaryLogger : IErrorBoundaryLogger
    {
        public int Count { get; private set; }

        public ValueTask LogErrorAsync(Exception exception)
        {
            Count++;
            return ValueTask.CompletedTask;
        }
    }
}
