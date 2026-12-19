using System.IO;

namespace Caelum.Tests;

[TestFixture]
public sealed class PerformanceLifecycleSourceTests
{
    [Test]
    public void PdfPageControlSuspendsTransientRenderingWhenHostIsInactive()
    {
        var source = ReadProjectFile("Controls", "PdfPageControl.xaml.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("public void SetHostActive(bool isActive)"));
            Assert.That(source, Does.Contain("StopSelectionDashAnimation();"));
            Assert.That(source, Does.Contain("if (HasSelection)"));
            Assert.That(source, Does.Contain("StartSelectionDashAnimation();"));
            Assert.That(source, Does.Contain("public void SetBitmapScalingMode(BitmapScalingMode scalingMode)"));
            Assert.That(source, Does.Contain("if (PdfImage.Source == null && PdfImageOverlay.Source == null)"));
        });
    }

    [Test]
    public void EditorKeepsOnlyAProfileBoundedBitmapWorkingSet()
    {
        var source = ReadProjectFile("Pages", "EditorPage.xaml.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("private const int ThumbnailCacheCapacity = 24;"));
            Assert.That(source, Does.Contain("private void TrimPageBitmapWorkingSet"));
            Assert.That(source, Does.Contain("public void SetHostActive(bool isActive)"));
            Assert.That(source, Does.Contain("public Task<bool> ReleaseResourcesAsync()"));
            Assert.That(source, Does.Contain("PdfRenderPolicy.CalculateRenderScale"));
            Assert.That(source, Does.Contain("PdfRenderPolicy.GetRetainedPageIndices"));
            Assert.That(source, Does.Contain("profile.PrefetchAdjacentPages"));
            Assert.That(source, Does.Contain("_scrollRenderDebounceTimer.Stop();"));
            Assert.That(source, Does.Contain("_scrollRenderDebounceTimer.Start();"));
            Assert.That(source, Does.Contain("_zoomRenderDebounceTimer.Stop();"));
            Assert.That(source, Does.Contain("_zoomRenderDebounceTimer.Start();"));
            Assert.That(source, Does.Contain("DispatcherPriority.Input"));
            Assert.That(source, Does.Contain("public void ResumeDocumentInteraction()"));
            Assert.That(source, Does.Contain("CommitStickyNoteEdit();"));
            Assert.That(source, Does.Contain("bool effectiveBlocked = blocked || !_releaseState.CanResumeInteraction;"));
            Assert.That(source, Does.Contain("_releaseState.MarkCleanupStarted();"));
            Assert.That(source, Does.Contain("if (!succeeded && _releaseState.CanResumeInteraction)"));
            Assert.That(source, Does.Contain("if (!_releaseState.CanResumeInteraction)"));
            Assert.That(source, Does.Contain("if (!Dispatcher.CheckAccess())"));
            Assert.That(source, Does.Contain("_documentSaveCoordinator.CancelCloseRequest();"));
        });
    }

    [Test]
    public void MainWindowCoordinatesEditorActivationAndFinalCleanup()
    {
        var source = ReadProjectFile("MainWindow.xaml.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("previousEditor.SetHostActive(false);"));
            Assert.That(source, Does.Contain("activeEditor.SetHostActive(WindowState != WindowState.Minimized);"));
            Assert.That(source, Does.Contain("activeEditor.ResumeDocumentInteraction();"));
            Assert.That(source, Does.Contain("navigatedEditor.SetHostActive(isActiveEditor);"));
            Assert.That(source, Does.Contain("navigatedEditor.ResumeDocumentInteraction();"));
            Assert.That(source, Does.Contain("_tabCloseWorkflows.Count > 0"));
            Assert.That(source, Does.Contain("_frameEditors"));
            Assert.That(source, Does.Contain("GetFrameEditors(tab.Frame)"));
            Assert.That(source, Does.Contain("Task<bool> releaseTask = editor.ReleaseResourcesAsync();"));
            Assert.That(source, Does.Contain("releaseTask.WaitAsync(cancellationToken)"));
        });
    }

    [Test]
    public void MainWindowCloseAndNavigationDoNotIgnoreSavePreparationFailure()
    {
        var source = ReadProjectFile("MainWindow.xaml.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("protected override void OnClosing(System.ComponentModel.CancelEventArgs e)"));
            Assert.That(source, Does.Not.Contain("protected override async void OnClosing"));
            Assert.That(source, Does.Contain("e.Cancel = true;"));
            // The prepare wait retains the real task and classifies the
            // timeout-boundary race by the task's own completion state: a
            // completed prepare owns the outcome (true proceeds, false aborts,
            // a fault rethrows), never the wait that lost the race.
            Assert.That(source, Does.Contain("prepareTask = editor.PrepareForCloseAsync(timeout.Token)"),
                "the close prepare must retain the real task so the bounded wait can be classified");
            Assert.That(source, Does.Contain("await prepareTask.WaitAsync(timeout.Token)"),
                "the bounded close prepare wait must observe the retained task");
            Assert.That(source, Does.Contain("catch (OperationCanceledException) when (prepareTask.IsCompleted)"),
                "a prepare that completed at the timeout boundary must own the outcome, not the lost wait");
            Assert.That(source, Does.Contain("if (!prepareCompleted)"),
                "the observed prepare outcome must still gate the close — failure is never ignored");
            Assert.That(source, Does.Contain("if (!await editor.PrepareForNavigationAsync(timeout.Token))"));
            Assert.That(source, Does.Contain("Task<bool> releaseTask = editor.ReleaseResourcesAsync();"));
            Assert.That(source, Does.Contain("releaseTask.WaitAsync(cancellationToken)"));
            Assert.That(source, Does.Contain("await Dispatcher.InvokeAsync("));
        });
    }

    [Test]
    public void CloseProtocolKeepsTimeoutClassificationEscalationAndFrameEditorHelpers()
    {
        // 2026-12-18 round-2 close-protocol hardening. These pins are
        // deliberately coarse architectural presences: the exact catch
        // ordering and rollback wording inside the workflows are review
        // surface, but the timeout classification idiom, the editor-side
        // release prepare barrier, the hung-release escalation endpoints,
        // and the multi-editor frame helpers are the shapes every fix round
        // must preserve.
        var window = ReadProjectFile("MainWindow.xaml.cs");
        var editor = ReadProjectFile("Pages", "EditorPage.xaml.cs");

        Assert.Multiple(() =>
        {
            // Timeout classification: a cancelled wait must distinguish a
            // still-in-flight release/prepare task from one that completed
            // at the timeout boundary, in both the tab-close and the
            // window-close workflows.
            Assert.That(window, Does.Contain("catch (OperationCanceledException) when (!releaseTask.IsCompleted)"),
                "release waits must classify genuine timeouts by the task's own completion state");
            Assert.That(CountOccurrences(window, "catch (OperationCanceledException) when (!"),
                Is.EqualTo(6),
                "the classification idiom covers exactly the six genuine-timeout release waits: the tab-close and window-close primary waits plus each continuation's primary re-wait and suffix-loop wait");

            // Editor-side release prepare barrier: native cleanup persists
            // the newest generation through one shared prepare path.
            Assert.That(editor, Does.Contain("PrepareForCloseForReleaseAsync"),
                "the editor release path must persist through a dedicated prepare barrier");
            Assert.That(editor, Does.Contain("private async Task<bool> PrepareForCloseForReleaseAsync()"));

            // Hung-release escalation: both close workflows have a bounded
            // continuation plus a force-complete endpoint instead of waiting
            // forever on native disposal.
            Assert.That(window, Does.Contain("ContinueTimedOutTabCloseAsync"));
            Assert.That(window, Does.Contain("private void ForceCompleteHungTabClose(AppTab tab)"));
            Assert.That(window, Does.Contain("ContinueTimedOutWindowCloseAsync"),
                "the window-close workflow must continue timed-out releases off the UI wait");
            Assert.That(window, Does.Contain("ForceCompleteHungWindowClose"),
                "a hung window-close release must have a force-complete escalation path");

            // Multi-editor frames: a WPF frame can retain several journal
            // editors, so close/rollback bookkeeping must enumerate them
            // rather than assuming one editor per tab.
            Assert.That(window, Does.Contain("private IReadOnlyList<EditorPage> GetFrameEditors(Frame frame)"));
            Assert.That(window, Does.Contain("FindTabsContainingAnyEditor"));
            Assert.That(window, Does.Contain("FindTabsWhoseEditorsAreAllIn"));
            Assert.That(window, Does.Contain("CollectEditorsForTabs"));
        });
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        int index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string ReadProjectFile(params string[] segments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "OpenNotes.csproj")))
            directory = directory.Parent;

        var root = directory?.FullName
            ?? throw new DirectoryNotFoundException("Could not locate the OpenNotes project root.");
        return File.ReadAllText(Path.Combine(new[] { root }.Concat(segments).ToArray()));
    }
}
