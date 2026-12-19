using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Caelum.Tests;

/// <summary>
/// V7 “Mica Studio” cross-surface experience contracts. These tests pin
/// the small set of user-facing/resource contracts that cannot be executed
/// without a WinUI UI thread: design-token presence, keyboard-focus visuals,
/// system-accent plumbing, smooth/reduced motion decisions, and the local
/// browser prototype's dependency boundary.
/// </summary>
[TestFixture]
public sealed class WinUiV7ExperienceSourceTests
{
    [Test]
    public void MethodBodySlicerStopsAtEveryMemberAccessibilityBoundary()
    {
        // This fixture's ordering assertions are only as strong as the method
        // slices they measure. The slicer must fail closed at internal and
        // protected members exactly like private/public ones; otherwise one
        // method can bleed into its neighbor and borrow the text being pinned.
        string source = string.Join("\n", new[]
        {
            "class SyntheticSliceHost",
            "{",
            "        private void BeforeInternal() { }",
            "        internal void InternalMember() { }",
            "        private void BeforeProtected() { }",
            "        protected void ProtectedMember() { }",
            "        private void BeforePublic() { }",
            "        public void PublicMember() { }",
            "        private void BeforePrivate() { }",
            "        private void PrivateMember() { }",
            "}"
        });

        Assert.Multiple(() =>
        {
            foreach (var (methodName, neighborName) in new[]
            {
                ("BeforeInternal", "InternalMember"),
                ("BeforeProtected", "ProtectedMember"),
                ("BeforePublic", "PublicMember"),
                ("BeforePrivate", "PrivateMember")
            })
            {
                int methodStart = source.IndexOf($"private void {methodName}", StringComparison.Ordinal);
                Assert.That(methodStart, Is.GreaterThanOrEqualTo(0),
                    $"synthetic source must contain {methodName}");
                string slice = SliceMethodBody(source, methodStart);
                Assert.That(slice, Does.Contain(methodName),
                    $"the {methodName} slice must load its own method text");
                Assert.That(slice, Does.Not.Contain(neighborName),
                    $"the {methodName} slice must stop before the {neighborName} member boundary");
            }
        });
    }

    [Test]
    public void JavaScriptBlockSlicerFailsClosedForUnbalancedBlocks()
    {
        // Prototype listener/function assertions must never be satisfied by
        // an accidental whole-tail slice when a block terminator is missing.
        string balanced = "function works() { if (x) { y(); } }";
        string unbalanced = "function broken() { if (x) { y(); ";

        Assert.Multiple(() =>
        {
            Assert.That(SliceJavaScriptFunction(balanced, "works"), Is.Not.Empty,
                "the balanced control case proves the JavaScript slicer can load a real block");
            Assert.That(SliceJavaScriptFunction(unbalanced, "broken"), Is.Empty,
                "an unterminated JavaScript block must fail closed instead of widening to trailing source");
        });
    }

    [Test]
    public void MicaStudioDesignTokensAreDeclaredAndRewritten()
    {
        string app = ReadWinUi("App.xaml");
        string themeService = ReadWinUi("Services", "WinUiThemeService.cs");

        Assert.Multiple(() =>
        {
            foreach (string key in new[]
            {
                "ThemeRadiusPaper",
                "ThemePaperBorderBrush",
                "ThemeToolbarTranslucentBrush",
                "ThemeOverlayTranslucentBrush",
                "MotionDurationFast",
                "MotionDurationBase",
                "MotionDurationSlow"
            })
            {
                Assert.That(app, Does.Contain($"x:Key=\"{key}\""),
                    $"App.xaml must declare {key}");
                if (!key.StartsWith("MotionDuration", StringComparison.Ordinal))
                    Assert.That(themeService, Does.Contain($"resources[\"{key}\"]"),
                        $"WinUiThemeService must rewrite {key} on every palette apply");
            }

            Assert.That(themeService, Does.Contain("resources[\"MotionDurationFast\"]"));
            Assert.That(themeService, Does.Contain("resources[\"MotionDurationBase\"]"));
            Assert.That(themeService, Does.Contain("resources[\"MotionDurationSlow\"]"));
        });
    }

    [Test]
    public void ThemeServiceHasAMotionHierarchyAndSafeSystemAccentPath()
    {
        string source = ReadWinUi("Services", "WinUiThemeService.cs");

        Assert.Multiple(() =>
        {
            Assert.That(source, Does.Contain("enum MotionSpeed"));
            Assert.That(source, Does.Contain("GetAnimationDuration(MotionSpeed"));
            Assert.That(source, Does.Contain("UIColorType.Accent"));
            Assert.That(source, Does.Contain("TryGetSystemAccent"));
            Assert.That(source, Does.Contain("IsHighContrast"),
                "system accent derivation must remain high-contrast aware");
            Assert.That(source, Does.Match("BlendColors|BlendColor|MixColors"),
                "accent hover/pressed/selection states need deterministic color blending");
        });
    }

