using System.IO;

namespace Caelum.Tests;

[TestFixture]
public sealed class MainWindowTabChromeSourceTests
{
    [Test]
    public void InactiveTabCloseDoesNotDependOnClickAfterRebuild()
    {
        string source = ReadProjectFile("MainWindow.xaml.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("closeBtn.PreviewMouseLeftButtonDown"));
            Assert.That(source, Does.Contain("CloseTab(capturedTab)"));
            Assert.That(source, Does.Contain("Width = 32"));
            Assert.That(source, Does.Contain("Height = 32"));
            Assert.That(source, Does.Contain("RefreshTabBarChrome"));

            int activateStart = source.IndexOf("private void ActivateTab(AppTab tab)", StringComparison.Ordinal);
            int closeStart = source.IndexOf("private async void CloseTab(AppTab tab)", StringComparison.Ordinal);
            Assert.That(activateStart, Is.GreaterThanOrEqualTo(0));
            Assert.That(closeStart, Is.GreaterThan(activateStart));
            string activateBody = source[activateStart..closeStart];
            Assert.That(activateBody, Does.Contain("RefreshTabBarChrome();"));
            Assert.That(activateBody, Does.Not.Contain("RebuildTabBar();"));
        });
    }

    [Test]
    public void TabCloseWorksAfterWritingWithoutMousePromotion()
    {
        string source = ReadProjectFile("MainWindow.xaml.cs");
        int closeStart = source.IndexOf("private async void CloseTab(AppTab tab)", StringComparison.Ordinal);
        Assert.That(closeStart, Is.GreaterThanOrEqualTo(0));
        string closeBody = source[closeStart..];
        int nextMember = closeBody.IndexOf("\r\n        private ", 1, StringComparison.Ordinal);
        if (nextMember < 0)
            nextMember = closeBody.IndexOf("\n        private ", 1, StringComparison.Ordinal);
        if (nextMember > 0)
            closeBody = closeBody[..nextMember];

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("closeBtn.PreviewStylusDown"));
            Assert.That(source, Does.Contain("Stylus.SetIsPressAndHoldEnabled(closeBtn, false)"));
            Assert.That(source, Does.Contain("private void ReleasePointerCapturesForChrome()"));
            Assert.That(source, Does.Contain("Mouse.Capture(null)"));
            Assert.That(source, Does.Contain("Stylus.Capture(null)"));
            Assert.That(closeBody, Does.Contain("ReleasePointerCapturesForChrome();"));
            // The prepare wait retains the real task and classifies the
            // timeout-boundary race by the task's own completion state — a
            // completed prepare owns the outcome, never the lost wait.
            Assert.That(closeBody, Does.Contain("prepareTask = editor.PrepareForCloseAsync(timeout.Token)"),
                "the tab-close prepare must retain the real task so the bounded wait can be classified");
            Assert.That(closeBody, Does.Contain("await prepareTask.WaitAsync(timeout.Token)"),
                "the bounded tab-close prepare wait must observe the retained task");
            Assert.That(closeBody, Does.Contain("catch (OperationCanceledException) when (prepareTask.IsCompleted)"),
                "a prepare that completed at the timeout boundary must own the outcome, not the lost wait");
        });
    }

    [Test]
    public void WindowHasVisibleOutlineAndResizeBorder()
    {
        string xaml = ReadProjectFile("MainWindow.xaml");
        string app = ReadProjectFile("App.xaml");
        string theme = ReadProjectFile("Services", "ThemeService.cs");

        Assert.Multiple(() =>
        {
            Assert.That(xaml, Does.Contain("x:Name=\"CloseButton\""));
            Assert.That(xaml, Does.Contain("PreviewStylusDown=\"ChromeButton_PreviewStylusDown\""));
            Assert.That(xaml, Does.Contain("ThemeWindowOutlineBrush"));
            Assert.That(xaml, Does.Contain("ResizeBorderThickness"));
            Assert.That(app, Does.Contain("ThemeWindowOutlineBrush"));
            Assert.That(theme, Does.Contain("ThemeWindowOutlineBrush"));
        });
    }

    [Test]
    public void ClosedTabReopenHistoryIsMetadataOnlyAndRecordedAfterSuccessfulRemoval()
    {
        // WPF Ctrl+Shift+T reopen parity (2026-12-18 round-2 Lane W): the
        // closed-tab history is a bounded, per-window, metadata-only stack;
        // the pre-removal strip index is captured before the tab leaves the
        // collection; and recording happens exactly once inside the shared
        // successful-removal funnel — never inside close preparation, where
        // a failed/in-flight close would fabricate reopenable history.
        string source = ReadProjectFile("MainWindow.xaml.cs");

        int snapshotStart = source.IndexOf("private sealed record ClosedTabSnapshot", StringComparison.Ordinal);
        Assert.That(snapshotStart, Is.GreaterThanOrEqualTo(0));
        int snapshotEnd = source.IndexOf(");", snapshotStart, StringComparison.Ordinal);
        Assert.That(snapshotEnd, Is.GreaterThan(snapshotStart));
        string snapshot = source.Substring(snapshotStart, snapshotEnd - snapshotStart);

        int recordStart = source.IndexOf("private void RecordClosedTab", StringComparison.Ordinal);
        Assert.That(recordStart, Is.GreaterThanOrEqualTo(0));
        string record = SliceMethodBody(source, recordStart);

        int removalStart = source.IndexOf("private void RemoveTabAfterResourcesReleased", StringComparison.Ordinal);
        Assert.That(removalStart, Is.GreaterThanOrEqualTo(0));
        string removal = SliceMethodBody(source, removalStart);
        int originalIndexCapture = removal.IndexOf("int originalTabStripIndex = _tabs.IndexOf(tab);", StringComparison.Ordinal);
        int removeIndex = removal.IndexOf("_tabs.Remove(tab)", StringComparison.Ordinal);
        int recordIndex = removal.IndexOf("RecordClosedTab(", StringComparison.Ordinal);

        int closeStart = source.IndexOf("private async void CloseTab(AppTab tab)", StringComparison.Ordinal);
        Assert.That(closeStart, Is.GreaterThanOrEqualTo(0));
        string closeTab = SliceMethodBody(source, closeStart);
        int forceCompleteStart = source.IndexOf("private void ForceCompleteHungTabClose", StringComparison.Ordinal);
        Assert.That(forceCompleteStart, Is.GreaterThanOrEqualTo(0));
        string forceComplete = SliceMethodBody(source, forceCompleteStart);

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Match(@"private\s+const\s+int\s+ClosedTabHistoryCapacity\s*=\s*25\s*;"),
                "closed-tab history must have a bounded per-window capacity");
            Assert.That(source, Does.Contain("private readonly List<ClosedTabSnapshot> _closedTabStack"),
                "the history must be instance state, never a cross-window static");
            Assert.That(snapshot, Does.Contain("string FilePath"));
            Assert.That(snapshot, Does.Contain("string Title"));
            Assert.That(snapshot, Does.Contain("string Icon"));
            Assert.That(snapshot, Does.Contain("int TabStripIndex"));
            Assert.That(snapshot, Does.Not.Contain("AppTab"),
                "the snapshot must never retain the released tab object");
            Assert.That(snapshot, Does.Not.Contain("Frame"),
                "the snapshot must never retain the released frame");
            Assert.That(snapshot, Does.Not.Contain("EditorPage"),
                "the snapshot must never retain the released editor");
            Assert.That(record, Does.Contain("ClosedTabHistoryCapacity"));
            Assert.That(record, Does.Contain("_closedTabStack.RemoveAt(0)"),
                "the bounded LIFO history must evict the oldest entry");

            Assert.That(originalIndexCapture, Is.GreaterThanOrEqualTo(0),
                "the pre-removal strip position must be captured explicitly");
            Assert.That(removeIndex, Is.GreaterThan(originalIndexCapture),
                "the strip position must be captured before the tab leaves the collection");
            Assert.That(recordIndex, Is.GreaterThan(removeIndex),
                "history recording must happen only after successful collection removal");
            Assert.That(removal, Does.Match(@"if \(tabRemoved\)\s+RecordClosedTab\(tab,\s*originalTabStripIndex\)"),
                "the recording call itself must be conditioned on successful removal and use the pre-removal index");
            Assert.That(CountOccurrences(source, "RecordClosedTab("), Is.EqualTo(2),
                "the declaration plus one call inside RemoveTabAfterResourcesReleased should be the only recording funnel");
            Assert.That(removal, Does.Contain("RebuildTabBar();"),
                "the removal funnel must rebuild the strip after the collection mutation");
            Assert.That(removal, Does.Contain("EnsureActiveTabSelection();"),
                "the removal funnel must repair activation/selection after removal");

            Assert.That(closeTab, Does.Contain("RemoveTabAfterResourcesReleased(tab);"),
                "the normal close path must reach the successful-removal funnel");
            Assert.That(closeTab, Does.Not.Contain("RecordClosedTab("),
                "an individual tab close must not record before its successful removal");
            Assert.That(forceComplete, Does.Contain("RemoveTabAfterResourcesReleased(tab);"),
                "force completion must reuse the same successful-removal/history funnel");
            Assert.That(forceComplete, Does.Not.Contain("RecordClosedTab("),
                "force completion must not record ahead of the funnel either");

            Assert.That(source, Does.Contain("private void EnsureActiveTabSelection()"),
                "close-workflow settlement needs the shell-owned activation repair path");
        });
    }

    [Test]
    public void CtrlShiftTReopenChordOwnsHandledBeforeGatesAndRestoresStripOrder()
    {
        // WPF shell chord parity: Ctrl+Shift+T is distinguished BEFORE plain
        // Ctrl+T inside one exclusive else-if chain; Alt/AltGr disqualifies
        // shell ownership before any e.Handled assignment; and each T branch
        // marks the chord handled ahead of the workflow-gate return so the
        // keypress can never leak into the focused control as stray input.
        string source = ReadProjectFile("MainWindow.xaml.cs");

        int keyStart = source.IndexOf("private void MainWindow_KeyDown", StringComparison.Ordinal);
        Assert.That(keyStart, Is.GreaterThanOrEqualTo(0));
        string keys = SliceMethodBody(source, keyStart);
        int ctrlProbe = keys.IndexOf("Keyboard.Modifiers.HasFlag(ModifierKeys.Control)", StringComparison.Ordinal);
        int altGuard = keys.IndexOf("if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))", StringComparison.Ordinal);
        int firstHandled = keys.IndexOf("e.Handled = true;", StringComparison.Ordinal);
        int shiftCapture = keys.IndexOf("Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)", StringComparison.Ordinal);
        int shiftTBranch = keys.IndexOf("if (e.Key == Key.T && shiftDown)", StringComparison.Ordinal);
        int plainTBranch = keys.IndexOf("else if (e.Key == Key.T)", StringComparison.Ordinal);
        int closeWBranch = keys.IndexOf("else if (e.Key == Key.W && _tabs.Count > 0)", StringComparison.Ordinal);
        int tabCycleBranch = keys.IndexOf("else if (e.Key == Key.Tab && _tabs.Count > 1)", StringComparison.Ordinal);
        string preChord = shiftTBranch >= 0 ? keys.Substring(0, shiftTBranch) : string.Empty;
        string shiftTChord = shiftTBranch >= 0 && plainTBranch > shiftTBranch
            ? keys.Substring(shiftTBranch, plainTBranch - shiftTBranch)
            : string.Empty;
        string plainTChord = plainTBranch >= 0 && closeWBranch > plainTBranch
            ? keys.Substring(plainTBranch, closeWBranch - plainTBranch)
            : string.Empty;
        int shiftTHandled = shiftTChord.IndexOf("e.Handled = true;", StringComparison.Ordinal);
        int shiftTGate = shiftTChord.IndexOf("_tabCloseWorkflows.Count > 0", StringComparison.Ordinal);
        int shiftTReopen = shiftTChord.IndexOf("ReopenLastClosedTab();", StringComparison.Ordinal);
        int plainTHandled = plainTChord.IndexOf("e.Handled = true;", StringComparison.Ordinal);
        int plainTGate = plainTChord.IndexOf("_tabCloseWorkflows.Count > 0", StringComparison.Ordinal);
        int plainTCreate = plainTChord.IndexOf("AddNewHomeTab(activate: true);", StringComparison.Ordinal);

        int reopenStart = source.IndexOf("private void ReopenLastClosedTab", StringComparison.Ordinal);
        Assert.That(reopenStart, Is.GreaterThanOrEqualTo(0));
        string reopen = SliceMethodBody(source, reopenStart);
        int workflowGate = reopen.IndexOf("_tabCloseWorkflows.Count > 0", StringComparison.Ordinal);
        int popIndex = reopen.IndexOf("_closedTabStack.RemoveAt(lastIndex)", StringComparison.Ordinal);
        int reopenDedup = popIndex < 0 ? -1 : reopen.IndexOf("FindOpenFileTabIndex(closedTab.FilePath)", popIndex, StringComparison.Ordinal);
        int reopenDedupPromote = reopenDedup < 0 ? -1 : reopen.IndexOf("RecentFilesService.AddOrPromote(closedTab.FilePath);", reopenDedup, StringComparison.Ordinal);
        int reopenDedupActivate = reopenDedupPromote < 0 ? -1 : reopen.IndexOf("ActivateTab(_tabs[alreadyOpenIndex]);", reopenDedupPromote, StringComparison.Ordinal);
        int validateCall = reopenDedupActivate < 0 ? -1 : reopen.IndexOf("TryValidateClosedFileForReopen", reopenDedupActivate, StringComparison.Ordinal);
        int reopenPromotion = validateCall < 0 ? -1 : reopen.IndexOf("RecentFilesService.AddOrPromote(closedTab.FilePath);", validateCall, StringComparison.Ordinal);
        int reopenCreate = reopenPromotion < 0 ? -1 : reopen.IndexOf("CreateAndInsertTab(", reopenPromotion, StringComparison.Ordinal);

        int validateStart = source.IndexOf("private bool TryValidateClosedFileForReopen", StringComparison.Ordinal);
        Assert.That(validateStart, Is.GreaterThanOrEqualTo(0));
        string validate = SliceMethodBody(source, validateStart);
        int missingFileCatch = validate.IndexOf("catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)", StringComparison.Ordinal);
        int accessCatch = validate.IndexOf("catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)", StringComparison.Ordinal);
        int terminalCatch = accessCatch < 0 ? -1 : validate.IndexOf("catch (Exception)", accessCatch + 1, StringComparison.Ordinal);
        int validationToast = terminalCatch < 0 ? -1 : validate.IndexOf("ShowToast(LocalizationService.Get(failureKey)", terminalCatch, StringComparison.Ordinal);
        int validationRefusal = validationToast < 0 ? -1 : validate.IndexOf("return false;", validationToast, StringComparison.Ordinal);

        int createStart = source.IndexOf("private AppTab CreateAndInsertTab", StringComparison.Ordinal);
        Assert.That(createStart, Is.GreaterThanOrEqualTo(0));
        string create = SliceMethodBody(source, createStart);

        int findOpenStart = source.IndexOf("private int FindOpenFileTabIndex", StringComparison.Ordinal);
        Assert.That(findOpenStart, Is.GreaterThanOrEqualTo(0));
        string findOpen = SliceMethodBody(source, findOpenStart);
        int normalizeStart = source.IndexOf("private static string NormalizeOpenFilePathForComparison", StringComparison.Ordinal);
        Assert.That(normalizeStart, Is.GreaterThanOrEqualTo(0));
        string normalize = SliceMethodBody(source, normalizeStart);

        int openFileStart = source.IndexOf("public void OpenFileInNewTab(", StringComparison.Ordinal);
        Assert.That(openFileStart, Is.GreaterThanOrEqualTo(0));
        string openFile = SliceMethodBody(source, openFileStart);
        int openFileDedup = openFile.IndexOf("FindOpenFileTabIndex(filePath)", StringComparison.Ordinal);
        int openFileActivate = openFileDedup < 0 ? -1 : openFile.IndexOf("ActivateTab(_tabs[alreadyOpenIndex]);", openFileDedup, StringComparison.Ordinal);
        int openFileAdd = openFileActivate < 0 ? -1 : openFile.IndexOf("_tabs.Add(tab);", openFileActivate, StringComparison.Ordinal);

        int navigateStart = source.IndexOf("public void NavigateActiveTabToFile(", StringComparison.Ordinal);
        Assert.That(navigateStart, Is.GreaterThanOrEqualTo(0));
        string navigate = SliceMethodBody(source, navigateStart);
        int navigateDedup = navigate.IndexOf("FindOpenFileTabIndex(filePath)", StringComparison.Ordinal);
        int navigateActivate = navigateDedup < 0 ? -1 : navigate.IndexOf("ActivateTab(_tabs[alreadyOpenIndex]);", navigateDedup, StringComparison.Ordinal);
        int navigateFrame = navigateActivate < 0 ? -1 : navigate.IndexOf("ActiveFrame?.Navigate(", navigateActivate, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            // Chord shape: Ctrl probed first, Alt excluded before any
            // ownership, Shift+T strictly ahead of plain T in one chain.
            Assert.That(ctrlProbe, Is.GreaterThanOrEqualTo(0),
                "shell chords must be limited to Ctrl-qualified input");
            Assert.That(altGuard, Is.GreaterThan(ctrlProbe),
                "the Alt/AltGr exclusion must be evaluated inside the Ctrl-qualified handler");
            Assert.That(firstHandled, Is.GreaterThan(altGuard),
                "an Alt-qualified keypress must leave before any e.Handled assignment so the input bubbles on untouched");
            Assert.That(preChord, Does.Contain("ModifierKeys.Alt"),
                "the pre-chord slice must prove the Alt probe itself loaded before ownership absence is meaningful");
            Assert.That(preChord, Does.Not.Match(@"e\.Handled\s*=\s*true"),
                "no chord may be owned before the Shift+T branch — ownership is per-branch after the Alt guard");
            Assert.That(shiftCapture, Is.GreaterThanOrEqualTo(0));
            Assert.That(shiftTBranch, Is.GreaterThan(shiftCapture),
                "Ctrl+Shift+T must be distinguished through the captured Shift state");
            Assert.That(plainTBranch, Is.GreaterThan(shiftTBranch),
                "plain Ctrl+T must be an else-if sibling after Ctrl+Shift+T, never an independent re-match");
            Assert.That(closeWBranch, Is.GreaterThan(plainTBranch),
                "Ctrl+W must remain an else-if sibling after the T branches");
            Assert.That(tabCycleBranch, Is.GreaterThan(closeWBranch),
                "Ctrl+Tab must remain the final else-if sibling in the same exclusive chain");

            foreach (var (body, name) in new[]
            {
                (shiftTChord, "Ctrl+Shift+T branch"),
                (plainTChord, "plain Ctrl+T branch")
            })
            {
                Assert.That(body, Is.Not.Empty,
                    $"the shell chord chain must expose a sliceable {name}");
            }

            Assert.That(shiftTHandled, Is.GreaterThanOrEqualTo(0),
                "Ctrl+Shift+T must mark the chord handled even when the workflow gate refuses the action");
            Assert.That(shiftTGate, Is.GreaterThan(shiftTHandled),
                "Ctrl+Shift+T ownership must be established before the workflow-gate return");
            Assert.That(shiftTReopen, Is.GreaterThan(shiftTGate),
                "the reopen invocation must be unreachable until the workflow gate passes");
            Assert.That(plainTHandled, Is.GreaterThanOrEqualTo(0),
                "plain Ctrl+T must mark the chord handled even when creation is gated");
            Assert.That(plainTGate, Is.GreaterThan(plainTHandled),
                "plain Ctrl+T ownership must be established before the workflow-gate return");
            Assert.That(plainTCreate, Is.GreaterThan(plainTGate),
                "the new-tab creation must be unreachable until the workflow gate passes");

            // Reopen: gates, pop consumption, dedup-before-validation reuse
            // (a live document is valid regardless of disk state — WinUI
            // parity), recents promotion on both paths, clamped index.
            Assert.That(workflowGate, Is.GreaterThanOrEqualTo(0),
                "reopen must respect the same in-flight close workflow gate as tab creation");
            Assert.That(reopen, Does.Contain("_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0"),
                "reopen must enforce the full window/navigation/tab-close creation gate");
            Assert.That(popIndex, Is.GreaterThan(workflowGate),
                "history must not be consumed before the workflow gates pass");
            Assert.That(reopenDedup, Is.GreaterThan(popIndex),
                "the dedup probe must run after the LIFO pop so the consumed entry cannot trap older history");
            Assert.That(reopenDedupPromote, Is.GreaterThan(reopenDedup),
                "a dedup-activated reopen is still an explicit open gesture and must promote the path in recents inside the branch");
            Assert.That(reopenDedupActivate, Is.GreaterThan(reopenDedupPromote),
                "an already-open path must activate its existing tab instead of duplicating");
            Assert.That(validateCall, Is.GreaterThan(reopenDedupActivate),
                "the disk probe must run only after the dedup branch — an already-open live document must never hit a file-not-found refusal for being deleted on disk");
            Assert.That(reopenPromotion, Is.GreaterThan(validateCall),
                "a file reopen is an explicit open gesture and must promote the path in recents after validation");
            Assert.That(reopenCreate, Is.GreaterThan(reopenPromotion),
                "only a non-duplicate validated path may reach shell creation");
            Assert.That(reopen, Does.Match(@"Math\.Min\(\s*closedTab\.TabStripIndex\s*,\s*_tabs\.Count\s*\)"),
                "the original strip index must be clamped rather than always appending");
            Assert.That(reopen, Does.Match(
                @"filePath\s*:\s*null[\s\S]*?title\s*:\s*null[\s\S]*?icon\s*:\s*null"),
                "Home reopen must recompute the current localized title/icon instead of restoring a stale-locale snapshot");
            Assert.That(reopen, Does.Match(
                @"filePath\s*:\s*closedTab\.FilePath[\s\S]*?title\s*:\s*closedTab\.Title[\s\S]*?icon\s*:\s*closedTab\.Icon"),
                "file reopen must restore the recorded metadata snapshot");
            Assert.That(reopen, Does.Match(@"filePath\s*:\s*null[\s\S]*?activate\s*:\s*true"),
                "Home reopen must activate the restored tab rather than leaving an invisible surface");
            Assert.That(reopen, Does.Match(@"filePath\s*:\s*closedTab\.FilePath[\s\S]*?activate\s*:\s*true"),
                "file reopen must activate the restored tab rather than leaving an invisible surface");

            // Validation probe: typed missing/access mappings collapse into
            // one terminal catch-all with localized refusal feedback.
            Assert.That(validate, Does.Contain("File.OpenRead(filePath)"),
                "an unreadable file must be refused before shell creation");
            Assert.That(validate, Does.Contain("Home.ErrorFileNotFound"),
                "missing-file feedback must use the existing localized catalog key");
            Assert.That(validate, Does.Contain("Home.ErrorAccessDenied"),
                "unopenable-file feedback must use the existing localized catalog key");
            Assert.That(missingFileCatch, Is.GreaterThanOrEqualTo(0),
                "the validation probe must retain its filtered missing-file mapping");
            Assert.That(accessCatch, Is.GreaterThan(missingFileCatch),
                "the validation probe must retain its filtered access/io failure mapping");
            Assert.That(terminalCatch, Is.GreaterThan(accessCatch),
                "a terminal catch-all must prevent unexpected probe/handler exceptions escaping into the KeyDown chain");
            Assert.That(validationToast, Is.GreaterThan(terminalCatch),
                "the catch-all must collapse to the same localized refusal feedback rather than crashing");
            Assert.That(validationRefusal, Is.GreaterThan(validationToast),
                "every validation failure shape must terminate in a false refusal");

            // Shared construction clamps the insertion index and rebuilds
            // the strip for both Home and file surfaces.
            Assert.That(create, Does.Match(@"Math\.Min\(\s*insertionIndex\s*,\s*_tabs\.Count\s*\)"));
            Assert.That(create, Does.Match(@"_tabs\.Insert\(\s*boundedInsertionIndex\s*,\s*tab\s*\)"),
                "tab construction must insert at the requested restored index");
            Assert.That(create, Does.Contain("RebuildTabBar();"),
                "the insertion must rebuild the strip so the restored position is visible");
            Assert.That(create, Does.Contain("frame.Navigate(new HomePage())"));
            Assert.That(create, Does.Contain("frame.Navigate(new EditorPage(filePath))"));

            // Dedup: the symmetric raw/normalized ordinal-ignore-case pair
            // inside the probe, plus one probe call in every open entry point.
            Assert.That(normalize, Does.Contain("Path.GetFullPath"),
                "equivalent spellings must canonicalize before comparison");
            Assert.That(findOpen, Does.Contain("string.Equals(candidatePath, filePath, StringComparison.OrdinalIgnoreCase)"),
                "raw-vs-raw comparison must survive so an unnormalizable path still dedupes against itself");
            Assert.That(findOpen, Does.Contain("string.Equals(NormalizeOpenFilePathForComparison(candidatePath), normalizedPath, StringComparison.OrdinalIgnoreCase)"),
                "normalized-vs-normalized comparison must collapse equivalent spellings symmetrically");
            Assert.That(reopen, Does.Contain("FindOpenFileTabIndex(closedTab.FilePath)"),
                "reopen must dedup against already-open tabs");
            Assert.That(openFileDedup, Is.GreaterThanOrEqualTo(0),
                "OpenFileInNewTab must dedup against already-open tabs");
            Assert.That(openFileActivate, Is.GreaterThan(openFileDedup),
                "the file-open dedup hit must activate the existing tab");
            Assert.That(openFileAdd, Is.GreaterThan(openFileActivate),
                "a duplicate activation must return before any new tab is constructed");
            Assert.That(navigateDedup, Is.GreaterThanOrEqualTo(0),
                "NavigateActiveTabToFile must dedup against already-open tabs");
            Assert.That(navigateActivate, Is.GreaterThan(navigateDedup),
                "the active-tab-navigation dedup hit must activate the existing tab");
            Assert.That(navigateFrame, Is.GreaterThan(navigateActivate),
                "a duplicate activation must return before the current tab is navigated");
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

    private static string SliceMethodBody(string source, int methodStart)
    {
        // Methods in this codebase are members at 8-space indentation; the
        // body ends at the next member declaration (or the final closing
        // braces of the class). Every accessibility modifier that can start
        // a member is a terminator — omitting internal/protected lets one
        // method's slice bleed into a neighbor and quietly satisfy assertions
        // with the wrong member's text. Good enough for source-contract slicing.
        int end = -1;
        foreach (string terminator in new[]
        {
            "\n        private ",
            "\n        public ",
            "\n        internal ",
            "\n        protected "
        })
        {
            int candidate = source.IndexOf(terminator, methodStart + 1, StringComparison.Ordinal);
            if (candidate >= 0 && (end < 0 || candidate < end))
                end = candidate;
        }

        int classEnd = source.LastIndexOf('}');
        if (end < 0)
            end = classEnd >= 0 ? classEnd : source.Length;
        return source.Substring(methodStart, end - methodStart);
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