    [Test]
    public void DangerButtonForegroundIsAPerThemeSemanticToken()
    {
        string app = ReadWinUi("App.xaml");
        string themeService = ReadWinUi("Services", "WinUiThemeService.cs");
        string dialogService = ReadWinUi("Services", "WinUiDialogService.cs");

        int styleStart = app.IndexOf("x:Key=\"DialogDangerButtonStyle\"", StringComparison.Ordinal);
        int styleEnd = styleStart < 0 ? -1 : app.IndexOf("</Style>", styleStart, StringComparison.Ordinal);
        Assert.That(styleStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(styleEnd, Is.GreaterThan(styleStart));
        string style = app.Substring(styleStart, styleEnd - styleStart);

        Assert.Multiple(() =>
        {
            // Dark and high-contrast danger fills can be LIGHT, so the
            // filled confirm button's foreground is a semantic token the
            // theme service re-resolves per theme/HC — never fixed white.
            Assert.That(app, Does.Contain("x:Key=\"ThemeDangerForegroundBrush\""),
                "App.xaml must declare the danger foreground placeholder");
            Assert.That(themeService, Does.Contain("resources[\"ThemeDangerForegroundBrush\"]"),
                "WinUiThemeService must rewrite the danger foreground on every apply");
            Assert.That(style, Does.Match(
                "Property=\"Foreground\"\\s+Value=\"\\{ThemeResource ThemeDangerForegroundBrush\\}\""),
                "the danger button style must bind the semantic foreground token");
            Assert.That(style, Does.Not.Contain("Value=\"White\""),
                "a fixed white foreground is illegible on the light dark/HC danger fills");
            Assert.That(dialogService, Does.Contain("ThemeDangerForegroundBrush"),
                "the code-built fallback style must resolve the same token");
        });
    }

    [Test]
    public void SystemAccentDerivationFloorsCriticalPairContrast()
    {
        string source = ReadWinUi("Services", "WinUiThemeService.cs");

        int start = source.IndexOf("private static void ApplySystemAccentDerivation", StringComparison.Ordinal);
        int end = start < 0 ? -1 : source.IndexOf("private static Color TryGetSystemAccent", start, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0));
        Assert.That(end, Is.GreaterThan(start));
        string derivation = source.Substring(start, end - start);
        int selectionFloor = derivation.IndexOf("selectionForeground = EnsureContrast(", StringComparison.Ordinal);
        int inkFloor = derivation.IndexOf("inkAccent = EnsureContrast(", StringComparison.Ordinal);
        int selectionWrite = derivation.IndexOf("resources[\"ThemeSelectionForegroundBrush\"]", StringComparison.Ordinal);
        int inkWrite = derivation.IndexOf("resources[\"ThemeInkBrush\"]", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            // Pale system accents (yellow/white/light green) derive an
            // illegible selection foreground and vanishing ink without a
            // floor — the derivation must pass both critical pairs through
            // a deterministic WCAG contrast guard BEFORE either color reaches
            // the resource dictionary. Those ordering checks are deliberately
            // scoped to this method slice, not to coincidental whole-file text.
            Assert.That(source, Does.Contain("RelativeLuminance"));
            Assert.That(source, Does.Contain("ContrastRatio"));
            Assert.That(derivation, Does.Match("selectionForeground\\s*=\\s*EnsureContrast\\("),
                "the selection foreground must be floored against its own wash");
            Assert.That(derivation, Does.Match("inkAccent\\s*=\\s*EnsureContrast\\("),
                "the ink accent must be floored against paper");
            Assert.That(selectionFloor, Is.GreaterThanOrEqualTo(0));
            Assert.That(inkFloor, Is.GreaterThanOrEqualTo(0),
                "both critical-pair floors must exist inside the derivation method slice");
            Assert.That(selectionWrite, Is.GreaterThan(selectionFloor),
                "the floored selection foreground must be what is written to resources");
            Assert.That(inkWrite, Is.GreaterThan(inkFloor),
                "the floored ink accent must be what is written to resources");
        });
    }

    [Test]
    public void OsPreferenceRefreshReappliesForEveryRequestedTheme()
    {
        string source = ReadWinUi("Services", "WinUiThemeService.cs");

        int start = source.IndexOf("public static void RefreshSystemPreferences()", StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0));
        string body = source.Substring(start, Math.Min(600, source.Length - start));

        Assert.Multiple(() =>
        {
            // Explicit Light/Dark still consume OS inputs (system accent
            // derivation, motion/transparency probes), so neither the
            // public refresh nor the dispatcher marshalling may skip them.
            Assert.That(body, Does.Contain("Apply(RequestedTheme"),
                "the refresh must re-apply the requested configuration");
            Assert.That(body, Does.Not.Contain("RequestedTheme =="),
                "the refresh must not gate on System/HighContrast");
            Assert.That(source, Does.Not.Contain("RequestedTheme != \"System\" && !IsHighContrast"),
                "the OS-callback marshalling must not early-return for explicit themes");
        });
    }

    [Test]
    public void CustomShellAndEditorTemplatesExposeSystemFocusVisuals()
    {
        string main = ReadWinUi("MainWindow.xaml");
        string editor = ReadWinUi("Pages", "EditorPage.xaml");

        Assert.Multiple(() =>
        {
            Assert.That(CountOccurrences(main, "Property=\"UseSystemFocusVisuals\" Value=\"True\""),
                Is.GreaterThanOrEqualTo(5),
                "shell chrome styles must opt back into visible system focus");
            Assert.That(CountOccurrences(main, "Property=\"FocusVisualMargin\""),
                Is.GreaterThanOrEqualTo(3),
                "dense shell controls need explicit focus margins");
            Assert.That(CountOccurrences(editor, "Property=\"UseSystemFocusVisuals\" Value=\"True\""),
                Is.GreaterThanOrEqualTo(4),
                "editor toolbar/sidebar styles must opt back into visible system focus");
            Assert.That(CountOccurrences(editor, "Property=\"FocusVisualMargin\""),
                Is.GreaterThanOrEqualTo(2),
                "dense editor controls need explicit focus margins");
        });
    }

    [Test]
    public void ToastIsAPoliteLiveRegionWithoutChangingItsAutomationIdentity()
    {
        string main = ReadWinUi("MainWindow.xaml");
        string window = ReadWinUi("MainWindow.xaml.cs");
        int showStart = window.IndexOf("public void ShowToast", StringComparison.Ordinal);
        int showEnd = window.IndexOf("private async Task DismissToastAfterDelayAsync", showStart, StringComparison.Ordinal);
        Assert.That(showStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(showEnd, Is.GreaterThan(showStart));
        string showToast = window.Substring(showStart, showEnd - showStart);
        int visibleIndex = showToast.IndexOf("ToastBorder.Visibility = Visibility.Visible", StringComparison.Ordinal);
        int messageIndex = showToast.IndexOf("ToastText.Text = toastMessage", visibleIndex, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(main, Does.Contain("AutomationProperties.AutomationId=\"ToastText\""));
            Assert.That(main, Does.Match(
                "(?s)(x:Name=\"Toast(?:Border|Text)\"[^>]*AutomationProperties\\.LiveSetting=\"Polite\"|AutomationProperties\\.LiveSetting=\"Polite\"[^>]*x:Name=\"Toast(?:Border|Text)\")"),
                "the stable toast element must expose a polite live region");
            Assert.That(main, Does.Contain("x:Name=\"ToastBorder\""));
            Assert.That(main, Does.Contain("IsHitTestVisible=\"False\""),
                "toast chrome must remain noninteractive");
            Assert.That(visibleIndex, Is.GreaterThanOrEqualTo(0),
                "ShowToast must make the live-region subtree visible before mutating it");
            Assert.That(messageIndex, Is.GreaterThan(visibleIndex),
                "the live-region text update must follow visibility restoration");
            Assert.That(showToast, Does.Contain("wasVisible && sameText"),
                "repeated identical toasts need an explicit re-announcement path");
        });
    }

    [Test]
    public void PageCardsUseThePaperRadiusAndNeutralHairlineWithoutTintingPaper()
    {
        string xaml = ReadWinUi("Controls", "PdfPageControl.xaml");

        Assert.Multiple(() =>
        {
            Assert.That(xaml, Does.Contain("CornerRadius=\"{ThemeResource ThemeRadiusPaper}\""));
            Assert.That(xaml, Does.Contain("BorderBrush=\"{ThemeResource ThemePaperBorderBrush}\""));
            Assert.That(xaml, Does.Contain("x:Name=\"PageGrid\" Background=\"White\""));
            Assert.That(xaml, Does.Contain("<ThemeShadow/>"));
        });
    }

    [Test]
    public void FloatingToolbarDoesNotPaintScrollbarsInsideThePill()
    {
        string editor = ReadWinUi("Pages", "EditorPage.xaml");
        int toolbarStart = editor.IndexOf("<Border x:Name=\"ToolbarBorder\"", StringComparison.Ordinal);
        int toolbarEnd = editor.IndexOf("<!-- Custom document navigation rail.", toolbarStart, StringComparison.Ordinal);
        Assert.That(toolbarStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(toolbarEnd, Is.GreaterThan(toolbarStart));
        string toolbar = editor.Substring(toolbarStart, toolbarEnd - toolbarStart);

        Assert.Multiple(() =>
        {
            Assert.That(toolbar, Does.Contain("x:Name=\"ToolbarItemsScrollViewer\""));
            Assert.That(toolbar, Does.Not.Contain("HorizontalScrollBarVisibility=\"Auto\""));
            Assert.That(toolbar, Does.Not.Contain("VerticalScrollBarVisibility=\"Auto\""));
            Assert.That(toolbar, Does.Contain("HorizontalScrollBarVisibility=\"Hidden\""));
        });
    }

    [Test]
    public void PreviewKeyDownLetsTheInlineEditorsOwnEscape()
    {
        string editor = ReadWinUi("Pages", "EditorPage.xaml.cs");

        // PreviewKeyDown TUNNELS ahead of the focused control's bubbling
        // KeyDown, so an unconditional Escape sweep marks the key handled
        // before ZoomTextBox/PageNumberTextBox/PdfSearchTextBox ever see it —
        // their discard/cancel/close branches go unreachable and the later
        // focus-loss commit can apply the very input Escape was meant to
        // abandon. The exemption must run as a sibling branch AHEAD of the
        // sweep (the sweep's own shape is ordering-pinned in the immersive
        // lane), keyed on the focused INSTANCE so unrelated focus targets —
        // annotation editors, page chrome — still hit the sweep. These
        // positions are intentionally measured inside the PreviewKeyDown
        // method slice, never over the whole file.
        int previewStart = editor.IndexOf("private void EditorPage_PreviewKeyDown", StringComparison.Ordinal);
        Assert.That(previewStart, Is.GreaterThanOrEqualTo(0), "EditorPage_PreviewKeyDown missing");
        string preview = SliceMethodBody(editor, previewStart);
        int sweep = preview.IndexOf("CloseTransientUi(\"escape\")", StringComparison.Ordinal);
        Assert.That(sweep, Is.GreaterThanOrEqualTo(0), "generic Escape sweep missing");
        int zoomGuard = preview.IndexOf("ReferenceEquals(escapeFocus, ZoomTextBox)", StringComparison.Ordinal);
        int jumpGuard = preview.IndexOf("ReferenceEquals(escapeFocus, PageNumberTextBox)", StringComparison.Ordinal);
        int searchGuard = preview.IndexOf("ReferenceEquals(escapeFocus, PdfSearchTextBox)", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(preview, Is.Not.Empty,
                "the Escape ownership assertions must run against the real PreviewKeyDown slice");
            Assert.That(zoomGuard, Is.GreaterThanOrEqualTo(0),
                "no focused-instance Escape exemption for the zoom editor");
            Assert.That(jumpGuard, Is.GreaterThanOrEqualTo(0),
                "no focused-instance Escape exemption for the page-jump editor");
            Assert.That(searchGuard, Is.GreaterThanOrEqualTo(0),
                "no focused-instance Escape exemption for the document search editor");
            Assert.That(zoomGuard, Is.LessThan(sweep),
                "the zoom-editor Escape exemption must run ahead of the generic sweep");
            Assert.That(jumpGuard, Is.LessThan(sweep),
                "the page-jump Escape exemption must run ahead of the generic sweep");
            Assert.That(searchGuard, Is.LessThan(sweep),
                "the search-editor Escape exemption must run ahead of the generic sweep");

            // The control-first discard/cancel/close paths themselves must
            // survive in the bubbling handlers the exemption relinquishes Escape to.
            Assert.That(editor, Does.Contain("private void ZoomTextBox_KeyDown"));
            Assert.That(editor, Does.Contain("private void PageNumberTextBox_KeyDown"));
            Assert.That(editor, Does.Contain("private void PdfSearchTextBox_KeyDown"));
            Assert.That(editor, Does.Contain("EndPageJumpEdit"));
        });
    }

    [Test]
    public void DiscretePageJumpsAreSmoothOnlyWhenOsAnimationIsEnabled()
    {
        string editor = ReadWinUi("Pages", "EditorPage.xaml.cs");
        int start = editor.IndexOf("private void JumpToPage(int pageIndex)", StringComparison.Ordinal);
        int end = editor.IndexOf("private void PreviousPageButton_Click", start, StringComparison.Ordinal);
        Assert.That(start, Is.GreaterThanOrEqualTo(0));
        Assert.That(end, Is.GreaterThan(start));
        string body = editor.Substring(start, end - start);

        Assert.Multiple(() =>
        {
            Assert.That(body, Does.Contain("WinUiThemeService.ShouldAnimate"));
            Assert.That(body, Does.Contain("disableAnimation: !WinUiThemeService.ShouldAnimate"));
            Assert.That(body, Does.Not.Contain("disableAnimation: true"));
            Assert.That(body, Does.Contain("SetPendingPageJump(pageIndex, targetOffset)"),
                "the jump target must become the effective page while the animated scroll is in flight");
            Assert.That(body, Does.Contain("bool changeStarted = PdfScrollViewer.ChangeView"),
                "a ChangeView refusal must retire the pending target instead of leaking it");

            int currentStart = editor.IndexOf("private int GetCurrentPageIndex()", StringComparison.Ordinal);
            Assert.That(currentStart, Is.GreaterThanOrEqualTo(0));
            string currentBody = SliceMethodBody(editor, currentStart);
            Assert.That(currentBody, Does.Contain("_pendingPageJumpIndex"),
                "every current-page consumer must resolve the in-flight jump target");
            Assert.That(editor, Does.Contain("PdfScrollViewer_ViewChanging"),
                "a user view change must be able to supersede the pending jump");
            Assert.That(editor, Does.Contain("ClearPendingPageJump();"),
                "load/zoom/success paths need one deterministic invalidation primitive");
        });
    }

    [Test]
    public void KeyboardFocusRevealsInactiveTabCloseAffordances()
    {
        string appTab = ReadWinUi("Models", "AppTab.cs");
        string window = ReadWinUi("MainWindow.xaml.cs");

        Assert.Multiple(() =>
        {
            Assert.That(appTab, Does.Contain("IsKeyboardFocusWithin"));
            Assert.That(appTab, Does.Match(
                "CloseButtonHitTestVisible[\\s\\S]*_isKeyboardFocusWithin|_isKeyboardFocusWithin[\\s\\S]*CloseButtonHitTestVisible"),
                "keyboard focus must participate in the close-button hit-test predicate");
            Assert.That(window, Does.Contain("FocusManager.GettingFocus"));
            Assert.That(window, Does.Contain("FindOwningTab"),
                "focus tracking must resolve the tab that owns the focused element");
        });
    }

    [Test]
    public void TabStripPinsNewTabButtonOutsideOverflowScrollLane()
    {
        string main = ReadWinUi("MainWindow.xaml");
        string window = ReadWinUi("MainWindow.xaml.cs");
        int scrollerStart = main.IndexOf("<ScrollViewer x:Name=\"TabStripScroller\"", StringComparison.Ordinal);
        int scrollerEnd = main.IndexOf("</ScrollViewer>", scrollerStart, StringComparison.Ordinal);
        Assert.That(scrollerStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(scrollerEnd, Is.GreaterThan(scrollerStart));
        string scrollLane = main.Substring(scrollerStart, scrollerEnd - scrollerStart);
        int newTabIndex = main.IndexOf("x:Name=\"NewTabButton\"", scrollerEnd, StringComparison.Ordinal);
        int listStart = main.IndexOf("<ListView x:Name=\"TabStrip\"", scrollerStart, StringComparison.Ordinal);
        int listStartEnd = main.IndexOf('>', listStart);
        Assert.That(listStart, Is.GreaterThan(scrollerStart));
        Assert.That(listStartEnd, Is.GreaterThan(listStart));
        string listStartTag = main.Substring(listStart, listStartEnd - listStart);

        Assert.Multiple(() =>
        {
            Assert.That(scrollLane, Does.Contain("x:Name=\"TabStrip\""));
            Assert.That(scrollLane, Does.Not.Contain("x:Name=\"NewTabButton\""),
                "overflow scrolling must never carry the pinned new-tab button off-screen");
            Assert.That(newTabIndex, Is.GreaterThan(scrollerEnd),
                "the pinned new-tab button must remain outside the scrolling lane");
            Assert.That(main, Does.Contain("AutomationProperties.AutomationId=\"NewTabButton\""));
            Assert.That(listStartTag, Does.Contain("PointerWheelChanged=\"TabStrip_PointerWheelChanged\""),
                "wheel input does not bubble out of a ListView, so the strip itself needs the hook");
            Assert.That(main.IndexOf("PointerWheelChanged=\"TabStrip_PointerWheelChanged\"", StringComparison.Ordinal),
                Is.LessThan(scrollerStart),
                "the pill template needs the earliest wheel hook because ListView wheel routing is unreliable");
            Assert.That(window, Does.Contain("scroller.ChangeView"),
                "the hidden-scrollbar lane needs a practical horizontal wheel affordance");
            Assert.That(window, Does.Contain("disableAnimation: !WinUiThemeService.ShouldAnimate"),
                "wheel scrolling must keep the reduced-motion contract");
        });
    }

    [Test]
    public void TabCloseRestoresFocusAndRetiresPillAnimationsSafely()
    {
        string main = ReadWinUi("MainWindow.xaml");
        string window = ReadWinUi("MainWindow.xaml.cs");

        Assert.Multiple(() =>
        {
            Assert.That(window, Does.Contain("EnsureActiveTabSelection"),
                "overlapping closes need an explicit activation/selection repair path");
            Assert.That(window, Does.Contain("_tabCloseWorkflows.Contains(tab)"),
                "activation may be blocked for the closing tab itself, not for unrelated live tabs");
            Assert.That(window, Does.Contain("QueueTabStripFocusRestore"));
            Assert.That(window, Does.Contain("focusAtCloseStart"),
                "Ctrl+W focus must be captured before close preparation disables the editor");
            Assert.That(window, Does.Contain("!ReferenceEquals(focusedNow, focusBeforeRemoval)"),
                "a focus restore must yield when the framework or user already moved focus");
            Assert.That(window, Does.Contain("FocusState.Keyboard"),
                "replacement-tab focus must be a real keyboard focus target");
            Assert.That(window, Does.Contain("SyncTabSelection(_activeTab)"),
                "refused activation must re-sync rather than leave visual selection orphaned");
            Assert.That(window, Does.Contain("StopRetainedStoryboard"),
                "rapid hover/press must stop the prior per-pill storyboard before retriggering");
            Assert.That(main, Does.Contain("ContainerContentChanging=\"TabStrip_ContainerContentChanging\""),
                "recycled pill containers must reset held hover/press visuals");
        });
    }

    [Test]
    public void TabTitlesUseXamlEllipsisInsideABoundedPill()
    {
        string main = ReadWinUi("MainWindow.xaml");
        string appTab = ReadWinUi("Models", "AppTab.cs");

        Assert.Multiple(() =>
        {
            Assert.That(appTab, Does.Not.Contain("Substring(0, 17)"),
                "model title truncation double-truncates before the XAML ellipsis");
            Assert.That(appTab, Does.Contain("DisplayTitle => _title"),
                "the model should expose the full title and leave truncation visual");
            Assert.That(main, Does.Contain("TextTrimming=\"CharacterEllipsis\""));
            Assert.That(main, Does.Contain("MaxWidth=\"200\""),
                "long titles must stay inside a bounded pill instead of consuming the strip");
        });
    }

    [Test]
    public void TabCloseRollbackUsesReleaseStartedBookkeeping()
    {
        string window = ReadWinUi("MainWindow.xaml.cs");
        int closeStart = window.IndexOf("private async void CloseTab", StringComparison.Ordinal);
        int closeEnd = window.IndexOf("private async Task ContinueTimedOutTabCloseAsync", closeStart, StringComparison.Ordinal);
        Assert.That(closeStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(closeEnd, Is.GreaterThan(closeStart));
        string closeTab = window.Substring(closeStart, closeEnd - closeStart);

        Assert.Multiple(() =>
        {
            Assert.That(closeTab, Does.Match(
                @"\w+\.Add\(prepared\);\s*Task<bool> releaseTask = prepared\.ReleaseResourcesAsync\(\);"),
                "release ownership must be recorded before native cleanup begins");
            Assert.That(closeTab, Does.Match(
                @"foreach \(var prepared in preparedEditors\)[\s\S]*?if \(!\w+\.Contains\(prepared\)\)[\s\S]*?TryCancelClosePreparation\(prepared\)"),
                "a faulted release must not strand prepared editors whose release never began");
        });
    }

    [Test]
    public void ClosedTabHistoryIsMetadataOnlyAndRecordedOnlyAfterSuccessfulRemoval()
    {
        string window = ReadWinUi("MainWindow.xaml.cs");

        int snapshotStart = window.IndexOf("private sealed record ClosedTabSnapshot", StringComparison.Ordinal);
        Assert.That(snapshotStart, Is.GreaterThanOrEqualTo(0));
        int snapshotEnd = window.IndexOf(");", snapshotStart, StringComparison.Ordinal);
        Assert.That(snapshotEnd, Is.GreaterThan(snapshotStart));
        string snapshot = window.Substring(snapshotStart, snapshotEnd - snapshotStart);

        int recordStart = window.IndexOf("private void RecordClosedTab", StringComparison.Ordinal);
        Assert.That(recordStart, Is.GreaterThanOrEqualTo(0));
        string record = SliceMethodBody(window, recordStart);

        int removalStart = window.IndexOf("private void RemoveTabAfterResourcesReleased", StringComparison.Ordinal);
        Assert.That(removalStart, Is.GreaterThanOrEqualTo(0));
        string removal = SliceMethodBody(window, removalStart);
        int originalIndexCapture = removal.IndexOf("int originalTabStripIndex = _tabs.IndexOf(tab);", StringComparison.Ordinal);
        int removeIndex = removal.IndexOf("_tabs.Remove(tab)", StringComparison.Ordinal);
        int recordIndex = removal.IndexOf("RecordClosedTab(", StringComparison.Ordinal);

        int closeStart = window.IndexOf("private async void CloseTab", StringComparison.Ordinal);
        Assert.That(closeStart, Is.GreaterThanOrEqualTo(0));
        string closeTab = SliceMethodBody(window, closeStart);
        int timedOutStart = window.IndexOf("private async Task ContinueTimedOutTabCloseAsync", StringComparison.Ordinal);
        Assert.That(timedOutStart, Is.GreaterThanOrEqualTo(0));
        string timedOutClose = SliceMethodBody(window, timedOutStart);
        int escalationTimeout = timedOutClose.IndexOf("using var escalationTimeout = new CancellationTokenSource(CloseWorkflowTimeout);", StringComparison.Ordinal);
        int hungReleaseCatch = timedOutClose.IndexOf("catch (OperationCanceledException) when (!releaseTask.IsCompleted)", StringComparison.Ordinal);
        int forceCompleteCall = hungReleaseCatch < 0 ? -1 : timedOutClose.IndexOf("ForceCompleteHungTabClose(tab, closeFocusRestoreSource);", hungReleaseCatch, StringComparison.Ordinal);

        int forceCompleteStart = window.IndexOf("private void ForceCompleteHungTabClose", StringComparison.Ordinal);
        Assert.That(forceCompleteStart, Is.GreaterThanOrEqualTo(0));
        string forceComplete = SliceMethodBody(window, forceCompleteStart);

        int windowCloseStart = window.IndexOf("private async Task CompleteWindowCloseAsync", StringComparison.Ordinal);
        Assert.That(windowCloseStart, Is.GreaterThanOrEqualTo(0));
        string windowClose = SliceMethodBody(window, windowCloseStart);
        int timedOutWindowStart = window.IndexOf("private async Task ContinueTimedOutWindowCloseAsync", StringComparison.Ordinal);
        Assert.That(timedOutWindowStart, Is.GreaterThanOrEqualTo(0));
        string timedOutWindowClose = SliceMethodBody(window, timedOutWindowStart);

        Assert.Multiple(() =>
        {
            Assert.That(window, Does.Match(@"private\s+const\s+int\s+ClosedTabHistoryCapacity\s*=\s*25\s*;"),
                "closed-tab history must have a bounded per-window capacity");
            Assert.That(window, Does.Contain("private readonly List<ClosedTabSnapshot> _closedTabStack"),
                "the history must be instance state, never a cross-window static");
            Assert.That(snapshot, Does.Contain("string FilePath"));
            Assert.That(snapshot, Does.Contain("string Title"));
            Assert.That(snapshot, Does.Contain("string Icon"));
            Assert.That(snapshot, Does.Contain("int TabStripIndex"));
            Assert.That(snapshot, Does.Not.Contain("AppTab"));
            Assert.That(snapshot, Does.Not.Contain("Frame"));
            Assert.That(snapshot, Does.Not.Contain("EditorPage"));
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
            Assert.That(CountOccurrences(window, "RecordClosedTab("), Is.EqualTo(2),
                "the declaration plus one call inside RemoveTabAfterResourcesReleased should be the only recording funnel");

            Assert.That(closeTab, Does.Contain("RemoveTabAfterResourcesReleased(tab, closeFocusRestoreSource);"),
                "the normal close path must reach the successful-removal funnel");
            Assert.That(timedOutClose, Does.Contain("RemoveTabAfterResourcesReleased(tab, closeFocusRestoreSource);"),
                "the timed-out continuation must reach the same successful-removal funnel");
            Assert.That(escalationTimeout, Is.GreaterThanOrEqualTo(0),
                "a timed-out close must receive one bounded escalation wait instead of deadlocking shell creation");
            Assert.That(hungReleaseCatch, Is.GreaterThan(escalationTimeout),
                "the escalation must distinguish a still-hung release from a timeout-boundary completion race");
            Assert.That(forceCompleteCall, Is.GreaterThan(hungReleaseCatch),
                "a release that outlives the bounded escalation must be force-completed through the removal funnel");
            Assert.That(CountOccurrences(timedOutClose, "ForceCompleteHungTabClose(tab, closeFocusRestoreSource);"), Is.EqualTo(2),
                "both the primary timed-out release and any suffix release wait must have the same hung-release escalation");
            Assert.That(forceComplete, Does.Contain("RemoveTabAfterResourcesReleased(tab, closeFocusRestoreSource);"),
                "force completion must reuse the same successful-removal/history/focus funnel");
            Assert.That(forceComplete, Does.Contain("Editor.CloseTimedOut"),
                "force completion must retain the user-facing timeout feedback");
            Assert.That(closeTab, Does.Not.Contain("RecordClosedTab("),
                "an individual tab close must not record before its successful removal");
            Assert.That(timedOutClose, Does.Not.Contain("RecordClosedTab("),
                "the in-flight timeout continuation must not record before successful removal");
            Assert.That(windowClose, Does.Match(
                @"releasedEditors\.Contains\(GetTabEditor\(tab\)\)+\s*RemoveTabAfterResourcesReleased\(tab\)"),
                "aborted window-close cleanup removes only already released zombie tabs through the recovery funnel");
            Assert.That(timedOutWindowClose, Does.Match(
                @"releasedEditors\.Contains\(GetTabEditor\(tab\)\)+\s*RemoveTabAfterResourcesReleased\(tab\)"),
                "the timed-out window-close rollback must use the same released-zombie recovery funnel");
        });
    }

    [Test]
    public void CtrlShiftTReopensBeforePlainNewTabAndRestoresStripOrder()
    {
        string window = ReadWinUi("MainWindow.xaml.cs");

        int keyStart = window.IndexOf("private void RootGrid_PreviewKeyDown", StringComparison.Ordinal);
        Assert.That(keyStart, Is.GreaterThanOrEqualTo(0));
        string keys = SliceMethodBody(window, keyStart);
        int shiftCheck = keys.IndexOf("VirtualKey.Shift", StringComparison.Ordinal);
        int reopenCall = keys.IndexOf("ReopenLastClosedTab();", StringComparison.Ordinal);
        int plainNewTab = keys.IndexOf("AddNewHomeTab(activate: true);", StringComparison.Ordinal);
        int altKeyState = keys.IndexOf("InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu)", StringComparison.Ordinal);
        int altGuard = altKeyState < 0 ? -1 : keys.IndexOf("if (alt.HasFlag(CoreVirtualKeyStates.Down))", altKeyState, StringComparison.Ordinal);
        int shiftTBranch = keys.IndexOf("if (e.Key == VirtualKey.T && shiftDown)", StringComparison.Ordinal);
        int plainTBranch = keys.IndexOf("else if (e.Key == VirtualKey.T)", StringComparison.Ordinal);
        int closeWBranch = keys.IndexOf("else if (e.Key == VirtualKey.W && _tabs.Count > 0)", StringComparison.Ordinal);
        int findBranch = keys.IndexOf("else if (e.Key == VirtualKey.F && ActiveFrame?.Content is EditorPage editor)", StringComparison.Ordinal);
        int tabCycleBranch = keys.IndexOf("else if (e.Key == VirtualKey.Tab && _tabs.Count > 1)", StringComparison.Ordinal);
        string preChord = shiftTBranch >= 0 ? keys.Substring(0, shiftTBranch) : string.Empty;
        string shiftTChord = shiftTBranch >= 0 && plainTBranch > shiftTBranch
            ? keys.Substring(shiftTBranch, plainTBranch - shiftTBranch)
            : string.Empty;
        string plainTChord = plainTBranch >= 0 && closeWBranch > plainTBranch
            ? keys.Substring(plainTBranch, closeWBranch - plainTBranch)
            : string.Empty;
        string closeWChord = closeWBranch >= 0 && findBranch > closeWBranch
            ? keys.Substring(closeWBranch, findBranch - closeWBranch)
            : string.Empty;
        string findChord = findBranch >= 0 && tabCycleBranch > findBranch
            ? keys.Substring(findBranch, tabCycleBranch - findBranch)
            : string.Empty;
        string tabCycleChord = tabCycleBranch >= 0 ? keys.Substring(tabCycleBranch) : string.Empty;
        int shiftTHandled = shiftTChord.IndexOf("e.Handled = true;", StringComparison.Ordinal);
        int shiftTGate = shiftTChord.IndexOf("_tabCloseWorkflows.Count > 0", StringComparison.Ordinal);
        int plainTHandled = plainTChord.IndexOf("e.Handled = true;", StringComparison.Ordinal);
        int plainTGate = plainTChord.IndexOf("_tabCloseWorkflows.Count > 0", StringComparison.Ordinal);
        int tabCycleHandled = tabCycleChord.IndexOf("e.Handled = true;", StringComparison.Ordinal);
        int tabCycleGate = tabCycleChord.IndexOf("_windowCloseWorkflowActive || _navigationWorkflowActive", StringComparison.Ordinal);

        int reopenStart = window.IndexOf("private void ReopenLastClosedTab", StringComparison.Ordinal);
        Assert.That(reopenStart, Is.GreaterThanOrEqualTo(0));
        string reopen = SliceMethodBody(window, reopenStart);
        int workflowGate = reopen.IndexOf("_tabCloseWorkflows.Count > 0", StringComparison.Ordinal);
        int popIndex = reopen.IndexOf("_closedTabStack.RemoveAt(lastIndex)", StringComparison.Ordinal);
        int validateCall = popIndex < 0 ? -1 : reopen.IndexOf("TryValidateClosedFileForReopen", popIndex, StringComparison.Ordinal);
        int reopenPromotion = validateCall < 0 ? -1 : reopen.IndexOf("RecentFilesService.AddOrPromote(closedTab.FilePath);", validateCall, StringComparison.Ordinal);
        int fileReopenMetadata = reopenPromotion < 0 ? -1 : reopen.IndexOf("filePath: closedTab.FilePath", reopenPromotion, StringComparison.Ordinal);

        int createStart = window.IndexOf("private AppTab CreateAndInsertTab", StringComparison.Ordinal);
        Assert.That(createStart, Is.GreaterThanOrEqualTo(0));
        string create = SliceMethodBody(window, createStart);

        int validateStart = window.IndexOf("private bool TryValidateClosedFileForReopen", StringComparison.Ordinal);
        Assert.That(validateStart, Is.GreaterThanOrEqualTo(0));
        string validate = SliceMethodBody(window, validateStart);
        int missingFileCatch = validate.IndexOf("catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)", StringComparison.Ordinal);
        int accessCatch = validate.IndexOf("catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)", StringComparison.Ordinal);
        int terminalCatch = accessCatch < 0 ? -1 : validate.IndexOf("catch (Exception)", accessCatch + 1, StringComparison.Ordinal);
        int validationToast = terminalCatch < 0 ? -1 : validate.IndexOf("ShowToast(LocalizationService.Get(failureKey)", terminalCatch, StringComparison.Ordinal);
        int validationRefusal = validationToast < 0 ? -1 : validate.IndexOf("return false;", validationToast, StringComparison.Ordinal);

        int activateStart = window.IndexOf("private bool ActivateTab", StringComparison.Ordinal);
        Assert.That(activateStart, Is.GreaterThanOrEqualTo(0));
        string activateTab = SliceMethodBody(window, activateStart);
        int scrollHelperStart = window.IndexOf("private void ScrollTabStripItemIntoView", StringComparison.Ordinal);
        Assert.That(scrollHelperStart, Is.GreaterThanOrEqualTo(0));
        string scrollHelper = SliceMethodBody(window, scrollHelperStart);

        int addHomeStart = window.IndexOf("public void AddNewHomeTab", StringComparison.Ordinal);
        Assert.That(addHomeStart, Is.GreaterThanOrEqualTo(0));
        string addHome = SliceMethodBody(window, addHomeStart);
        int addHomeGate = addHome.IndexOf("_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0", StringComparison.Ordinal);
        int addHomeCreate = addHome.IndexOf("CreateAndInsertTab(", StringComparison.Ordinal);
        int openFileStart = window.IndexOf("public void OpenFileInNewTab", StringComparison.Ordinal);
        Assert.That(openFileStart, Is.GreaterThanOrEqualTo(0));
        string openFile = SliceMethodBody(window, openFileStart);
        int openFileGate = openFile.IndexOf("_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0", StringComparison.Ordinal);
        int openFilePromotion = openFile.IndexOf("RecentFilesService.AddOrPromote(filePath);", StringComparison.Ordinal);
        int openFileCreate = openFile.IndexOf("CreateAndInsertTab(", StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            Assert.That(shiftCheck, Is.GreaterThanOrEqualTo(0));
            Assert.That(reopenCall, Is.GreaterThan(shiftCheck),
                "Ctrl+Shift+T must be distinguished before the plain Ctrl+T branch");
            Assert.That(plainNewTab, Is.GreaterThan(reopenCall),
                "plain Ctrl+T must remain the later new-Home-tab branch");
            Assert.That(keys, Does.Match(@"e\.Key\s*==\s*VirtualKey\.T\s*&&\s*shiftDown"));

            foreach (var (body, name) in new[]
            {
                (shiftTChord, "Ctrl+Shift+T branch"),
                (plainTChord, "plain Ctrl+T branch"),
                (closeWChord, "Ctrl+W branch"),
                (findChord, "Ctrl+F branch"),
                (tabCycleChord, "Ctrl+Tab branch")
            })
            {
                Assert.That(body, Is.Not.Empty,
                    $"the shell chord chain must expose a sliceable {name}");
            }

            Assert.That(altKeyState, Is.GreaterThanOrEqualTo(0),
                "shell chords must probe VirtualKey.Menu so AltGr/Ctrl+Alt input is not eaten");
            Assert.That(altGuard, Is.GreaterThan(altKeyState),
                "the Alt exclusion must be evaluated before any shell chord branch");
            Assert.That(shiftTBranch, Is.GreaterThan(altGuard),
                "Alt must disqualify shell ownership before the T/W/F/Tab chain starts");
            Assert.That(preChord, Does.Contain("VirtualKey.Menu"),
                "the pre-chord slice must prove the Alt probe itself loaded before ownership absence is meaningful");
            Assert.That(preChord, Does.Not.Match(@"e\.Handled\s*=\s*true"),
                "an Alt-qualified keypress must leave the tunnel unclaimed instead of being eaten");
            Assert.That(plainTBranch, Is.GreaterThan(shiftTBranch),
                "plain Ctrl+T must be an else-if sibling after Ctrl+Shift+T, never an independent re-match");
            Assert.That(closeWBranch, Is.GreaterThan(plainTBranch),
                "Ctrl+W must remain an else-if sibling after the T branches");
            Assert.That(findBranch, Is.GreaterThan(closeWBranch),
                "Ctrl+F must remain an else-if sibling in the same exclusive chain");
            Assert.That(tabCycleBranch, Is.GreaterThan(findBranch),
                "Ctrl+Tab must remain the final else-if sibling in the same exclusive chain");
            Assert.That(shiftTHandled, Is.GreaterThanOrEqualTo(0),
                "Ctrl+Shift+T must mark the chord handled even when the workflow gate refuses the action");
            Assert.That(shiftTGate, Is.GreaterThan(shiftTHandled),
                "Ctrl+Shift+T ownership must be established before the workflow-gate return");
            Assert.That(plainTHandled, Is.GreaterThanOrEqualTo(0),
                "plain Ctrl+T must mark the chord handled even when creation is gated");
            Assert.That(plainTGate, Is.GreaterThan(plainTHandled),
                "plain Ctrl+T ownership must be established before the workflow-gate return");
            Assert.That(closeWChord, Does.Contain("e.Handled = true;"),
                "Ctrl+W must remain shell-owned after invoking the close path");
            Assert.That(findChord, Does.Contain("e.Handled = true;"),
                "Ctrl+F must remain shell-owned after forwarding to the editor");
            Assert.That(tabCycleHandled, Is.GreaterThanOrEqualTo(0),
                "Ctrl+Tab must mark the chord handled even when cycling is gated or no candidate activates");
            Assert.That(tabCycleGate, Is.GreaterThan(tabCycleHandled),
                "Ctrl+Tab ownership must be established before the workflow-gate return");

            Assert.That(workflowGate, Is.GreaterThanOrEqualTo(0),
                "reopen must respect the same in-flight close workflow gate as tab creation");
            Assert.That(reopen, Does.Contain("_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0"),
                "reopen must enforce the full window/navigation/tab-close creation gate, not only the tab-close marker count");
            Assert.That(popIndex, Is.GreaterThan(workflowGate),
                "history must not be consumed before the workflow gates pass");
            Assert.That(validateCall, Is.GreaterThan(popIndex),
                "the consumed top entry must be validated only after the LIFO pop so an unreadable file cannot trap older history");
            Assert.That(reopenPromotion, Is.GreaterThan(validateCall),
                "a file reopen is an explicit open gesture and must promote the path in recents after validation");
            Assert.That(fileReopenMetadata, Is.GreaterThan(reopenPromotion),
                "only a validated/promoted file entry may reach shell creation");
            Assert.That(reopen, Does.Contain("closedTab.TabStripIndex"));
            Assert.That(reopen, Does.Match(@"Math\.Min\(\s*closedTab\.TabStripIndex\s*,\s*_tabs\.Count\s*\)"),
                "the original strip index must be clamped rather than always appending");
            Assert.That(reopen, Does.Match(
                @"filePath\s*:\s*null[\s\S]*?title\s*:\s*null[\s\S]*?icon\s*:\s*null"),
                "Home reopen must recompute the current localized title/icon instead of restoring a stale-locale snapshot");
            Assert.That(reopen, Does.Match(
                @"filePath\s*:\s*closedTab\.FilePath[\s\S]*?title\s*:\s*closedTab\.Title[\s\S]*?icon\s*:\s*closedTab\.Icon"),
                "file reopen must restore the recorded metadata snapshot");
            Assert.That(reopen, Does.Match(@"filePath\s*:\s*null"),
                "a null recorded path must reopen as a Home tab");
            Assert.That(reopen, Does.Match(@"filePath\s*:\s*closedTab\.FilePath"),
                "a recorded file path must reopen as an editor tab");
            Assert.That(reopen, Does.Contain("activate: true"),
                "reopened tabs must activate so programmatic activation owns selection and reveal behavior");
            Assert.That(reopen, Does.Match(@"filePath\s*:\s*null[\s\S]*?activate\s*:\s*true"),
                "Home reopen must activate the restored tab rather than leaving an invisible surface");
            Assert.That(reopen, Does.Match(@"filePath\s*:\s*closedTab\.FilePath[\s\S]*?activate\s*:\s*true"),
                "file reopen must activate the restored tab rather than leaving an invisible surface");
            Assert.That(activateTab, Does.Contain("ScrollTabStripItemIntoView(tab);"),
                "programmatic activation — including reopen — must bring the active pill into view");
            Assert.That(scrollHelper, Does.Contain("TabStrip.ScrollIntoView(tab);"),
                "the activation reveal helper must perform a real ScrollIntoView");
            Assert.That(scrollHelper, Does.Contain("TabStrip.UpdateLayout();"),
                "the activation reveal helper must retry after layout for a freshly inserted/virtualized pill");

            Assert.That(create, Does.Match(@"Math\.Min\(\s*insertionIndex\s*,\s*_tabs\.Count\s*\)"));
            Assert.That(create, Does.Match(@"_tabs\.Insert\(\s*boundedInsertionIndex\s*,\s*tab\s*\)"),
                "tab construction must insert at the requested restored index");
            Assert.That(create, Does.Contain("frame.Navigate(typeof(HomePage)"));
            Assert.That(create, Does.Contain("frame.Navigate(typeof(EditorPage)"));

            Assert.That(addHome, Does.Contain("_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0"),
                "plain Home-tab creation must enforce the full lifecycle workflow gate");
            Assert.That(addHomeCreate, Is.GreaterThan(addHomeGate),
                "the Home-tab creation call must be unreachable until the full workflow gate passes");
            Assert.That(addHome, Does.Match(@"activate\s*:\s*activate"));
            Assert.That(addHome, Does.Match(@"insertionIndex\s*:\s*_tabs\.Count"),
                "plain new Home tabs must keep append-at-end semantics");
            Assert.That(openFile, Does.Contain("_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0"),
                "file-tab creation must enforce the full lifecycle workflow gate");
            Assert.That(openFilePromotion, Is.GreaterThan(openFileGate),
                "file-open recents promotion must not run before the lifecycle gate passes");
            Assert.That(openFileCreate, Is.GreaterThan(openFilePromotion),
                "file-tab construction must follow both the lifecycle gate and recents promotion");
            Assert.That(openFile, Does.Contain("RecentFilesService.AddOrPromote(filePath)"),
                "the public file-open entry point must keep promoting opened files");
            Assert.That(openFile, Does.Match(@"activate\s*:\s*true"));
            Assert.That(openFile, Does.Match(@"insertionIndex\s*:\s*_tabs\.Count"),
                "public file-open tabs must keep append-at-end semantics");

            Assert.That(reopen, Does.Contain("TryValidateClosedFileForReopen"));
            Assert.That(validate, Does.Contain("File.OpenRead(filePath)"),
                "an unreadable file must be refused before shell creation");
            Assert.That(validate, Does.Contain("FileNotFoundException or DirectoryNotFoundException"),
                "a disappeared file must map the single open probe to localized not-found feedback");
            Assert.That(validate, Does.Contain("Home.ErrorFileNotFound"),
                "missing-file feedback must use the existing localized catalog key");
            Assert.That(validate, Does.Contain("Home.ErrorAccessDenied"),
                "unopenable-file feedback must use the existing localized catalog key");
            Assert.That(missingFileCatch, Is.GreaterThanOrEqualTo(0),
                "the validation probe must retain its filtered missing-file mapping");
            Assert.That(accessCatch, Is.GreaterThan(missingFileCatch),
                "the validation probe must retain its filtered access/io failure mapping");
            Assert.That(terminalCatch, Is.GreaterThan(accessCatch),
                "a terminal catch-all must prevent unexpected probe/handler exceptions escaping into PreviewKeyDown");
            Assert.That(validationToast, Is.GreaterThan(terminalCatch),
                "the catch-all must collapse to the same localized refusal feedback rather than crashing");
            Assert.That(validationRefusal, Is.GreaterThan(validationToast),
                "every validation failure shape must terminate in a false refusal");
        });
    }

    [Test]
    public void OpenAndReopenPathsDedupAgainstAlreadyOpenFileTabs()
    {
        // 2026-12-18 round-2 duplicate-path dedup: reopen, active-tab
        // navigation, and new-tab creation (which drop/external-open flows
        // funnel through) all claim an already-open normalized path by
        // activating its existing tab instead of duplicating the document —
        // while still promoting the explicit open gesture in recents.
        string window = ReadWinUi("MainWindow.xaml.cs");

        int normalizeStart = window.IndexOf("private static string NormalizeOpenFilePathForComparison", StringComparison.Ordinal);
        Assert.That(normalizeStart, Is.GreaterThanOrEqualTo(0));
        string normalize = SliceMethodBody(window, normalizeStart);

        int reuseStart = window.IndexOf("private bool TryReuseAlreadyOpenFileTab", StringComparison.Ordinal);
        Assert.That(reuseStart, Is.GreaterThanOrEqualTo(0));
        string reuse = SliceMethodBody(window, reuseStart);
        int reuseNormalizeSelf = reuse.IndexOf("NormalizeOpenFilePathForComparison(filePath)", StringComparison.Ordinal);
        int reuseNormalizeCandidate = reuse.IndexOf("NormalizeOpenFilePathForComparison(tab.FilePath)", StringComparison.Ordinal);
        int reuseCompare = reuse.IndexOf("string.Equals(openPath, normalizedPath, StringComparison.OrdinalIgnoreCase)", StringComparison.Ordinal);
        int reusePromotion = reuseCompare < 0 ? -1 : reuse.IndexOf("RecentFilesService.AddOrPromote(filePath);", reuseCompare, StringComparison.Ordinal);
        int reuseActivate = reusePromotion < 0 ? -1 : reuse.IndexOf("ActivateTab(tab);", reusePromotion, StringComparison.Ordinal);
        int reuseClaim = reuseActivate < 0 ? -1 : reuse.IndexOf("return true;", reuseActivate, StringComparison.Ordinal);

        int reopenStart = window.IndexOf("private void ReopenLastClosedTab", StringComparison.Ordinal);
        Assert.That(reopenStart, Is.GreaterThanOrEqualTo(0));
        string reopen = SliceMethodBody(window, reopenStart);
        int reopenDedup = reopen.IndexOf("TryReuseAlreadyOpenFileTab(closedTab.FilePath)", StringComparison.Ordinal);
        int reopenValidate = reopenDedup < 0 ? -1 : reopen.IndexOf("TryValidateClosedFileForReopen", reopenDedup, StringComparison.Ordinal);
        int reopenCreate = reopenValidate < 0 ? -1 : reopen.IndexOf("CreateAndInsertTab(", reopenValidate, StringComparison.Ordinal);

        int navigateStart = window.IndexOf("public async void NavigateActiveTabToFile", StringComparison.Ordinal);
        Assert.That(navigateStart, Is.GreaterThanOrEqualTo(0));
        string navigate = SliceMethodBody(window, navigateStart);
        int navigateDedup = navigate.IndexOf("TryReuseAlreadyOpenFileTab(filePath)", StringComparison.Ordinal);
        int navigateWorkflow = navigateDedup < 0 ? -1 : navigate.IndexOf("_navigationWorkflowActive = true;", navigateDedup, StringComparison.Ordinal);

        int openFileStart = window.IndexOf("public void OpenFileInNewTab", StringComparison.Ordinal);
        Assert.That(openFileStart, Is.GreaterThanOrEqualTo(0));
        string openFile = SliceMethodBody(window, openFileStart);
        int openFileDedup = openFile.IndexOf("TryReuseAlreadyOpenFileTab(filePath)", StringComparison.Ordinal);
        int openFileCreate = openFileDedup < 0 ? -1 : openFile.IndexOf("CreateAndInsertTab(", openFileDedup, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            // The comparison helper canonicalizes defensively: the raw path
            // stays what navigation/recents receive, and a path that cannot
            // canonicalize still dedupes against itself unchanged.
            Assert.That(normalize, Does.Contain("Path.GetFullPath"),
                "equivalent spellings must canonicalize before comparison");
            Assert.That(normalize, Does.Contain("catch"),
                "normalization must never throw the open gesture away");
            Assert.That(normalize, Does.Contain("return filePath;"),
                "an uncanonicalizable path must fall back to its raw spelling");

            // The shared reuse claim compares normalized-vs-normalized under
            // the Windows ordinal-ignore-case rule, then promotes AND
            // activates before claiming the request.
            Assert.That(reuseNormalizeSelf, Is.GreaterThanOrEqualTo(0),
                "the requested path must normalize before comparison");
            Assert.That(reuseNormalizeCandidate, Is.GreaterThan(reuseNormalizeSelf),
                "every open candidate must normalize through the same helper — a symmetric compare");
            Assert.That(reuseCompare, Is.GreaterThan(reuseNormalizeCandidate),
                "the ordinal-ignore-case comparison must decide the dedup hit");
            Assert.That(reusePromotion, Is.GreaterThan(reuseCompare),
                "even a dedup-activated open is an explicit open gesture and must promote in recents");
            Assert.That(reuseActivate, Is.GreaterThan(reusePromotion),
                "the dedup hit must activate the existing tab after promoting");
            Assert.That(reuseClaim, Is.GreaterThan(reuseActivate),
                "the helper may only claim the request once activation has run");
            Assert.That(CountOccurrences(window, "TryReuseAlreadyOpenFileTab("), Is.EqualTo(4),
                "the helper declaration plus its reopen/navigate/new-tab call sites are the complete dedup surface");

            // Reopen: an already-open path needs no disk probe or
            // replacement editor, so the dedup claim runs ahead of the
            // reopen validation probe and ahead of shell creation.
            Assert.That(reopenDedup, Is.GreaterThanOrEqualTo(0),
                "reopen must dedup against already-open tabs");
            Assert.That(reopenValidate, Is.GreaterThan(reopenDedup),
                "the validation probe must only run for a path no live tab already owns");
            Assert.That(reopenCreate, Is.GreaterThan(reopenValidate),
                "only a non-duplicate validated path may reach shell creation");

            // Active-tab navigation: the dedup claim returns before the
            // navigation workflow (and its save barrier) starts, because the
            // current tab is not being replaced in that branch.
            Assert.That(navigateDedup, Is.GreaterThanOrEqualTo(0),
                "active-tab navigation must dedup against already-open tabs");
            Assert.That(navigateWorkflow, Is.GreaterThan(navigateDedup),
                "a dedup-activated navigation must never enter the navigation save barrier");

            // New-tab creation: drop/external-open entry points funnel here,
            // so the dedup claim must precede tab construction.
            Assert.That(openFileDedup, Is.GreaterThanOrEqualTo(0),
                "new-tab file opens must dedup against already-open tabs");
            Assert.That(openFileCreate, Is.GreaterThan(openFileDedup),
                "a duplicate activation must return before any new tab is constructed");
        });
    }

    [Test]
    public void BrowserPrototypeIsLocalStaticAndDependencyFree()
    {
        string root = ProjectRoot();
        string indexPath = Path.Combine(root, "prototype", "winui", "index.html");
        string cssPath = Path.Combine(root, "prototype", "winui", "winui.css");
        string jsPath = Path.Combine(root, "prototype", "winui", "winui.js");

        Assert.Multiple(() =>
        {
            Assert.That(File.Exists(indexPath), Is.True, "prototype/winui/index.html must exist");
            Assert.That(File.Exists(cssPath), Is.True, "prototype/winui/winui.css must exist");
            Assert.That(File.Exists(jsPath), Is.True, "prototype/winui/winui.js must exist");
        });

        if (!File.Exists(indexPath) || !File.Exists(cssPath) || !File.Exists(jsPath))
            return;

        string all = File.ReadAllText(indexPath) + File.ReadAllText(cssPath) + File.ReadAllText(jsPath);
        Assert.Multiple(() =>
        {
            Assert.That(all, Does.Not.Match("https?://"),
                "the local prototype must not depend on CDNs, fonts, images, or external links");
            Assert.That(all, Does.Contain("prefers-reduced-motion"));
            Assert.That(all, Does.Contain("focus-visible"));
            Assert.That(all, Does.Contain("data-theme"));
            Assert.That(all, Does.Contain("Editor"));
            Assert.That(all, Does.Contain("Home"));
        });
    }

    [Test]
    public void BrowserPrototypeDocumentTabsUseBrowserLikeInMemorySemantics()
    {
        string jsPath = Path.Combine(ProjectRoot(), "prototype", "winui", "winui.js");
        Assert.That(File.Exists(jsPath), Is.True, "prototype/winui/winui.js must exist");
        if (!File.Exists(jsPath))
            return;

        string js = File.ReadAllText(jsPath);
        string setView = SliceJavaScriptFunction(js, "setView");
        string tabSupportsEditor = SliceJavaScriptFunction(js, "tabSupportsEditor");
        string captureState = SliceJavaScriptFunction(js, "captureActiveDocumentTabState");
        string restoreState = SliceJavaScriptFunction(js, "restoreDocumentTabMockState");
        string surface = SliceJavaScriptFunction(js, "surfaceDocumentTabContent");
        string activate = SliceJavaScriptFunction(js, "activateDocumentTab");
        string buildTab = SliceJavaScriptFunction(js, "buildDocumentTabElement");
        string updateTab = SliceJavaScriptFunction(js, "updateDocumentTabElement");
        string syncTabStrip = SliceJavaScriptFunction(js, "syncDocumentTabStrip");
        string close = SliceJavaScriptFunction(js, "closeDocumentTab");
        string closeActive = SliceJavaScriptFunction(js, "closeActiveDocumentTab");
        string create = SliceJavaScriptFunction(js, "createNewDocumentTab");
        string reopen = SliceJavaScriptFunction(js, "reopenClosedDocumentTab");

        int keydownStart = js.IndexOf("document.addEventListener(\"keydown\", (event) => {", StringComparison.Ordinal);
        string keydown = SliceJavaScriptBlock(js, keydownStart);
        int tabStripClickStart = js.IndexOf("tabStrip.addEventListener(\"click\", (event) => {", StringComparison.Ordinal);
        string tabStripClick = SliceJavaScriptBlock(js, tabStripClickStart);
        int tabStripKeydownStart = js.IndexOf("tabStrip.addEventListener(\"keydown\", (event) => {", StringComparison.Ordinal);
        string tabStripKeydown = SliceJavaScriptBlock(js, tabStripKeydownStart);

        int modelStart = js.IndexOf("const documentTabModel = {", StringComparison.Ordinal);
        int modelEnd = modelStart < 0 ? -1 : js.IndexOf("};", modelStart, StringComparison.Ordinal);
        Assert.That(modelStart, Is.GreaterThanOrEqualTo(0), "the prototype must own a document-tab model");
        Assert.That(modelEnd, Is.GreaterThan(modelStart), "the document-tab model declaration must be sliceable");
        string model = modelStart >= 0 && modelEnd > modelStart
            ? js.Substring(modelStart, modelEnd - modelStart)
            : string.Empty;

        int primaryChord = IndexOfMatch(keydown,
            @"const\s+primaryChord\s*=\s*(?=[^;]*event\.ctrlKey)(?=[^;]*event\.metaKey)(?=[^;]*!event\.altKey)");
        int shiftTBranch = IndexOfMatch(keydown,
            @"if\s*\((?=[^)]*primaryChord)(?=[^)]*event\.shiftKey)(?![^)]*!event\.shiftKey)(?=[^)]*key\s*===\s*""t"")[^)]*\)");
        int reopenCall = shiftTBranch < 0 ? -1 : keydown.IndexOf("reopenClosedDocumentTab();", shiftTBranch, StringComparison.Ordinal);
        int plainTBranch = IndexOfMatch(keydown,
            @"if\s*\((?=[^)]*primaryChord)(?=[^)]*!event\.shiftKey)(?=[^)]*key\s*===\s*""t"")[^)]*\)");
        int createCall = plainTBranch < 0 ? -1 : keydown.IndexOf("createNewDocumentTab();", plainTBranch, StringComparison.Ordinal);
        int closeWBranch = IndexOfMatch(keydown,
            @"if\s*\((?=[^)]*primaryChord)(?=[^)]*!event\.shiftKey)(?=[^)]*key\s*===\s*""w"")[^)]*\)");
        int closeActiveCall = closeWBranch < 0 ? -1 : keydown.IndexOf("closeActiveDocumentTab();", closeWBranch, StringComparison.Ordinal);

        int closeFindById = IndexOfMatch(close,
            @"documentTabModel\.tabs\.findIndex\(\(tab\)\s*=>\s*tab\.id\s*===\s*tabId\)");
        int closeMissingGuard = close.IndexOf("if (index < 0)", StringComparison.Ordinal);
        int closeMissingReturn = closeMissingGuard < 0 ? -1 : close.IndexOf("return false;", closeMissingGuard, StringComparison.Ordinal);
        int closeSplice = close.IndexOf("documentTabModel.tabs.splice(index, 1);", StringComparison.Ordinal);
        int wasActiveDeclaration = IndexOfMatch(close,
            @"const\s+wasActive\s*=\s*documentTabModel\.activeId\s*===\s*tab\.id\s*;");
        int closeActiveBranch = closeSplice < 0 ? -1 : close.IndexOf("if (wasActive) {", closeSplice, StringComparison.Ordinal);
        int closeSync = closeSplice < 0 ? -1 : close.IndexOf("syncDocumentTabStrip();", closeSplice, StringComparison.Ordinal);
        int[] activationAssignments = Regex.Matches(close, @"documentTabModel\.activeId\s*=\s*[^=]")
            .Cast<Match>()
            .Select(match => match.Index)
            .ToArray();
        int surfaceBranch = closeSync < 0 ? -1 : close.IndexOf("if (wasActive) {", closeSync, StringComparison.Ordinal);
        int surfaceCall = surfaceBranch < 0 ? -1 : close.IndexOf("surfaceDocumentTabContent(replacement);", surfaceBranch, StringComparison.Ordinal);

        int reopenPop = reopen.IndexOf("documentTabModel.closedTabs.pop();", StringComparison.Ordinal);
        int reopenEmptyGuard = reopenPop < 0 ? -1 : reopen.IndexOf("if (!closed)", reopenPop, StringComparison.Ordinal);
        int reopenEmptyReturn = reopenEmptyGuard < 0 ? -1 : reopen.IndexOf("return null;", reopenEmptyGuard, StringComparison.Ordinal);
        int reopenInsert = reopen.IndexOf("documentTabModel.tabs.splice(insertionIndex, 0, tab);", StringComparison.Ordinal);

        int hiddenRestoreBranch = restoreState.IndexOf("if (editorView.hidden)", StringComparison.Ordinal);
        int deferredRestoreAssignment = hiddenRestoreBranch < 0 ? -1 : restoreState.IndexOf("pendingDocumentPageRestore = page;", hiddenRestoreBranch, StringComparison.Ordinal);
        int deferredRestoreReturn = deferredRestoreAssignment < 0 ? -1 : restoreState.IndexOf("return;", deferredRestoreAssignment, StringComparison.Ordinal);
        int immediateRestoreClear = deferredRestoreReturn < 0 ? -1 : restoreState.IndexOf("pendingDocumentPageRestore = null;", deferredRestoreReturn, StringComparison.Ordinal);
        int immediateRestoreGoTo = immediateRestoreClear < 0 ? -1 : restoreState.IndexOf("goToPage(page", immediateRestoreClear, StringComparison.Ordinal);

        int noTabBranch = surface.IndexOf("if (!tab)", StringComparison.Ordinal);
        int noTabHome = noTabBranch < 0 ? -1 : surface.IndexOf("setView(\"home\"", noTabBranch, StringComparison.Ordinal);
        int pdfBranch = surface.IndexOf("if (tabSupportsEditor(tab))", StringComparison.Ordinal);
        int editorSurface = pdfBranch < 0 ? -1 : surface.IndexOf("setView(\"editor\"", pdfBranch, StringComparison.Ordinal);
        int fallbackHome = surface.LastIndexOf("setView(\"home\"", StringComparison.Ordinal);

        int pendingCopy = setView.IndexOf("const pendingPage = pendingDocumentPageRestore;", StringComparison.Ordinal);
        int pendingClear = pendingCopy < 0 ? -1 : setView.IndexOf("pendingDocumentPageRestore = null;", pendingCopy, StringComparison.Ordinal);
        int pendingGoTo = pendingClear < 0 ? -1 : setView.IndexOf("goToPage(pendingPage", pendingClear, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            foreach (var (body, name) in new[]
            {
                (setView, "setView"),
                (tabSupportsEditor, "tabSupportsEditor"),
                (captureState, "captureActiveDocumentTabState"),
                (restoreState, "restoreDocumentTabMockState"),
                (surface, "surfaceDocumentTabContent"),
                (activate, "activateDocumentTab"),
                (buildTab, "buildDocumentTabElement"),
                (updateTab, "updateDocumentTabElement"),
                (syncTabStrip, "syncDocumentTabStrip"),
                (close, "closeDocumentTab"),
                (closeActive, "closeActiveDocumentTab"),
                (create, "createNewDocumentTab"),
                (reopen, "reopenClosedDocumentTab"),
                (keydown, "document keydown handler"),
                (tabStripClick, "tabStrip click delegation listener"),
                (tabStripKeydown, "tabStrip keydown delegation listener")
            })
            {
                Assert.That(body, Is.Not.Empty, $"the prototype must define the {name} slice");
            }

            Assert.That(model, Does.Match(@"\btabs\s*:\s*\[\]"),
                "the tab model must own the live in-memory tab list");
            Assert.That(model, Does.Match(@"\bactiveId\s*:\s*null\b"),
                "activation must be tracked by stable tab id, not a DOM node");
            Assert.That(model, Does.Match(@"\bclosedTabs\s*:\s*\[\]"),
                "closed-tab history must live in the same in-memory model");

            Assert.That(primaryChord, Is.GreaterThanOrEqualTo(0),
                "Ctrl and Cmd must share the primary chord while Alt remains excluded");
            Assert.That(shiftTBranch, Is.GreaterThan(primaryChord),
                "the Ctrl/Cmd+Shift+T branch must exist in the central keydown handler");
            Assert.That(reopenCall, Is.GreaterThan(shiftTBranch),
                "Ctrl/Cmd+Shift+T must reopen a closed tab");
            Assert.That(plainTBranch, Is.GreaterThan(reopenCall),
                "the Shift+T reopen branch must be checked before the plain-T new-tab branch");
            Assert.That(createCall, Is.GreaterThan(plainTBranch),
                "plain Ctrl/Cmd+T must create a blank/start tab");
            Assert.That(create, Does.Match(@"\btitle\s*:\s*""New tab"""),
                "the new-tab command must create the prototype's start tab");
            Assert.That(create, Does.Match(@"\btype\s*:\s*""blank"""),
                "the new-tab command must create a blank tab rather than pretending a document exists");
            Assert.That(closeWBranch, Is.GreaterThan(primaryChord),
                "the Ctrl/Cmd+W branch must exist in the central keydown handler");
            Assert.That(closeActiveCall, Is.GreaterThan(closeWBranch),
                "Ctrl/Cmd+W must invoke closeActiveDocumentTab");
            Assert.That(closeActive, Does.Contain("return tab ? closeDocumentTab(tab.id) : false;"),
                "the active-close shortcut must route through the same id-based close path");

            Assert.That(closeFindById, Is.GreaterThanOrEqualTo(0),
                "closing must resolve the target by stable tab id");
            Assert.That(closeMissingGuard, Is.GreaterThan(closeFindById),
                "unknown tab ids must be ignored before any mutation");
            Assert.That(closeMissingReturn, Is.GreaterThan(closeMissingGuard),
                "the unknown-id close guard must bail out with false before any mutation");
            Assert.That(close, Does.Match(@"if\s*\(index\s*<\s*0\)\s*return\s+false\s*;"),
                "the close refusal must be an immediate false bailout inside closeDocumentTab");
            Assert.That(closeSplice, Is.GreaterThan(closeMissingReturn),
                "closing must splice exactly the resolved target out of the in-memory list");
            Assert.That(wasActiveDeclaration, Is.GreaterThanOrEqualTo(0),
                "the pre-close active state must be captured before removal");
            Assert.That(closeActiveBranch, Is.GreaterThan(closeSplice),
                "activation repair must be gated on the closed tab having been active");
            Assert.That(close, Does.Match(@"documentTabModel\.activeId\s*=\s*replacement\.id\s*;"));
            Assert.That(close, Does.Match(@"documentTabModel\.activeId\s*=\s*null\s*;"));
            Assert.That(activationAssignments.Length, Is.EqualTo(2),
                "closing an inactive tab must not mutate activation; only replacement/null assignments may exist");
            Assert.That(activationAssignments.All(index => index > closeActiveBranch && index < closeSync), Is.True,
                "both activation assignments must live inside the active-close branch before strip synchronization");
            Assert.That(surfaceBranch, Is.GreaterThan(closeSync),
                "content resurfacing after close must remain gated on the active-close path");
            Assert.That(surfaceCall, Is.GreaterThan(surfaceBranch),
                "only closing the active tab may resurface the central view");
            Assert.That(CountOccurrences(close, "surfaceDocumentTabContent("), Is.EqualTo(1),
                "an inactive tab close must not force a surface switch");
            Assert.That(close, Does.Contain("documentTabModel.closedTabs.push({"),
                "closing must push a metadata snapshot for browser-like reopen");
            Assert.That(close, Does.Match(@"\boriginalIndex\s*:\s*tab\.originalIndex\b"),
                "the snapshot must retain the tab's original strip position");
            Assert.That(close, Does.Match(@"\bindexAtClose\s*:\s*index\b"),
                "the snapshot must retain the strip position at close time");
            Assert.That(close, Does.Match(
                @"mockState\s*:\s*\{[\s\S]*?page\s*:\s*normalizedDocumentPage\(tab\.mockState\.page\)[\s\S]*?zoom\s*:\s*normalizedDocumentZoom\(tab\.mockState\.zoom\)"),
                "the closed snapshot must copy normalized per-tab page/zoom state");
            Assert.That(close, Does.Match(
                @"const\s+focusWasInsideTab\s*=[\s\S]*?tab\.element\.contains\(document\.activeElement\)"),
                "focus repair must know whether focus disappeared with the closed tab");
            Assert.That(close, Does.Match(@"if\s*\(focusWasInsideTab\)"),
                "focus repair must only run when focus was inside the removed tab");
            Assert.That(close, Does.Contain("querySelector(\".tab-select\") || newTabButton || homeView"),
                "focus repair must prefer the replacement tab and then a stable shell fallback");
            Assert.That(close, Does.Contain("focus({ preventScroll: true })"),
                "focus repair must not scroll the document unexpectedly");

            Assert.That(reopenPop, Is.GreaterThanOrEqualTo(0),
                "reopen must consume the closed-tab stack with pop for LIFO behavior");
            Assert.That(reopenEmptyGuard, Is.GreaterThan(reopenPop),
                "the empty-stack bailout must be checked immediately after pop");
            Assert.That(reopenEmptyReturn, Is.GreaterThan(reopenEmptyGuard),
                "an empty reopen stack must return null without fabricating a tab");
            Assert.That(reopen, Does.Match(
                @"documentTabModel\.closedTabs\.pop\(\);\s*if\s*\(!closed\)\s*return\s+null\s*;"),
                "the empty-stack return must be immediate after the LIFO pop");
            Assert.That(reopenInsert, Is.GreaterThan(reopenEmptyReturn),
                "reopen must insert only a real popped tab back into the live list");
            Assert.That(reopen, Does.Match(
                @"Number\.isFinite\(closed\.indexAtClose\)\s*\?\s*closed\.indexAtClose\s*:\s*closed\.originalIndex"),
                "reopen must prefer the index at close and fall back to the original index");
            Assert.That(reopen, Does.Match(
                @"const\s+insertionIndex\s*=\s*Math\.min\(\s*documentTabModel\.tabs\.length\s*,\s*Math\.max\(0\s*,[\s\S]*?preferredIndex"),
                "the restored insertion index must be clamped into the current strip bounds");
            Assert.That(reopen, Does.Contain("documentTabModel.tabs.splice(insertionIndex, 0, tab);"),
                "reopen must restore at the computed index rather than always appending");
            Assert.That(reopen, Does.Match(
                @"mockState\s*:\s*\{[\s\S]*?page\s*:\s*normalizedDocumentPage\(closed\.mockState\.page\)[\s\S]*?zoom\s*:\s*normalizedDocumentZoom\(closed\.mockState\.zoom\)"),
                "reopen must copy the closed tab's normalized page/zoom state into the restored tab");

            Assert.That(js, Does.Contain("tabStrip.addEventListener(\"click\", (event) => {"),
                "tab activation/close clicks must be delegated at the strip");
            Assert.That(js, Does.Contain("tabStrip.addEventListener(\"keydown\", (event) => {"),
                "tab roving-focus keys must be delegated at the strip");
            Assert.That(tabStripClick, Does.Contain("event.target.closest(\".tab-close\")"),
                "the click listener itself must resolve close-button clicks");
            Assert.That(tabStripClick, Does.Contain("tabStrip.contains(close)"),
                "close delegation must stay inside the strip listener");
            Assert.That(tabStripClick, Does.Contain("closeDocumentTab(tabElement instanceof HTMLElement ? tabElement.dataset.tab : \"\");"),
                "close-button delegation must invoke the id-based close path");
            Assert.That(tabStripClick, Does.Contain("event.target.closest(\".tab-select\")"),
                "the click listener itself must resolve tab-selection clicks");
            Assert.That(tabStripClick, Does.Contain("tabStrip.contains(select)"),
                "selection delegation must stay inside the strip listener");
            Assert.That(tabStripClick, Does.Contain("activateDocumentTabById(tabElement instanceof HTMLElement ? tabElement.dataset.tab : \"\", { scrollIntoView: true });"),
                "tab-selection delegation must activate by id and reveal clipped tabs");
            Assert.That(tabStripKeydown, Does.Contain("event.target.closest(\".tab-close\")"),
                "the keydown listener itself must handle focused close buttons");
            Assert.That(tabStripKeydown, Does.Contain("event.target.closest(\".tab-select\")"),
                "the keydown listener itself must resolve roving tab buttons");
            Assert.That(tabStripKeydown, Does.Contain("handleDocumentTabNavigationKey(ownerSelect, event.key)"),
                "close-button focus must borrow its owning tab for arrow/Home/End navigation");
            Assert.That(tabStripKeydown, Does.Contain("event.key === \"Delete\""),
                "the focused-tab Delete close must live in the strip keydown delegation path");
            Assert.That(tabStripKeydown, Does.Contain("closeDocumentTab(tabElement instanceof HTMLElement ? tabElement.dataset.tab : \"\");"),
                "Delete-key delegation must invoke the same id-based close path");
            Assert.That(buildTab, Does.Contain("select.className = \"tab-select\";"),
                "the constructed-tab slice must prove it contains the real select button before listener absence is meaningful");
            Assert.That(buildTab, Does.Contain("close.className = \"tab-close\";"),
                "the constructed-tab slice must prove it contains the real close button before listener absence is meaningful");
            Assert.That(updateTab, Does.Contain("select.setAttribute(\"aria-selected\""),
                "the tab-refresh slice must prove it contains the real roving-tab metadata before listener absence is meaningful");
            Assert.That(syncTabStrip, Does.Contain("updateDocumentTabElement(tab, index);"),
                "the strip-sync slice must prove it contains real tab synchronization before listener absence is meaningful");
            Assert.That(buildTab, Does.Not.Contain("addEventListener"),
                "constructed tab elements must not own per-tab listeners");
            Assert.That(updateTab, Does.Not.Contain("addEventListener"),
                "tab refresh must not attach per-tab listeners");
            Assert.That(syncTabStrip, Does.Not.Contain("addEventListener"),
                "strip synchronization must not attach per-tab listeners");

            Assert.That(tabSupportsEditor, Does.Match(@"tab\.type\s*===\s*""pdf"""),
                "only pdf tabs may surface the editor");
            Assert.That(setView, Does.Match(
                @"nextView\s*===\s*""editor""\s*&&\s*!activeTabSupportsEditor\(\)"),
                "editor entry must be guarded centrally in setView");
            Assert.That(setView, Does.Match(
                @"showToast\(editorEntryBlockedMessage\(\)[\s\S]*?return\s+false"),
                "a blocked editor entry must explain itself and refuse the view switch");
            Assert.That(js, Does.Contain("if (!activeDocumentTab())"),
                "the zero-tab state must have an explicit editor-entry explanation");
            Assert.That(noTabHome, Is.GreaterThan(noTabBranch),
                "a null tab must surface Home");
            Assert.That(pdfBranch, Is.GreaterThan(noTabHome),
                "the pdf-capable branch must be distinct from the null-tab branch");
            Assert.That(editorSurface, Is.GreaterThan(pdfBranch),
                "a pdf tab must surface Editor");
            Assert.That(fallbackHome, Is.GreaterThan(editorSurface),
                "blank/non-pdf tabs must fall back to Home");

            Assert.That(captureState, Does.Contain("tab.mockState.page = normalizedDocumentPage(state.page);"),
                "leaving an editor tab must capture its page into per-tab state");
            Assert.That(captureState, Does.Contain("tab.mockState.zoom = normalizedDocumentZoom(state.zoom);"),
                "leaving an editor tab must capture its zoom into per-tab state");
            Assert.That(activate, Does.Contain("captureActiveDocumentTabState();"),
                "tab activation must capture the outgoing editor tab before switching ownership");
            Assert.That(close, Does.Contain("captureActiveDocumentTabState();"),
                "closing the active editor tab must capture its final page/zoom state");
            Assert.That(surface, Does.Contain("restoreDocumentTabMockState(tab);"),
                "the pdf surfacing path must restore the tab-scoped page/zoom state");
            Assert.That(restoreState, Does.Contain("const page = normalizedDocumentPage(tab.mockState.page);"));
            Assert.That(restoreState, Does.Contain("const zoom = normalizedDocumentZoom(tab.mockState.zoom);"));
            Assert.That(hiddenRestoreBranch, Is.GreaterThanOrEqualTo(0),
                "restore must branch explicitly on whether the editor view is still hidden");
            Assert.That(deferredRestoreAssignment, Is.GreaterThan(hiddenRestoreBranch),
                "the hidden-editor branch must defer the normalized page restore");
            Assert.That(deferredRestoreReturn, Is.GreaterThan(deferredRestoreAssignment),
                "the deferred branch must return before the immediate restore path");
            Assert.That(immediateRestoreClear, Is.GreaterThan(deferredRestoreReturn),
                "the visible-editor branch must clear any stale deferred restore payload");
            Assert.That(immediateRestoreGoTo, Is.GreaterThan(immediateRestoreClear),
                "the visible-editor branch must navigate immediately after clearing the payload");
            Assert.That(js, Does.Contain("let pendingDocumentPageRestore = null;"),
                "the deferred editor restore payload must be explicit local state");
            Assert.That(restoreState, Does.Contain("pendingDocumentPageRestore = page;"),
                "the deferred payload must be the normalized immutable page value");
            Assert.That(restoreState, Does.Not.Contain("pendingDocumentPageRestore = tab.mockState"),
                "the deferred payload must not retain mutable tab state by reference");
            Assert.That(pendingCopy, Is.GreaterThanOrEqualTo(0),
                "the editor view must copy the deferred page before consuming it");
            Assert.That(pendingClear, Is.GreaterThan(pendingCopy),
                "the deferred page must be cleared after the immutable copy is taken");
            Assert.That(pendingGoTo, Is.GreaterThan(pendingClear),
                "the deferred restore must navigate from the copied value, not mutable shared state");

            Assert.That(js, Does.Not.Match(
                @"\b(?:localStorage|sessionStorage|indexedDB)\b|document\.cookie|\bfetch\s*\(|\bXMLHttpRequest\b"),
                "prototype tab state must remain in memory and the static prototype must not persist or network");
        });
    }

    [Test]
    public void BrowserPrototypeInteractionHardeningPinsTheNewAuditContracts()
    {
        string root = ProjectRoot();
        string jsPath = Path.Combine(root, "prototype", "winui", "winui.js");
        string indexPath = Path.Combine(root, "prototype", "winui", "index.html");
        Assert.That(File.Exists(jsPath), Is.True, "prototype/winui/winui.js must exist");
        Assert.That(File.Exists(indexPath), Is.True, "prototype/winui/index.html must exist");
        if (!File.Exists(jsPath) || !File.Exists(indexPath))
            return;

        string js = File.ReadAllText(jsPath);
        string index = File.ReadAllText(indexPath);
        string setView = SliceJavaScriptFunction(js, "setView");
        string showToast = SliceJavaScriptFunction(js, "showToast");
        string scrollTab = SliceJavaScriptFunction(js, "scrollDocumentTabIntoView");
        string activate = SliceJavaScriptFunction(js, "activateDocumentTab");
        string buildTab = SliceJavaScriptFunction(js, "buildDocumentTabElement");
        string updateTab = SliceJavaScriptFunction(js, "updateDocumentTabElement");
        string close = SliceJavaScriptFunction(js, "closeDocumentTab");
        string openFileTile = SliceJavaScriptFunction(js, "openFileTileInEditor");

        int keydownStart = js.IndexOf("document.addEventListener(\"keydown\", (event) => {", StringComparison.Ordinal);
        string keydown = SliceJavaScriptBlock(js, keydownStart);
        int auxClickStart = js.IndexOf("tabStrip.addEventListener(\"auxclick\", (event) => {", StringComparison.Ordinal);
        string auxClick = SliceJavaScriptBlock(js, auxClickStart);
        int mouseDownStart = js.IndexOf("tabStrip.addEventListener(\"mousedown\", (event) => {", StringComparison.Ordinal);
        string mouseDown = SliceJavaScriptBlock(js, mouseDownStart);
        int wheelStart = js.IndexOf("tabStrip.addEventListener(\"wheel\", (event) => {", StringComparison.Ordinal);
        string wheel = SliceJavaScriptBlock(js, wheelStart);
        int searchKeydownStart = js.IndexOf("documentSearchInput.addEventListener(\"keydown\", (event) => {", StringComparison.Ordinal);
        string searchKeydown = SliceJavaScriptBlock(js, searchKeydownStart);

        int editorFrameBranch = setView.IndexOf("if (state.view === \"editor\")", StringComparison.Ordinal);
        int staleEditorGuard = editorFrameBranch < 0 ? -1 : setView.IndexOf("if (state.view !== \"editor\")", editorFrameBranch, StringComparison.Ordinal);
        int staleEditorReturn = staleEditorGuard < 0 ? -1 : setView.IndexOf("return;", staleEditorGuard, StringComparison.Ordinal);
        int pendingCopy = staleEditorReturn < 0 ? -1 : setView.IndexOf("const pendingPage = pendingDocumentPageRestore;", staleEditorReturn, StringComparison.Ordinal);

        int shiftTBranch = keydown.IndexOf("if (primaryChord && event.shiftKey && key === \"t\")", StringComparison.Ordinal);
        int reopenStackGuard = shiftTBranch < 0 ? -1 : keydown.IndexOf("if (documentTabModel.closedTabs.length > 0)", shiftTBranch, StringComparison.Ordinal);
        int reopenPreventDefault = reopenStackGuard < 0 ? -1 : keydown.IndexOf("event.preventDefault();", reopenStackGuard, StringComparison.Ordinal);
        int reopenCall = reopenPreventDefault < 0 ? -1 : keydown.IndexOf("reopenClosedDocumentTab();", reopenPreventDefault, StringComparison.Ordinal);
        int closeWBranch = keydown.IndexOf("if (primaryChord && !event.shiftKey && key === \"w\")", StringComparison.Ordinal);
        int closeTabsGuard = closeWBranch < 0 ? -1 : keydown.IndexOf("if (documentTabModel.tabs.length > 0)", closeWBranch, StringComparison.Ordinal);
        int closePreventDefault = closeTabsGuard < 0 ? -1 : keydown.IndexOf("event.preventDefault();", closeTabsGuard, StringComparison.Ordinal);
        int closeCall = closePreventDefault < 0 ? -1 : keydown.IndexOf("closeActiveDocumentTab();", closePreventDefault, StringComparison.Ordinal);

        int transientBranch = showToast.IndexOf("if (transient)", StringComparison.Ordinal);
        int transientDuration = transientBranch < 0 ? -1 : showToast.IndexOf("}, 2600);", transientBranch, StringComparison.Ordinal);
        int noResultsGuard = searchKeydown.IndexOf("if (visibleResults.length === 0)", StringComparison.Ordinal);
        int noResultsReturn = noResultsGuard < 0 ? -1 : searchKeydown.IndexOf("return;", noResultsGuard, StringComparison.Ordinal);
        int searchPreventDefault = noResultsReturn < 0 ? -1 : searchKeydown.IndexOf("event.preventDefault();", noResultsReturn, StringComparison.Ordinal);
        int searchTargetClick = searchPreventDefault < 0 ? -1 : searchKeydown.IndexOf("target.click();", searchPreventDefault, StringComparison.Ordinal);
        int searchTargetFocus = searchTargetClick < 0 ? -1 : searchKeydown.IndexOf("target.focus({ preventScroll: true });", searchTargetClick, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            foreach (var (body, name) in new[]
            {
                (setView, "setView"),
                (showToast, "showToast"),
                (scrollTab, "scrollDocumentTabIntoView"),
                (activate, "activateDocumentTab"),
                (buildTab, "buildDocumentTabElement"),
                (updateTab, "updateDocumentTabElement"),
                (close, "closeDocumentTab"),
                (openFileTile, "openFileTileInEditor"),
                (keydown, "document keydown handler"),
                (auxClick, "tabStrip auxclick listener"),
                (mouseDown, "tabStrip mousedown listener"),
                (wheel, "tabStrip wheel listener"),
                (searchKeydown, "document search keydown listener")
            })
            {
                Assert.That(body, Is.Not.Empty, $"the prototype must define the {name} slice");
            }

            // Bounded in-memory history: the prototype mirrors the native cap
            // and evicts the oldest metadata-only entry rather than growing forever.
            Assert.That(js, Does.Match(@"const\s+CLOSED_TAB_HISTORY_LIMIT\s*=\s*25\s*;"),
                "the closed-tab stack cap must stay explicit and browser-parity bounded");
            Assert.That(close, Does.Match(
                @"while\s*\(documentTabModel\.closedTabs\.length\s*>\s*CLOSED_TAB_HISTORY_LIMIT\)\s*documentTabModel\.closedTabs\.shift\(\);"),
                "the close path must evict the oldest entry once the cap is exceeded");

            // APG roving tabindex: close buttons remain clickable but never
            // become extra Tab stops inside the tablist. This is pinned both
            // for dynamically built/refreshed tabs and for the seeded markup.
            Assert.That(buildTab, Does.Match(@"close\.tabIndex\s*=\s*-1\s*;"),
                "dynamically built close buttons must stay out of the roving tab order");
            Assert.That(updateTab, Does.Match(@"close\.tabIndex\s*=\s*-1\s*;"),
                "tab refreshes must not re-add close buttons to the roving tab order");
            Assert.That(index, Does.Match(@"class=""tab-close""[^>]*tabindex=""-1"""),
                "the seeded close buttons must carry the same tabindex contract");

            // Middle-click parity: auxclick anywhere on a tab closes it, while
            // mousedown suppresses the host browser's auto-scroll mode.
            Assert.That(auxClick, Does.Contain("event.button !== 1"),
                "auxclick must be restricted to the middle button");
            Assert.That(auxClick, Does.Contain("event.target.closest(\".document-tab\")"),
                "middle-click close must resolve the owning tab through strip delegation");
            Assert.That(auxClick, Does.Contain("event.preventDefault();"));
            Assert.That(auxClick, Does.Contain("closeDocumentTab(tabElement.dataset.tab);"),
                "middle-click close must route through the same id-based close path");
            Assert.That(mouseDown, Does.Contain("event.button === 1"),
                "the middle-click auto-scroll suppression must be limited to the middle button");
            Assert.That(mouseDown, Does.Contain("event.preventDefault();"));

            // Overflowed strips stay keyboard/pointer usable: activation can
            // reveal a clipped pill and vertical wheel motion scrolls the strip
            // horizontally only when it can actually move.
            Assert.That(scrollTab, Does.Contain("tab.element.scrollIntoView({"));
            Assert.That(scrollTab, Does.Contain("inline: \"nearest\""),
                "tab reveal must use the least disruptive horizontal scroll");
            Assert.That(activate, Does.Contain("options.scrollIntoView === true"),
                "activation must make scroll reveal an explicit caller choice");
            Assert.That(close, Does.Contain("scrollDocumentTabIntoView(replacement);"),
                "closing the active tab must reveal the replacement pill");
            Assert.That(wheel, Does.Contain("event.ctrlKey || event.deltaY === 0"),
                "Ctrl+wheel browser zoom and nonvertical wheel input must not be claimed");
            Assert.That(wheel, Does.Contain("const overflowDistance = tabStrip.scrollWidth - tabStrip.clientWidth;"));
            Assert.That(wheel, Does.Contain("if (!canScroll)"),
                "wheel input must fall through at either overflow end");
            Assert.That(wheel, Does.Contain("tabStrip.scrollTo({"));
            Assert.That(wheel, Does.Contain("behavior: motionIsReduced() ? \"auto\" : \"smooth\""),
                "overflow wheel scrolling must honor reduced motion");

            // Opening a file with a blank start tab converts that tab into the
            // document instead of refusing the gesture or spawning a duplicate.
            Assert.That(openFileTile, Does.Contain("activeTab && activeTab.type === \"blank\""));
            Assert.That(openFileTile, Does.Contain("activeTab.title = tileDocumentTitle(tile);"));
            Assert.That(openFileTile, Does.Contain("activeTab.type = \"pdf\";"));
            Assert.That(openFileTile, Does.Match(
                @"activeTab\.mockState\s*=\s*\{[\s\S]*?page\s*:\s*1[\s\S]*?zoom\s*:\s*100"),
                "blank-tab conversion must reset the per-tab mock document state");
            Assert.That(openFileTile, Does.Contain("syncDocumentTabStrip();"));

            // Reduced motion may shorten animation but never reading time.
            Assert.That(transientBranch, Is.GreaterThanOrEqualTo(0));
            Assert.That(transientDuration, Is.GreaterThan(transientBranch),
                "the transient toast display duration must remain 2600ms regardless of motion preference");

            // A same-frame return Home must not let a stale editor rAF consume
            // the deferred page restore, and leaving Editor collapses its search UI.
            Assert.That(staleEditorGuard, Is.GreaterThan(editorFrameBranch));
            Assert.That(staleEditorReturn, Is.GreaterThan(staleEditorGuard));
            Assert.That(pendingCopy, Is.GreaterThan(staleEditorReturn),
                "the deferred page copy must happen only after the still-in-Editor recheck");
            Assert.That(setView, Does.Contain("if (nextView !== \"editor\" && !searchPanel.hidden)"));
            Assert.That(setView, Does.Contain("setSearchVisible(false);"),
                "editor search state must not leak across view switches");

            // No-op close/reopen chords stay unclaimed; preventDefault happens
            // only after the guard proves the command can perform.
            Assert.That(reopenStackGuard, Is.GreaterThan(shiftTBranch));
            Assert.That(reopenPreventDefault, Is.GreaterThan(reopenStackGuard));
            Assert.That(reopenCall, Is.GreaterThan(reopenPreventDefault));
            Assert.That(closeTabsGuard, Is.GreaterThan(closeWBranch));
            Assert.That(closePreventDefault, Is.GreaterThan(closeTabsGuard));
            Assert.That(closeCall, Is.GreaterThan(closePreventDefault));
            Assert.That(keydown, Does.Match(
                @"\(event\.ctrlKey\s*\|\|\s*event\.metaKey\)\s*&&\s*!event\.altKey\s*&&\s*!event\.shiftKey\s*&&\s*key\s*===\s*""s"""),
                "Ctrl/Cmd+S must remain excluded when Shift is down");

            // Enter in document search activates the current/first visible
            // result, while an empty result set stays an unclaimed no-op.
            Assert.That(searchKeydown, Does.Contain("const visibleResults = searchResults.filter((result) => !result.hidden);"));
            Assert.That(noResultsReturn, Is.GreaterThan(noResultsGuard),
                "Enter with no visible search results must remain a no-op");
            Assert.That(searchPreventDefault, Is.GreaterThan(noResultsReturn),
                "Enter is claimed only after a visible target exists");
            Assert.That(searchTargetClick, Is.GreaterThan(searchPreventDefault),
                "Enter must activate the current/first visible search result");
            Assert.That(searchTargetFocus, Is.GreaterThan(searchTargetClick),
                "search activation must move keyboard focus to the result");

            Assert.That(index, Does.Contain("aria-keyshortcuts=\"Control+T Meta+T\""),
                "the new-tab button must advertise both Ctrl and Cmd forms to assistive technology");
        });
    }

    [Test]
    public void BrowserPrototypeRound2ResidualNitsStayPinned()
    {
        // 2026-12-18 round-2 prototype residuals: line/page-mode wheel input
        // normalizes through one helper in both wheel handlers; the ctrl+wheel
        // zoom guard proves a nonzero normalized delta before claiming the
        // gesture; blank/pdf tabs carry per-type glyphs that refresh in place;
        // Delete AND Backspace close the owning tab from both the close button
        // and the selector; the live region has exactly one writer; and a
        // tile click with no convertible blank tab opens a NEW pdf tab.
        string root = ProjectRoot();
        string jsPath = Path.Combine(root, "prototype", "winui", "winui.js");
        string indexPath = Path.Combine(root, "prototype", "winui", "index.html");
        Assert.That(File.Exists(jsPath), Is.True, "prototype/winui/winui.js must exist");
        Assert.That(File.Exists(indexPath), Is.True, "prototype/winui/index.html must exist");
        if (!File.Exists(jsPath) || !File.Exists(indexPath))
            return;

        string js = File.ReadAllText(jsPath);
        string index = File.ReadAllText(indexPath);
        string normalizeWheel = SliceJavaScriptFunction(js, "normalizedWheelDeltaY");
        string typeIcon = SliceJavaScriptFunction(js, "documentTabTypeIconId");
        string buildTab = SliceJavaScriptFunction(js, "buildDocumentTabElement");
        string updateTab = SliceJavaScriptFunction(js, "updateDocumentTabElement");
        string syncTabStrip = SliceJavaScriptFunction(js, "syncDocumentTabStrip");
        string openFileTile = SliceJavaScriptFunction(js, "openFileTileInEditor");

        int documentWheelStart = js.IndexOf("documentScroll.addEventListener(\"wheel\", (event) => {", StringComparison.Ordinal);
        string documentWheel = SliceJavaScriptBlock(js, documentWheelStart);
        int stripWheelStart = js.IndexOf("tabStrip.addEventListener(\"wheel\", (event) => {", StringComparison.Ordinal);
        string stripWheel = SliceJavaScriptBlock(js, stripWheelStart);
        int tabStripKeydownStart = js.IndexOf("tabStrip.addEventListener(\"keydown\", (event) => {", StringComparison.Ordinal);
        string tabStripKeydown = SliceJavaScriptBlock(js, tabStripKeydownStart);

        int zoomNormalize = documentWheel.IndexOf("const deltaY = normalizedWheelDeltaY(event, documentScroll.clientHeight);", StringComparison.Ordinal);
        int zoomZeroGuard = zoomNormalize < 0 ? -1 : documentWheel.IndexOf("if (deltaY === 0)", zoomNormalize, StringComparison.Ordinal);
        int zoomPreventDefault = zoomZeroGuard < 0 ? -1 : documentWheel.IndexOf("event.preventDefault();", zoomZeroGuard, StringComparison.Ordinal);

        int closeBranchResolve = tabStripKeydown.IndexOf("event.target.closest(\".tab-close\")", StringComparison.Ordinal);
        int closeBranchDelete = closeBranchResolve < 0 ? -1 : tabStripKeydown.IndexOf(
            "event.key === \"Delete\" || event.key === \"Backspace\"", closeBranchResolve, StringComparison.Ordinal);
        int closeBranchClose = closeBranchDelete < 0 ? -1 : tabStripKeydown.IndexOf("closeDocumentTab(", closeBranchDelete, StringComparison.Ordinal);
        int selectBranchResolve = closeBranchClose < 0 ? -1 : tabStripKeydown.IndexOf("event.target.closest(\".tab-select\")", closeBranchClose, StringComparison.Ordinal);
        int selectBranchDelete = selectBranchResolve < 0 ? -1 : tabStripKeydown.IndexOf(
            "event.key === \"Delete\" || event.key === \"Backspace\"", selectBranchResolve, StringComparison.Ordinal);
        int selectBranchClose = selectBranchDelete < 0 ? -1 : tabStripKeydown.IndexOf("closeDocumentTab(", selectBranchDelete, StringComparison.Ordinal);

        int blankConversion = openFileTile.IndexOf("activeTab && activeTab.type === \"blank\"", StringComparison.Ordinal);
        int conversionReturn = blankConversion < 0 ? -1 : openFileTile.IndexOf("return;", blankConversion, StringComparison.Ordinal);
        int newTabSerial = conversionReturn < 0 ? -1 : openFileTile.IndexOf("documentTabModel.nextTabSerial", conversionReturn, StringComparison.Ordinal);
        int fileTabId = newTabSerial < 0 ? -1 : openFileTile.IndexOf("id: `file-tab-${serial}`", newTabSerial, StringComparison.Ordinal);
        int newTabType = fileTabId < 0 ? -1 : openFileTile.IndexOf("type: \"pdf\"", fileTabId, StringComparison.Ordinal);
        int newTabPush = newTabType < 0 ? -1 : openFileTile.IndexOf("documentTabModel.tabs.push(tab);", newTabType, StringComparison.Ordinal);
        int newTabActivate = newTabPush < 0 ? -1 : openFileTile.IndexOf("activateDocumentTab(tab, { scrollIntoView: true });", newTabPush, StringComparison.Ordinal);

        Assert.Multiple(() =>
        {
            foreach (var (body, name) in new[]
            {
                (normalizeWheel, "normalizedWheelDeltaY"),
                (typeIcon, "documentTabTypeIconId"),
                (buildTab, "buildDocumentTabElement"),
                (updateTab, "updateDocumentTabElement"),
                (syncTabStrip, "syncDocumentTabStrip"),
                (openFileTile, "openFileTileInEditor"),
                (documentWheel, "documentScroll wheel listener"),
                (stripWheel, "tabStrip wheel listener"),
                (tabStripKeydown, "tabStrip keydown delegation listener")
            })
            {
                Assert.That(body, Is.Not.Empty, $"the prototype must define the {name} slice");
            }

            // Wheel normalization: one shared helper understands line/page
            // delta modes, and BOTH wheel surfaces route through it.
            Assert.That(js, Does.Contain("const WHEEL_LINE_HEIGHT_PIXELS = 16;"),
                "line-mode wheel input must convert through an explicit line-height constant");
            Assert.That(normalizeWheel, Does.Contain("event.deltaMode === 1"),
                "the helper must recognize line-mode wheel deltas");
            Assert.That(normalizeWheel, Does.Contain("event.deltaMode === 2"),
                "the helper must recognize page-mode wheel deltas");
            Assert.That(normalizeWheel, Does.Contain("return event.deltaY;"),
                "pixel-mode wheel deltas must pass through unchanged");
            Assert.That(documentWheel, Does.Contain("normalizedWheelDeltaY(event, documentScroll.clientHeight)"),
                "the document ctrl+wheel zoom must normalize through the shared helper");
            Assert.That(stripWheel, Does.Contain("normalizedWheelDeltaY(event, tabStrip.clientWidth)"),
                "the strip overflow wheel must normalize through the shared helper");

            // Ctrl+wheel zoom ordering: normalize BEFORE the zero guard,
            // and the zero guard BEFORE claiming the gesture — a zero-delta
            // wobble must never eat the input as a zoom no-op.
            Assert.That(zoomNormalize, Is.GreaterThanOrEqualTo(0));
            Assert.That(zoomZeroGuard, Is.GreaterThan(zoomNormalize),
                "the normalized zero-delta guard must follow normalization");
            Assert.That(zoomPreventDefault, Is.GreaterThan(zoomZeroGuard),
                "the zoom gesture may only be claimed after a nonzero normalized delta is proven");

            // Per-type glyphs: blank/start tabs wear the home glyph (they
            // surface the library), pdf tabs the file-text document glyph,
            // and a type conversion refreshes the live element in place.
            Assert.That(typeIcon, Does.Contain("type === \"blank\" ? \"#i-home\" : \"#i-file-text\""),
                "blank/pdf tab types must map to distinct home/document glyphs");
            Assert.That(index, Does.Contain("id=\"i-home\""),
                "the inline sprite must really provide the home glyph the mapping references");
            Assert.That(index, Does.Contain("id=\"i-file-text\""),
                "the inline sprite must really provide the document glyph the mapping references");
            Assert.That(buildTab, Does.Contain("createSvgIcon(\"icon tab-icon\", documentTabTypeIconId(tab.type))"),
                "constructed tabs must resolve their glyph through the per-type mapping");
            Assert.That(updateTab, Does.Contain("iconUse.setAttribute(\"href\", documentTabTypeIconId(tab.type))"),
                "tab refreshes must re-resolve the glyph so an in-place blank→pdf conversion updates the icon");

            // APG deletable-tablist parity: Delete and Backspace close the
            // OWNING tab from a focused close button AND from the selector,
            // each routed through the id-based close path.
            Assert.That(closeBranchResolve, Is.GreaterThanOrEqualTo(0),
                "the keydown listener must resolve focused close buttons");
            Assert.That(closeBranchDelete, Is.GreaterThan(closeBranchResolve),
                "Delete/Backspace on a focused close button must be handled in the close-button branch");
            Assert.That(closeBranchClose, Is.GreaterThan(closeBranchDelete),
                "the close-button Delete/Backspace branch must invoke the id-based close path");
            Assert.That(selectBranchResolve, Is.GreaterThan(closeBranchClose),
                "the selector branch must follow the close-button branch in the delegation chain");
            Assert.That(selectBranchDelete, Is.GreaterThan(selectBranchResolve),
                "Delete/Backspace on the tab selector must be handled in the selector branch");
            Assert.That(selectBranchClose, Is.GreaterThan(selectBranchDelete),
                "the selector Delete/Backspace branch must invoke the same id-based close path");
            Assert.That(CountOccurrences(tabStripKeydown, "event.key === \"Delete\" || event.key === \"Backspace\""),
                Is.EqualTo(2),
                "exactly the close-button and selector branches may own the close keys");

            // Single live-region writer: strip synchronization repairs the
            // DOM/labels but never writes the status region — every mutation
            // gesture ends in exactly one announceTabStripStatus call, so a
            // write here would double-announce.
            Assert.That(syncTabStrip, Does.Contain("updateDocumentTabElement(tab, index);"),
                "the strip-sync slice must prove it holds real synchronization before writer absence is meaningful");
            Assert.That(syncTabStrip, Does.Contain("Document tabs, no tabs open"),
                "the strip-sync slice must prove it holds the empty-state label swap");
            Assert.That(syncTabStrip, Does.Not.Contain("tabStripStatus.textContent"),
                "syncDocumentTabStrip must never write the live region — single writer, single mutation");
            Assert.That(CountOccurrences(js, "tabStripStatus.textContent"), Is.EqualTo(3),
                "the whole file may only carry the announce helper's clear/rewrite mutations");
            Assert.That(js, Does.Contain("function announceTabStripStatus(message)"),
                "the single live-region writer must exist for the invariant to be meaningful");

            // Tile click with no convertible blank tab: open the clicked
            // document in a NEW pdf tab instead of silently ignoring the
            // gesture or re-surfacing the previous document.
            Assert.That(blankConversion, Is.GreaterThanOrEqualTo(0),
                "the blank-tab conversion branch must still exist as the first tile-open path");
            Assert.That(conversionReturn, Is.GreaterThan(blankConversion),
                "the conversion branch must return before the new-tab path");
            Assert.That(newTabSerial, Is.GreaterThan(conversionReturn),
                "the non-blank tile click must allocate a fresh tab serial after the conversion branch");
            Assert.That(fileTabId, Is.GreaterThan(newTabSerial),
                "the new tab must carry a file-tab- id distinct from blank new-tab- ids");
            Assert.That(newTabType, Is.GreaterThan(fileTabId),
                "the tile-opened tab must be a pdf document tab");
            Assert.That(newTabPush, Is.GreaterThan(newTabType),
                "the new document tab must join the in-memory strip model");
            Assert.That(newTabActivate, Is.GreaterThan(newTabPush),
                "the tile-opened tab must activate so the strip shows the document ownership change");
        });
    }

    [Test]
    public void HomeTilesActivateAcrossTheFullCardThroughASingleClickPath()
    {
        // V7 Home fix pass: the activation Button inside each folder/file
        // card carries the 6-DIP inset on its OWN Padding and stretches
        // edge to edge, so the entire visible card (labels, whitespace and
        // the former padding ring — not just the icon) invokes exactly one
        // Click. The card Border must never grow a second activation path
        // (Tapped/Click) or a press could double-invoke/double-toggle.
        string xaml = ReadWinUi("Pages", "HomePage.xaml");

        // The exact-count structural assertions are scoped to the two tile
        // template bodies, not the whole file — unrelated future UI may
        // legitimately reuse the same literal attribute values.
        int folderTemplateStart = xaml.IndexOf("x:Key=\"FolderTileTemplate\"", StringComparison.Ordinal);
        int fileTemplateStart = xaml.IndexOf("x:Key=\"FileTileTemplate\"", StringComparison.Ordinal);
        int resourcesEnd = xaml.IndexOf("</Page.Resources>", fileTemplateStart, StringComparison.Ordinal);
        Assert.That(folderTemplateStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(fileTemplateStart, Is.GreaterThan(folderTemplateStart));
        Assert.That(resourcesEnd, Is.GreaterThan(fileTemplateStart));
        string folderTemplate = xaml.Substring(folderTemplateStart, fileTemplateStart - folderTemplateStart);
        string fileTemplate = xaml.Substring(fileTemplateStart, resourcesEnd - fileTemplateStart);

        Assert.Multiple(() =>
        {
            foreach (var (template, name) in new[] { (folderTemplate, "folder"), (fileTemplate, "file") })
            {
                Assert.That(CountOccurrences(template, "Padding=\"6\""), Is.EqualTo(1),
                    $"{name} activation button carries the card inset");
                Assert.That(CountOccurrences(template, "HorizontalAlignment=\"Stretch\""), Is.EqualTo(1),
                    $"{name} activation button stretches edge to edge horizontally");
                Assert.That(CountOccurrences(template, "VerticalAlignment=\"Stretch\""), Is.EqualTo(1),
                    $"{name} activation button stretches edge to edge vertically");
            }

            Assert.That(xaml, Does.Not.Contain("Tapped="),
                "tile borders must not add a second activation path beside the full-card Button");
            Assert.That(xaml, Does.Not.Contain(
                "TileBorder\" Margin=\"20,12\" CornerRadius=\"{ThemeResource ThemeRadiusCard}\" Padding"),
                "the inset lives on the activation button, not the card border — a border-side " +
                "padding ring is dead to clicks");
            Assert.That(xaml, Does.Contain("<ContentPresenter Margin=\"{TemplateBinding Padding}\"/>"),
                "InvisibleButtonStyle must consume Padding or the inset would silently vanish");

            // The check badge stays a non-hit-test overlay z-ordered AFTER
            // the activation button (above the full-card surface).
            int buttonClose = fileTemplate.IndexOf("</Button>", StringComparison.Ordinal);
            int badgeOpen = fileTemplate.IndexOf("<Border Width=\"24\"", StringComparison.Ordinal);
            Assert.That(buttonClose, Is.GreaterThanOrEqualTo(0));
            Assert.That(badgeOpen, Is.GreaterThan(buttonClose),
                "the selection badge must follow the activation button in z-order");
        });
    }

    [Test]
    public void HomeSmoothScrollUnsubscribesTheStaticRenderingEventOnUnload()
    {
        // CompositionTarget.Rendering is a STATIC event: a handler left
        // subscribed after navigation keeps the page (and its visual tree)
        // alive and keeps writing offsets into a detached ScrollViewer.
        // Unload must cancel the animation, and the cancel must unsubscribe.
        string home = ReadWinUi("Pages", "HomePage.xaml.cs");

        int unloadedStart = home.IndexOf("private void HomePage_Unloaded", StringComparison.Ordinal);
        int cancelStart = home.IndexOf("private void CancelSmoothScrollAnimation", StringComparison.Ordinal);
        Assert.That(unloadedStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(cancelStart, Is.GreaterThanOrEqualTo(0));
        string unloaded = SliceMethodBody(home, unloadedStart);
        string cancel = SliceMethodBody(home, cancelStart);

        Assert.Multiple(() =>
        {
            Assert.That(unloaded, Does.Contain("CancelSmoothScrollAnimation("),
                "unload must cancel the in-flight smooth-scroll animation");
            Assert.That(cancel, Does.Contain("CompositionTarget.Rendering -= HomeCompositionTarget_Rendering"),
                "the cancel path must unsubscribe the static rendering event");
            Assert.That(home, Does.Match(
                @"CompositionTarget\.Rendering \+= HomeCompositionTarget_Rendering"),
                "the subscription side must exist (sanity that the handler name is correct)");
        });
    }

    [Test]
    public void HomeDropHandlersMarkHandledBeforeTheFirstAwait()
    {
        // Routed drag events finish bubbling during the synchronous dispatch,
        // so an e.Handled assignment after the first await is dead code — the
        // same drop would keep traveling to the page-level handler in the
        // async gap and double-process (move + import). Both handlers must
        // mark Handled (and take the deferral) synchronously.
        string home = ReadWinUi("Pages", "HomePage.xaml.cs");

        int folderStart = home.IndexOf("private async void FolderTile_Drop", StringComparison.Ordinal);
        int folderEnd = home.IndexOf("private void UpdateFolderDropState", folderStart, StringComparison.Ordinal);
        Assert.That(folderStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(folderEnd, Is.GreaterThan(folderStart));
        string folderDrop = home.Substring(folderStart, folderEnd - folderStart);

        int pageStart = home.IndexOf("private async void HomePage_Drop", StringComparison.Ordinal);
        int pageEnd = home.IndexOf("private HomeTile GetFolderTileFromSource", pageStart, StringComparison.Ordinal);
        Assert.That(pageStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(pageEnd, Is.GreaterThan(pageStart));
        string pageDrop = home.Substring(pageStart, pageEnd - pageStart);

        Assert.Multiple(() =>
        {
            foreach (var (body, name) in new[] { (folderDrop, "FolderTile_Drop"), (pageDrop, "HomePage_Drop") })
            {
                int handled = body.IndexOf("e.Handled = true;", StringComparison.Ordinal);
                int deferral = body.IndexOf("e.GetDeferral()", StringComparison.Ordinal);
                // Statement-position awaits only — prose comments may use the word.
                var awaitMatch = Regex.Match(body, "(?m)^\\s+await ");
                Assert.That(handled, Is.GreaterThanOrEqualTo(0), $"{name} must mark the drop handled");
                Assert.That(deferral, Is.GreaterThan(handled), $"{name} deferral follows the handled mark");
                Assert.That(awaitMatch.Success, Is.True, $"{name} awaits at least once");
                Assert.That(awaitMatch.Index, Is.GreaterThan(deferral),
                    $"{name} must not await before marking Handled — the bubble completes synchronously");
                Assert.That(CountOccurrences(body, "e.Handled = true;"), Is.EqualTo(1),
                    $"{name} marks handled exactly once (the post-await tail assignment was dead code)");
            }
        });
    }

    [Test]
    public void HomeTileAccessibleNamesAreLocalizedAndDeclarative()
    {
        // The add tile must never expose its raw HomeTile_Add smoke id as
        // the UIA name. The declarative AccessibleName binding cannot be
        // clobbered by the AutomationId re-evaluation that fires on
        // theme/rename/language sweeps — the imperative re-stamp it
        // replaced raced exactly that path and lost.
        string xaml = ReadWinUi("Pages", "HomePage.xaml");
        string model = ReadWinUi("Models", "HomeTile.cs");
        string home = ReadWinUi("Pages", "HomePage.xaml.cs");

        Assert.Multiple(() =>
        {
            Assert.That(xaml, Does.Contain(
                "AutomationProperties.Name=\"{x:Bind AccessibleName, Mode=OneWay}\""));
            Assert.That(xaml, Does.Not.Contain(
                "AutomationProperties.Name=\"{x:Bind AutomationId, Mode=OneWay}\""),
                "the raw automation id must not double as an accessible name");
            Assert.That(model, Does.Contain("public string AccessibleName"));
            Assert.That(model, Does.Contain("LocalizationService.Get(\"Home.Empty.LibraryAction\")"),
                "the add tile borrows the localized open-or-create copy as its name");
            Assert.That(model, Does.Contain("OnPropertyChanged(nameof(AccessibleName))"),
                "language/theme sweeps re-raise the name through RefreshDisplay");
            Assert.That(home, Does.Contain("public sealed partial class HomePage"),
                "the HomePage source must really load before absence of the old re-stamp machinery is meaningful");
            Assert.That(home, Does.Not.Contain("RefreshRealizedTileAutomationNames"),
                "the imperative re-stamp machinery is gone — declarative binding only");
            // File/folder activation buttons keep meaningful names; the
            // non-interactive card borders deliberately stay nameless so UIA
            // does not announce the same tile twice.
            Assert.That(CountOccurrences(xaml,
                "AutomationProperties.Name=\"{x:Bind FileName, Mode=OneWay}\""),
                Is.EqualTo(2), "exactly the two activation buttons read the tile name");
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

    [Test]
    public void HomeInteractionPolishKeepsHonestDropSelectionAndEscapeSemantics()
    {
        // 2026-12-16 audit polish pass semantics.
        string home = ReadWinUi("Pages", "HomePage.xaml.cs");
        string xaml = ReadWinUi("Pages", "HomePage.xaml");

        int pageDropStart = home.IndexOf("private async void HomePage_Drop", StringComparison.Ordinal);
        int dragLeaveStart = home.IndexOf("private void FolderTile_DragLeave", StringComparison.Ordinal);
        int keyDownStart = home.IndexOf("private void HomePage_KeyDown", StringComparison.Ordinal);
        int fileMenuStart = home.IndexOf("private void ShowFileContextMenu", StringComparison.Ordinal);
        Assert.That(pageDropStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(dragLeaveStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(keyDownStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(fileMenuStart, Is.GreaterThanOrEqualTo(0));
        string pageDrop = SliceMethodBody(home, pageDropStart);
        string dragLeave = SliceMethodBody(home, dragLeaveStart);
        string keyDown = SliceMethodBody(home, keyDownStart);
        string fileMenu = SliceMethodBody(home, fileMenuStart);

        Assert.Multiple(() =>
        {
            // 1. Self-drop onto empty space in the tile's own folder/root is
            // a no-op — no re-promote, no misleading moved toast.
            int membershipCheck = pageDrop.IndexOf("targetMembers.Contains(filePath)", StringComparison.Ordinal);
            int skipContinue = pageDrop.IndexOf("continue;", membershipCheck, StringComparison.Ordinal);
            int moveCall = pageDrop.IndexOf("RecentFilesService.MoveToFolder(filePath, _currentFolderId)", StringComparison.Ordinal);
            Assert.That(membershipCheck, Is.GreaterThanOrEqualTo(0),
                "the page drop must resolve target membership and skip self-drops");
            Assert.That(skipContinue, Is.GreaterThan(membershipCheck),
                "a member tile must be skipped …");
            Assert.That(moveCall, Is.GreaterThan(skipContinue),
                "… before any MoveToFolder call runs");
            Assert.That(pageDrop, Does.Not.Contain("libraryPaths.Length > 0 && IsInsideFolder"),
                "the old root-import conflation (internal drags fell into the import branch) is gone");

            // 2. DragLeave re-derives the armed move-target highlight instead
            // of clearing it for any passing unrelated drag.
            Assert.That(dragLeave, Does.Contain("tile.IsDropTarget = IsChoosingMoveTarget"),
                "drag-leave must re-derive the armed highlight, not erase it");
            Assert.That(dragLeave, Does.Not.Contain("tile.IsDropTarget = false"),
                "an unconditional clear is exactly the audited bug");

            // 3. The armed NavigateUp pill carries an honest accessible name
            // instead of the plain Back label.
            Assert.That(xaml, Does.Contain(
                "AutomationProperties.Name=\"{x:Bind NavigateUpAutomationName, Mode=OneWay}\""));
            Assert.That(home, Does.Contain("public string NavigateUpAutomationName"));
            Assert.That(home, Does.Contain("LocalizationService.Get(\"Home.Context.MoveToLibrary\")"),
                "library-root parents get the exact existing move-to-root language");
            Assert.That(home, Does.Contain("LocalizationService.Get(\"Home.Selection.Move\")"),
                "nested parents fall back to the existing generic move language");

            // 4. The Select context item is suppressed on already-selected
            // tiles rather than mislabeling a deselect click.
            int selectGuard = fileMenu.IndexOf("if (!tile.IsSelected)", StringComparison.Ordinal);
            int selectItem = fileMenu.IndexOf("Home.Context.Select", StringComparison.Ordinal);
            Assert.That(selectGuard, Is.GreaterThanOrEqualTo(0),
                "the select item must be conditional on the tile not being selected");
            Assert.That(selectItem, Is.GreaterThan(selectGuard),
                "the guard wraps the select item creation");

            // 5. Escape peels armed-move-then-selection one layer at a time,
            // bubble-phase only, and never inside text input.
            Assert.That(xaml, Does.Contain("KeyDown=\"HomePage_KeyDown\""));
            Assert.That(keyDown, Does.Contain("Windows.System.VirtualKey.Escape"));
            Assert.That(keyDown, Does.Contain("is TextBox"),
                "text input focus must be skipped so Escape stays with the field");
            int disarm = keyDown.IndexOf("IsChoosingMoveTarget = false", StringComparison.Ordinal);
            int exitSelection = keyDown.IndexOf("SetSelectionMode(false)", StringComparison.Ordinal);
            Assert.That(disarm, Is.GreaterThanOrEqualTo(0), "armed move-target disarms first");
            Assert.That(exitSelection, Is.GreaterThan(disarm),
                "plain selection-mode exit is the second peel layer");

            // 6. Fire-and-forget refreshes/moves observe faults through the
            // established OnlyOnFaulted logging pattern.
            Assert.That(CountOccurrences(home, "TaskContinuationOptions.OnlyOnFaulted"),
                Is.GreaterThanOrEqualTo(3),
                "folder-click + context-open + both armed move call sites observe faults");
        });
    }

    [Test]
    public void HomeMixedDropsReportSkippedFilesAndMembershipCanonicalizesBothSides()
    {
        // 2026-12-18 round-2 Home residuals: a mixed drop (some files import,
        // some can never import) must not let the skipped unsupported files
        // vanish silently behind the success toast, and the folder-membership
        // probe must canonicalize BOTH sides of the comparison or a
        // differently-spelled same-file path misses the set and re-stamps a
        // no-op "move".
        string home = ReadWinUi("Pages", "HomePage.xaml.cs");
        string helper = ReadWinUi("HomePageDragDropHelper.cs");

        int folderStart = home.IndexOf("private async void FolderTile_Drop", StringComparison.Ordinal);
        int folderEnd = home.IndexOf("private void UpdateFolderDropState", folderStart, StringComparison.Ordinal);
        Assert.That(folderStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(folderEnd, Is.GreaterThan(folderStart));
        string folderDrop = home.Substring(folderStart, folderEnd - folderStart);

        int pageStart = home.IndexOf("private async void HomePage_Drop", StringComparison.Ordinal);
        int pageEnd = home.IndexOf("private HomeTile GetFolderTileFromSource", pageStart, StringComparison.Ordinal);
        Assert.That(pageStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(pageEnd, Is.GreaterThan(pageStart));
        string pageDrop = home.Substring(pageStart, pageEnd - pageStart);

        int canonicalizeStart = helper.IndexOf("internal static string CanonicalizePath(string path)", StringComparison.Ordinal);
        Assert.That(canonicalizeStart, Is.GreaterThanOrEqualTo(0));
        int normalizePathsStart = helper.IndexOf("private static string[] NormalizePaths(", StringComparison.Ordinal);
        Assert.That(normalizePathsStart, Is.GreaterThan(canonicalizeStart));
        string canonicalize = helper.Substring(canonicalizeStart, normalizePathsStart - canonicalizeStart);
        string normalizePaths = helper.Substring(normalizePathsStart,
            Math.Min(600, helper.Length - normalizePathsStart));

        Assert.Multiple(() =>
        {
            // Both drop handlers read the full payload (paths plus the
            // unsupported count) and feed the mixed/all-unsupported shapes
            // to the same localized unsupported-type feedback.
            foreach (var (body, name, payloadVariable) in new[]
            {
                (folderDrop, "FolderTile_Drop", "importPayload"),
                (pageDrop, "HomePage_Drop", "pdfPayload")
            })
            {
                Assert.That(body, Does.Contain("GetDroppedImportablePayloadAsync(e.DataView)"),
                    $"{name} must enumerate the full payload so skipped files are countable");
                Assert.That(body, Does.Contain($"{payloadVariable}.UnsupportedItemCount > 0"),
                    $"{name} must feed the mixed-drop skipped count into the feedback decision");
                Assert.That(body, Does.Contain($"{payloadVariable}.ImportablePaths"),
                    $"{name} must keep importing the payload's importable paths");
                Assert.That(body, Does.Contain("showUnsupportedTypeFeedback = true;"),
                    $"{name} must surface the unsupported-payload feedback state");
                Assert.That(body, Does.Contain("Home.ErrorUnsupportedType"),
                    $"{name} must report skipped files through the existing localized feedback");
                Assert.That(body, Does.Contain("hadStorageItems"),
                    $"{name} must retain the all-unsupported empty-import shape beside the mixed count");

                // Both compare sides canonicalize: payload paths inside the
                // helper's NormalizePaths, stored member paths at the probe.
                Assert.That(body, Does.Contain(".Select(entry => HomePageDragDropHelper.CanonicalizePath(entry.Path))"),
                    $"{name} must canonicalize the stored member paths before building the membership set");
                Assert.That(body, Does.Contain("targetMembers.Contains(filePath)"),
                    $"{name} must keep the self-drop membership probe the canonicalization protects");
            }

            // The helper carries the payload side: CanonicalizePath is a
            // best-effort lexical canonicalization (never a throwing refusal)
            // and NormalizePaths runs every payload path through it.
            Assert.That(helper, Does.Contain("GetDroppedImportablePayloadAsync"),
                "the payload reader must exist so the skipped count is available to drops");
            Assert.That(canonicalize, Does.Contain("Path.GetFullPath"),
                "canonicalization must use the same lexical full-path form the library store applies");
            Assert.That(canonicalize, Does.Contain("catch"),
                "canonicalization must fall back rather than throw on non-path spellings");
            Assert.That(normalizePaths, Does.Contain(".Select(CanonicalizePath)"),
                "payload paths must be canonicalized inside NormalizePaths — the other compare side");
        });
    }

    [Test]
    public void DocumentReloadRetiresInteractionStateBeforeReplacingPages()
    {
        string editor = ReadWinUi("Pages", "EditorPage.xaml.cs");
        int helperStart = editor.IndexOf("private void PrepareInteractionStateForDocumentLoad()", StringComparison.Ordinal);
        int detachStart = editor.IndexOf("private void DetachPdfPageControlEvents", StringComparison.Ordinal);
        int loadStart = editor.IndexOf("private async Task LoadPdfAsync(string filePath)", StringComparison.Ordinal);
        Assert.That(helperStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(detachStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(loadStart, Is.GreaterThanOrEqualTo(0));
        string helper = SliceMethodBody(editor, helperStart);
        string detach = SliceMethodBody(editor, detachStart);
        string load = SliceMethodBody(editor, loadStart);

        Assert.Multiple(() =>
        {
            Assert.That(helper, Does.Contain("CloseTransientUi(\"load\")"));
            Assert.That(helper, Does.Contain("ClearPdfTextSelection();"));
            Assert.That(helper, Does.Contain("RetireTextEditSessionForDocumentLoad();"),
                "a dead text-edit session must not wait for a late LostFocus on a detached page");
            Assert.That(helper, Does.Contain("CancelTextBoxDrag(restoreBounds: true);"));
            Assert.That(helper, Does.Contain("CancelTextResize(restoreBounds: true);"));
            Assert.That(helper, Does.Contain("DetachPdfPageControlEvents(page);"));
            Assert.That(helper, Does.Contain("page.ReleaseResources();"),
                "outgoing page controls must stop their gestures/timers before leaving the list");
            Assert.That(helper, Does.Contain("_activeSelectionPage = null;"));
            Assert.That(helper, Does.Contain("_lastClickedPage = null;"));
            int release = helper.IndexOf("page.ReleaseResources();", StringComparison.Ordinal);
            int penHostClear = helper.IndexOf("page.Ink.PenManipulationHost = null;", StringComparison.Ordinal);
            Assert.That(penHostClear, Is.GreaterThan(release),
                "the pen manipulation host must remain available while cancellation restores its captured mode");

            Assert.That(detach, Does.Contain("pageControl.StrokeCollected -= PageControl_StrokeCollected;"));
            Assert.That(detach, Does.Contain("pageControl.SelectionChanged -= PageControl_SelectionChanged;"));
            Assert.That(detach, Does.Contain("pageControl.PdfTextSelectionPointerPressed -= PageControl_PdfTextSelectionPointerPressed;"));
            Assert.That(detach, Does.Contain("pageControl.GetRulerGeometryInPageCoords = null;"));

            int interactionTeardown = load.IndexOf("PrepareInteractionStateForDocumentLoad();", StringComparison.Ordinal);
            int childrenClear = load.IndexOf("PagesContainer.Children.Clear();", StringComparison.Ordinal);
            int controlsClear = load.IndexOf("_pageControls.Clear();", StringComparison.Ordinal);
            int undoClear = load.IndexOf("ClearUndoRedoHistory();", StringComparison.Ordinal);
            Assert.That(interactionTeardown, Is.GreaterThanOrEqualTo(0));
            Assert.That(childrenClear, Is.GreaterThan(interactionTeardown),
                "interaction teardown must happen before the visual tree is replaced");
            Assert.That(controlsClear, Is.GreaterThan(interactionTeardown),
                "outgoing controls must be released before the owning list is cleared");
            Assert.That(undoClear, Is.GreaterThan(controlsClear),
                "the undo ledger still clears after detached-page ownership is retired");
        });
    }

    [Test]
    public void UndoRedoChordsUseOneOwnershipAwarePreviewPath()
    {
        string editor = ReadWinUi("Pages", "EditorPage.xaml.cs");
        int previewStart = editor.IndexOf("private void EditorPage_PreviewKeyDown", StringComparison.Ordinal);
        Assert.That(previewStart, Is.GreaterThanOrEqualTo(0));
        string preview = SliceMethodBody(editor, previewStart);
        int historyStart = preview.IndexOf("// Central document-history chords", StringComparison.Ordinal);
        int saveStart = preview.IndexOf("// WPF Ctrl+S", historyStart, StringComparison.Ordinal);
        Assert.That(historyStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(saveStart, Is.GreaterThan(historyStart));
        string history = preview.Substring(historyStart, saveStart - historyStart);

        Assert.Multiple(() =>
        {
            Assert.That(editor, Does.Not.Contain("KeyboardAccelerators.Add"),
                "toolbar accelerators bypass focus/loading ownership and can double-fire in immersive mode");
            Assert.That(history, Does.Contain("ctrl && !alt && (e.Key == VirtualKey.Z || e.Key == VirtualKey.Y)"));
            Assert.That(history, Does.Contain("textInputFocused"),
                "a TextBox must keep native text undo/redo");
            Assert.That(history, Does.Contain("IsLoadingOverlayActive"),
                "loading must block document-history mutation");
            Assert.That(history, Does.Contain("bool redo = e.Key == VirtualKey.Y ? !shift : shift;"),
                "Ctrl+Z/Ctrl+Y/Ctrl+Shift+Z keep the WPF chord map");
            Assert.That(CountOccurrences(history, "PerformUndoAsync()"), Is.EqualTo(1));
            Assert.That(CountOccurrences(history, "PerformRedoAsync()"), Is.EqualTo(1));
            Assert.That(preview, Does.Not.Contain("case VirtualKey.Z"));
            Assert.That(preview, Does.Not.Contain("case VirtualKey.Y"));

            int textGuard = history.IndexOf("textInputFocused", StringComparison.Ordinal);
            int loadingGuard = history.IndexOf("IsLoadingOverlayActive", StringComparison.Ordinal);
            int invoke = history.IndexOf("PerformUndoAsync()", StringComparison.Ordinal);
            Assert.That(textGuard, Is.GreaterThanOrEqualTo(0));
            Assert.That(loadingGuard, Is.GreaterThan(textGuard),
                "focus ownership is evaluated before the loading block");
            Assert.That(invoke, Is.GreaterThan(loadingGuard),
                "no document undo/redo invocation may precede the ownership gates");
        });
    }

    [Test]
    public void SnapshotUndoRedoOwnsLedgerEntriesAcrossReloadClears()
    {
        string editor = ReadWinUi("Pages", "EditorPage.xaml.cs");
        int undoStart = editor.IndexOf("private async Task PerformUndoAsync", StringComparison.Ordinal);
        int redoStart = editor.IndexOf("private async Task PerformRedoAsync", StringComparison.Ordinal);
        Assert.That(undoStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(redoStart, Is.GreaterThanOrEqualTo(0));
        string undo = SliceMethodBody(editor, undoStart);
        string redo = SliceMethodBody(editor, redoStart);

        Assert.Multiple(() =>
        {
            int undoPrePop = undo.IndexOf("_undoStack.Pop();", StringComparison.Ordinal);
            int undoInvoke = undo.IndexOf("await action.UndoAsync();", StringComparison.Ordinal);
            Assert.That(undoPrePop, Is.GreaterThanOrEqualTo(0));
            Assert.That(undoInvoke, Is.GreaterThan(undoPrePop),
                "a snapshot action must be owned locally before its apply can reload and clear the ledger");
            Assert.That(undo, Does.Contain("snapshotActionRemovedBeforeReload = true;"));
            Assert.That(undo, Does.Contain("ReferenceEquals(_undoStack.Peek(), action)"),
                "non-snapshot undo transfer must not pop a repopulated or cleared ledger blindly");
            Assert.That(undo, Does.Contain("_redoStack.Push(action);"),
                "a successful structural undo remains redoable");
            int undoCatch = undo.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
            int undoCatchRestore = undo.IndexOf("RestorePoppedSnapshotAction();", undoCatch, StringComparison.Ordinal);
            int undoToast = undo.IndexOf("Editor.UndoFailed", undoCatch, StringComparison.Ordinal);
            Assert.That(undoCatch, Is.GreaterThanOrEqualTo(0));
            Assert.That(undoCatchRestore, Is.GreaterThan(undoCatch),
                "a pre-reload refusal/fault must restore the snapshot action instead of dropping it");
            Assert.That(undoToast, Is.GreaterThan(undoCatchRestore));

            int redoPrePop = redo.IndexOf("_redoStack.Pop();", StringComparison.Ordinal);
            int redoInvoke = redo.IndexOf("await action.RedoAsync();", StringComparison.Ordinal);
            Assert.That(redoPrePop, Is.GreaterThanOrEqualTo(0));
            Assert.That(redoInvoke, Is.GreaterThan(redoPrePop),
                "a snapshot redo must be owned locally before its apply can reload and clear the ledger");
            Assert.That(redo, Does.Contain("snapshotActionRemovedBeforeReload = true;"));
            Assert.That(redo, Does.Contain("ReferenceEquals(_redoStack.Peek(), action)"),
                "non-snapshot redo transfer must not pop a repopulated or cleared ledger blindly");
            Assert.That(redo, Does.Contain("_undoStack.Push(action);"),
                "a successful structural redo remains undoable");
            int redoCatch = redo.IndexOf("catch (Exception ex)", StringComparison.Ordinal);
            int redoCatchRestore = redo.IndexOf("RestorePoppedSnapshotAction();", redoCatch, StringComparison.Ordinal);
            int redoToast = redo.IndexOf("Editor.RedoFailed", redoCatch, StringComparison.Ordinal);
            Assert.That(redoCatch, Is.GreaterThanOrEqualTo(0));
            Assert.That(redoCatchRestore, Is.GreaterThan(redoCatch),
                "a pre-reload refusal/fault must restore the snapshot action instead of dropping it");
            Assert.That(redoToast, Is.GreaterThan(redoCatchRestore));
        });
    }

    [Test]
    public void LoadingOverlayGateBlocksPersistentAndSelectionChords()
    {
        string editor = ReadWinUi("Pages", "EditorPage.xaml.cs");
        int previewStart = editor.IndexOf("private void EditorPage_PreviewKeyDown", StringComparison.Ordinal);
        Assert.That(previewStart, Is.GreaterThanOrEqualTo(0));
        string preview = SliceMethodBody(editor, previewStart);
        int overlayGate = preview.IndexOf("if (IsLoadingOverlayActive)", StringComparison.Ordinal);
        int overlayEnd = overlayGate < 0 ? -1 : preview.IndexOf("// WPF guards each branch", overlayGate, StringComparison.Ordinal);
        string overlay = overlayGate >= 0 && overlayEnd > overlayGate
            ? preview.Substring(overlayGate, overlayEnd - overlayGate)
            : string.Empty;

        Assert.Multiple(() =>
        {
            int chordSwitch = preview.IndexOf("if (ctrl && !alt && !textInputFocused)", StringComparison.Ordinal);
            int gatedPair = overlay.IndexOf("e.Key == VirtualKey.M || e.Key == VirtualKey.A", StringComparison.Ordinal);
            int gatedPairInPreview = overlayGate >= 0 && gatedPair >= 0 ? overlayGate + gatedPair : -1;
            Assert.That(preview, Is.Not.Empty,
                "the loading-overlay assertions must run against the real PreviewKeyDown slice");
            Assert.That(overlay, Is.Not.Empty,
                "the loading-overlay gate must be sliceable so its key list cannot silently truncate away");
            Assert.That(overlayGate, Is.GreaterThanOrEqualTo(0));
            Assert.That(gatedPair, Is.GreaterThanOrEqualTo(0),
                "Ctrl+M writes a persistent bookmark and Ctrl+A mutates selection; both belong inside the overlay gate");
            Assert.That(chordSwitch, Is.GreaterThan(gatedPairInPreview),
                "the general Ctrl shortcut switch must be unreachable while the loading overlay is active");

            Assert.That(overlay, Does.Contain("bool ctrlLoading"),
                "the gate must evaluate Ctrl explicitly rather than relying on downstream side effects");
            Assert.That(overlay, Does.Contain("bool altLoading"),
                "the gate must evaluate Alt explicitly so AltGr text input is not swallowed mid-load");
            Assert.That(overlay, Does.Match(
                @"ctrlLoading\s*&&\s*!altLoading\s*&&\s*\(e\.Key\s*==\s*VirtualKey\.S[\s\S]*?VirtualKey\.P[\s\S]*?VirtualKey\.V[\s\S]*?VirtualKey\.F[\s\S]*?VirtualKey\.M[\s\S]*?VirtualKey\.A"),
                "the original save/print/paste/search/bookmark/select-all chord set must stay behind a !alt gate");
            Assert.That(overlay, Does.Match(
                @"!textEditingOwnsKey\s*&&\s*ctrlLoading\s*&&\s*!altLoading[\s\S]*?VirtualKey\.X[\s\S]*?VirtualKey\.C[\s\S]*?VirtualKey\.D"),
                "Ctrl+X/Ctrl+C/Ctrl+D selection mutations/copies must join the same !alt loading gate");

            foreach (string keyToken in new[]
            {
                "VirtualKey.F11",
                "VirtualKey.S",
                "VirtualKey.P",
                "VirtualKey.V",
                "VirtualKey.F",
                "VirtualKey.M",
                "VirtualKey.A",
                "VirtualKey.X",
                "VirtualKey.C",
                "VirtualKey.D",
                "VirtualKey.Add",
                "VirtualKey.Subtract",
                "(VirtualKey)0xBB",
                "(VirtualKey)0xBD",
                "VirtualKey.Number0",
                "VirtualKey.NumberPad0",
                "VirtualKey.Delete",
                "VirtualKey.Back",
                "VirtualKey.PageUp",
                "VirtualKey.PageDown",
                "VirtualKey.Home",
                "VirtualKey.End"
            })
            {
                Assert.That(overlay, Does.Contain(keyToken),
                    $"{keyToken} must stay inside the loading-overlay gate region");
            }

            Assert.That(overlay, Does.Contain("e.Key == VirtualKey.Add || e.Key == VirtualKey.Subtract"),
                "both numpad zoom chords must be gated while pages are rebuilding");
            Assert.That(overlay, Does.Contain("e.Key == (VirtualKey)0xBB || e.Key == (VirtualKey)0xBD"),
                "both main-keyboard zoom chords must be gated while pages are rebuilding");
            Assert.That(overlay, Does.Contain("e.Key == VirtualKey.Number0 || e.Key == VirtualKey.NumberPad0"),
                "both zoom-reset chords must be gated while pages are rebuilding");
            Assert.That(overlay, Does.Contain("e.Key == VirtualKey.Delete || e.Key == VirtualKey.Back"),
                "selection/text-box deletion must be gated while pages are rebuilding");
            Assert.That(overlay, Does.Contain("e.Key == VirtualKey.PageUp || e.Key == VirtualKey.PageDown"),
                "page-step navigation must be gated while page offsets are rebuilding");
            Assert.That(overlay, Does.Contain("e.Key == VirtualKey.Home || e.Key == VirtualKey.End"),
                "document-end navigation must be gated while page offsets are rebuilding");
            Assert.That(overlay, Does.Contain("e.Handled = true;"),
                "a gated chord must be owned rather than leaking into the half-built page tree");
            Assert.That(overlay, Does.Contain("return;"),
                "a gated chord must terminate PreviewKeyDown instead of falling through to downstream branches");

            Assert.That(preview, Does.Contain("if (ctrl && !alt && e.Key == VirtualKey.S)"),
                "Ctrl+S must keep the explicit Alt/AltGr disqualification even though it runs ahead of text-focus ownership");
            Assert.That(preview, Does.Contain("if (ctrl && !alt && e.Key == VirtualKey.P)"),
                "Ctrl+P must keep the explicit Alt/AltGr disqualification even though it runs ahead of text-focus ownership");
        });
    }

    [Test]
    public void EditorDropClaimsOwnedPayloadsSynchronouslyWithoutSwallowingDocumentDrops()
    {
        string editor = ReadWinUi("Pages", "EditorPage.xaml.cs");
        int dropStart = editor.IndexOf("private async void EditorPage_Drop", StringComparison.Ordinal);
        Assert.That(dropStart, Is.GreaterThanOrEqualTo(0));
        string drop = SliceMethodBody(editor, dropStart);

        Assert.Multiple(() =>
        {
            Assert.That(editor, Does.Contain("EditorRootGrid.DragEnter += EditorPage_DragEnter;"),
                "the async WinRT storage probe must start before Drop so ownership is knowable synchronously");
            Assert.That(editor, Does.Contain("EditorRootGrid.DragLeave += EditorPage_DragLeave;"));
            Assert.That(drop, Does.Contain("WordDocumentImport.IsImportablePath"),
                "PDF/Word payloads still need the window import fallback");
            Assert.That(drop, Does.Contain("needsWindowDocumentImport"),
                "mixed image+document payloads must not be swallowed by the editor");
            Assert.That(drop, Does.Contain("ResetDropStorageProbe();"),
                "probe state must not leak into the next drag");

            int handled = drop.IndexOf("e.Handled = true;", StringComparison.Ordinal);
            int deferral = drop.IndexOf("e.GetDeferral()", StringComparison.Ordinal);
            int firstAwait = drop.IndexOf("await e.DataView.GetStorageItemsAsync()", StringComparison.Ordinal);
            Assert.That(handled, Is.GreaterThanOrEqualTo(0));
            Assert.That(deferral, Is.GreaterThanOrEqualTo(0));
            Assert.That(firstAwait, Is.GreaterThanOrEqualTo(0));
            Assert.That(handled, Is.LessThan(firstAwait),
                "routed drag events finish bubbling before the first await; post-await Handled is dead");
            Assert.That(deferral, Is.LessThan(firstAwait),
                "the deferral keeps the WinRT data package alive across async insertion");
            Assert.That(CountOccurrences(drop, "e.Handled = true;"), Is.EqualTo(1),
                "ownership must have exactly one synchronous decision point");
        });
    }

    [Test]
    public void MouseAnnotationGesturesBelongToThePrimaryButtonOnly()
    {
        string ink = ReadWinUi("Controls", "InkSurface.cs");
        string pageControl = ReadWinUi("Controls", "PdfPageControl.xaml.cs");

        int textOverlayStart = pageControl.IndexOf("private void TextOverlayCanvas_PointerPressed", StringComparison.Ordinal);
        int pageGridStart = pageControl.IndexOf("private void PageGrid_PointerPressed", StringComparison.Ordinal);
        Assert.That(textOverlayStart, Is.GreaterThanOrEqualTo(0));
        Assert.That(pageGridStart, Is.GreaterThanOrEqualTo(0));
        string textOverlay = SliceMethodBody(pageControl, textOverlayStart);
        string pageGrid = SliceMethodBody(pageControl, pageGridStart);

        Assert.Multiple(() =>
        {
            Assert.That(ink, Does.Contain("if (isMouse && !props.IsLeftButtonPressed)"),
                "right/middle mouse presses must not begin or capture ink gestures");

            int textMouseGate = textOverlay.IndexOf("e.Pointer.PointerDeviceType == PointerDeviceType.Mouse", StringComparison.Ordinal);
            int textLeftGate = textOverlay.IndexOf("!e.GetCurrentPoint(TextOverlayCanvas).Properties.IsLeftButtonPressed", StringComparison.Ordinal);
            int textForward = textOverlay.IndexOf("TextOverlayPointerPressed?.Invoke", StringComparison.Ordinal);
            Assert.That(textMouseGate, Is.GreaterThanOrEqualTo(0));
            Assert.That(textLeftGate, Is.GreaterThan(textMouseGate));
            Assert.That(textForward, Is.GreaterThan(textLeftGate),
                "text-box placement must be filtered before it reaches the editor handler");

            int pageMouseGate = pageGrid.IndexOf("e.Pointer.PointerDeviceType == PointerDeviceType.Mouse", StringComparison.Ordinal);
            int pageLeftGate = pageGrid.IndexOf("!e.GetCurrentPoint(PageGrid).Properties.IsLeftButtonPressed", StringComparison.Ordinal);
            int pageForward = pageGrid.IndexOf("BackgroundPointerPressed?.Invoke", StringComparison.Ordinal);
            Assert.That(pageMouseGate, Is.GreaterThanOrEqualTo(0));
            Assert.That(pageLeftGate, Is.GreaterThan(pageMouseGate));
            Assert.That(pageForward, Is.GreaterThan(pageLeftGate),
                "sticky-note placement and paste anchoring must ignore non-primary mouse presses");
        });
    }

    private static int IndexOfMatch(string source, string pattern)
    {
        Match match = Regex.Match(source, pattern);
        return match.Success ? match.Index : -1;
    }

    private static string SliceJavaScriptFunction(string source, string functionName)
    {
        int start = source.IndexOf($"function {functionName}(", StringComparison.Ordinal);
        if (start < 0)
            return string.Empty;

        // Default parameters such as `options = {}` contain braces before the
        // real body. Find the body brace only after the parameter list closes.
        int parentheses = 0;
        int open = -1;
        for (int index = start; index < source.Length; index++)
        {
            if (source[index] == '(')
                parentheses++;
            else if (source[index] == ')')
                parentheses--;
            else if (source[index] == '{' && parentheses == 0)
            {
                open = index;
                break;
            }
        }

        return open < 0 ? string.Empty : SliceJavaScriptBlockFromOpen(source, start, open);
    }

    private static string SliceJavaScriptBlock(string source, int start)
    {
        if (start < 0)
            return string.Empty;
        int open = source.IndexOf('{', start);
        return open < 0 ? string.Empty : SliceJavaScriptBlockFromOpen(source, start, open);
    }

    private static string SliceJavaScriptBlockFromOpen(string source, int start, int open)
    {
        // The static prototype uses balanced braces in these small functions;
        // this is deliberately a source-contract slicer, not a JavaScript parser.
        int depth = 0;
        for (int index = open; index < source.Length; index++)
        {
            if (source[index] == '{')
                depth++;
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                    return source.Substring(start, index - start + 1);
            }
        }

        // Fail closed: an unbalanced/missing block must make every assertion
        // against the slice fail instead of silently widening the contract to
        // whatever trailing source happens to contain.
        return string.Empty;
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

    private static string ReadWinUi(params string[] segments)
    {
        return File.ReadAllText(Path.Combine(
            new[] { Path.Combine(ProjectRoot(), "OpenNotes.WinUI") }.Concat(segments).ToArray()));
    }

    private static string ProjectRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null
            && !File.Exists(Path.Combine(directory.FullName, "OpenNotes.WinUI", "OpenNotes.WinUI.csproj")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new DirectoryNotFoundException(
                "Could not locate the solution root containing OpenNotes.WinUI.");
    }
}
