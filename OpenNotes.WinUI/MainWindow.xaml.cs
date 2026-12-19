using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Caelum.Controls;
using Caelum.Models;
using Caelum.Pages;
using Caelum.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Caelum
{
    /// <summary>
    /// V6 WinUI main window. Ports the chrome + tab model slice of the WPF
    /// <c>MainWindow.xaml.cs</c> plus the Task 5 toolbar slice: title-bar
    /// SearchBox/SelectButton/SortButton/MoreButton wired to the active
    /// <see cref="HomePage"/>, <see cref="ShowToast"/> overlay toasts,
    /// <see cref="NavigateActiveTabToFile"/> → EditorPage navigation,
    /// check-for-updates and the about dialog. Editor save/close workflows
    /// land in later tasks.
    /// </summary>
    public sealed partial class MainWindow : Window
    {
        private readonly ObservableCollection<AppTab> _tabs = new ObservableCollection<AppTab>();
        private AppTab _activeTab;
        private bool _syncingTabSelection;
        /// <summary>Focus captured inside a closing tab must be re-homed once the replacement activation is allowed to land.</summary>
        private bool _tabFocusRestorePending;
        private int _tabFocusRestoreVersion;
        private WeakReference<DependencyObject> _tabFocusRestoreSource;

        // Browser-like closed-tab history is metadata-only and per window:
        // never retain the released AppTab, Frame, or EditorPage. The stack
        // top is the final list entry so the oldest entry can be evicted at
        // index zero when the bound is reached.
        private const int ClosedTabHistoryCapacity = 25;
        private readonly List<ClosedTabSnapshot> _closedTabStack = new List<ClosedTabSnapshot>();

        /// <summary>
        /// Metadata needed to rebuild a closed tab. A null FilePath means
        /// Home; TabStripIndex is the strip position captured before removal.
        /// </summary>
        private sealed record ClosedTabSnapshot(
            string FilePath,
            string Title,
            string Icon,
            int TabStripIndex);

        private readonly UpdateCheckService _updateCheckService = new UpdateCheckService();
        private bool _isUpdateCheckInProgress;
        private Version _lastNotifiedUpdate;
        private readonly DispatcherTimer _updateTimer = new();
        private CancellationTokenSource _updateCheckCts;
        private CancellationTokenSource _toastCts;
        /// <summary>Retained toast fade/rise storyboard — stopped before a re-show so its HoldEnd values cannot freeze a recycled toast.</summary>
        private Storyboard _toastStoryboard;
        /// <summary>
        /// Per-visual retained storyboards. Containers are recycled, so each
        /// hover/press retrigger must stop the previous animation before a new
        /// HoldEnd can freeze stale opacity/scale values onto the pill.
        /// ConditionalWeakTable keeps dead recycled containers collectible.
        /// </summary>
        private readonly ConditionalWeakTable<DependencyObject, Storyboard> _chromeOpacityStoryboards = new();
        private readonly ConditionalWeakTable<DependencyObject, Storyboard> _pillScaleStoryboards = new();

        // ── T9 close/dirty workflow markers (WPF MainWindow parity) ──────
        // A tab/window close is a save-then-release workflow. Window-close
        // and navigation workflows still refuse every activation/navigation
        // transition; a tab-close workflow refuses activation only for THAT
        // tab, so closing one pill cannot orphan activation/selection of the
        // unrelated live tabs around it.
        private bool _windowCloseWorkflowActive;
        private bool _allowWindowClose;
        private bool _navigationWorkflowActive;
        private readonly HashSet<AppTab> _tabCloseWorkflows = new HashSet<AppTab>();
        private CancellationTokenSource _windowCloseCts;
        private static readonly TimeSpan CloseWorkflowTimeout = TimeSpan.FromSeconds(30);

        /// <summary>
        /// The live window (single-window shell) — the WinUI stand-in for
        /// <c>Window.GetWindow(this)</c>/<c>Application.Current.MainWindow</c>
        /// that pages and services anchor pickers/dialogs/toasts to.
        /// </summary>
        internal static new MainWindow Current { get; private set; }

        private AppWindow _appWindow;
        private OverlappedPresenter _presenter;
        private double _appliedScale = 1.0;
        // True while a system backdrop (Mica/acrylic) is installed — the
        // chrome band then resolves the translucent ThemeChromeBrush;
        // otherwise it must stay opaque ThemeToolbarBrush.
        // One-time snapshot taken at startup: if the compositor ever drops
        // the backdrop mid-session the band keeps its (still legible, just
        // less Mica-showing) tint — accepted limitation.
        private bool _systemBackdropInstalled;

        // DIP intents — converted to physical px by the rasterization scale.
        private const int StartupWidthDips = 1280;
        private const int StartupHeightDips = 720;
        private const int MinWidthDips = 560;
        private const int MinHeightDips = 360;

        public MainWindow()
        {
            this.InitializeComponent();
            Current = this;

            // Assign the transition collection before the first tab is
            // materialized so reduced motion never gets even one animated
            // add/reorder. ItemContainerTransitions is a documented settable
            // property; replacing the collection object is the safe detach
            // mechanism (mutating live transition children is not needed).
            ApplyTabStripTransitions(TabStrip);

            InitializeAppWindow();
            // Subscribe BEFORE the first Apply so the chrome band + tab
            // chrome resolve the persisted palette (a Dark startup would
            // otherwise paint the default-Light chrome tint until the next
            // theme change).
            WinUiThemeService.ThemeApplied += WinUiThemeService_ThemeApplied;
            ApplyStartupSettings();
            ApplyLocalization();

            WinUiThemeService.RegisterWindow(this);
            LocalizationService.LanguageChanged += LocalizationService_LanguageChanged;
            this.Closed += MainWindow_Closed;
            // WPF MainWindow_Deactivated parity: sweep transient UI + cancel
            // in-flight gestures when the window loses activation (Alt-Tab,
            // minimize) so an OpenNotes flyout/armed drag can't outlive focus.
            this.Activated += MainWindow_Activated;
            // Subscribe only after the Closed hook exists: static focus events
            // hold instance handlers until explicitly removed, and
            // MainWindow_Closed unsubscribes this exact handler. Construction
            // cannot receive user focus before this point, so nothing is missed.
            FocusManager.GettingFocus += FocusManager_GettingFocus;

            // The normal application window starts with Home (WPF parity).
            AddNewHomeTab(activate: true);
            MaybeRunTabSmoke();
        }

        // ── Window chrome (AppWindow / OverlappedPresenter) ─────────────────

        private void InitializeAppWindow()
        {
            IntPtr hWnd = WindowNative.GetWindowHandle(this);
            WindowId windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hWnd);
            _appWindow = AppWindow.GetFromWindowId(windowId);
            _presenter = _appWindow?.Presenter as OverlappedPresenter;
            ApplyCustomChrome(_presenter);

            // WPF: 1280x720, WindowStartupLocation=CenterScreen.
            // MoveAndResize AND PreferredMinimum* take PHYSICAL pixels under
            // PerMonitorV2 while the WPF sizes were DIPs. GetDpiForWindow
            // reads the monitor's real scale BEFORE the visual tree exists,
            // so the first paint lands at the right size — no
            // scale-1.0-then-rescale flicker. RootGrid_Loaded stays as the
            // safety net and only re-sizes if the real XamlRoot scale
            // differs (first-rasterization race).
            SizeAndCenter(GetWindowRasterizationScale(hWnd));
            RootGrid.Loaded += RootGrid_Loaded;

            if (_appWindow != null)
            {
                _appWindow.Changed += AppWindow_Changed;
                // WPF OnClosing parity — the first close attempt is always
                // cancelled; CompleteWindowCloseAsync saves+releases every
                // editor and reissues Close() once the protocol settles.
                _appWindow.Closing += AppWindow_Closing;
            }

            // Full client area; the XAML grid below draws the chrome band
            // and AppTitleBar becomes the real caption/drag rect.
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);

            // Fluent depth (T12-A): the system backdrop paints the window
            // canvas behind transparent pixels. Only the chrome band stays
            // (semi-)transparent so Mica/acrylic reads through there — the
            // opaque content area keeps the material off the workspace.
            TrySetSystemBackdrop();
            ApplyChromeSurface();
        }

        private void RootGrid_Loaded(object sender, RoutedEventArgs e)
        {
            RootGrid.Loaded -= RootGrid_Loaded;
            var xamlRoot = RootGrid.XamlRoot;
            if (xamlRoot == null)
                return;

            // Cross-monitor DPI moves fire XamlRoot.Changed: the platform
            // rescales the window itself but does NOT rescale
            // PreferredMinimum* — re-apply the minimum there. NEVER
            // re-size or re-center after first layout: the user's window
            // size stays theirs.
            xamlRoot.Changed += XamlRoot_Changed;
            _updateTimer.Interval = TimeSpan.FromSeconds(15);
            _updateTimer.Tick += async (_, _) =>
            {
                _updateTimer.Interval = UpdateCheckService.BackgroundCheckInterval;
                await CheckForUpdatesAsync(interactive: false);
            };
            _updateTimer.Start();

            // GetDpiForWindow normally made this a no-op; re-run only when
            // the real rasterization scale differs (first-paint race).
            if (Math.Abs(xamlRoot.RasterizationScale - _appliedScale) > 0.001)
                SizeAndCenter(xamlRoot.RasterizationScale);
        }

        private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            // Fires on size/visibility changes too — ApplyMinimumSize is
            // idempotent, so only the minimum floor is re-asserted here.
            ApplyMinimumSize(sender.RasterizationScale);
        }

        private void SizeAndCenter(double rasterizationScale)
        {
            if (_appWindow == null)
                return;
            ApplyMinimumSize(rasterizationScale);
            double scale = _appliedScale;

            var displayArea = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Nearest);
            if (displayArea == null)
                return;

            var workArea = displayArea.WorkArea;
            int width = (int)Math.Round(StartupWidthDips * scale);
            int height = (int)Math.Round(StartupHeightDips * scale);
            int x = workArea.X + Math.Max(0, (workArea.Width - width) / 2);
            int y = workArea.Y + Math.Max(0, (workArea.Height - height) / 2);
            _appWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }

        /// <summary>
        /// <see cref="OverlappedPresenter.PreferredMinimumWidth"/>/Height are
        /// PHYSICAL pixels — an unscaled 560x360 would only enforce a
        /// 280x180 DIP floor at 200% DPI. Re-applied on XamlRoot.Changed
        /// (cross-monitor DPI moves) and on presenter swaps; idempotent.
        /// </summary>
        private void ApplyMinimumSize(double rasterizationScale)
        {
            double scale = NormalizeScale(rasterizationScale);
            _appliedScale = scale;
            if (_presenter == null)
                return;

            int minWidth = (int)Math.Round(MinWidthDips * scale);
            int minHeight = (int)Math.Round(MinHeightDips * scale);
            if (_presenter.PreferredMinimumWidth != minWidth)
                _presenter.PreferredMinimumWidth = minWidth;
            if (_presenter.PreferredMinimumHeight != minHeight)
                _presenter.PreferredMinimumHeight = minHeight;
        }

        private static double NormalizeScale(double rasterizationScale)
            => rasterizationScale > 0 ? rasterizationScale : 1.0;

        /// <summary>
        /// True monitor scale before the visual tree exists —
        /// <c>GetDpiForWindow</c>/96 (Win10 1607+; our floor is 17763).
        /// A non-DPI-aware process gets 96 → scale 1.0, which is also
        /// correct for its virtualized coordinates.
        /// </summary>
        private static double GetWindowRasterizationScale(IntPtr hWnd)
        {
            if (hWnd == IntPtr.Zero)
                return 1.0;
            uint dpi = GetDpiForWindow(hWnd);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hWnd);

        /// <summary>
        /// NEVER-remove chrome rule: <c>ExtendsContentIntoTitleBar</c> alone
        /// only extends our content under the title bar — the system
        /// Min/Max/Close buttons still render topmost over the right edge and
        /// occlude the custom caption buttons (verified by UIA: both button
        /// sets coexisted at the same rects). Keeping the border but dropping
        /// the system title bar makes our XAML buttons the only caption UI.
        /// </summary>
        private static void ApplyCustomChrome(OverlappedPresenter presenter)
        {
            presenter?.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }

        /// <summary>
        /// Installs the system backdrop for the window canvas: Mica on
        /// Windows 11 22H2+ (<see cref="MicaBackdrop.IsSupported"/>), desktop
        /// acrylic as the graceful fallback, and no backdrop at all on
        /// older/compositor-failed hosts — the app then simply paints the
        /// opaque themed chrome band (<see cref="ApplyChromeSurface"/>), so
        /// the window stays fully functional with zero translucency.
        /// </summary>
        private void TrySetSystemBackdrop()
        {
            try
            {
                // Support probing lives on the controllers; the XAML
                // *Backdrop classes themselves are capability-neutral.
                if (Microsoft.UI.Composition.SystemBackdrops.MicaController.IsSupported())
                {
                    this.SystemBackdrop = new MicaBackdrop();
                }
                else if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
                {
                    this.SystemBackdrop = new DesktopAcrylicBackdrop();
                }
                else
                {
                    this.SystemBackdrop = null;
                }
                _systemBackdropInstalled = this.SystemBackdrop != null;
            }
            catch (Exception ex)
            {
                // A compositor failure must never take the window down —
                // fall back to plain opaque themed chrome.
                Debug.WriteLine($"[MainWindow] System backdrop unavailable: {ex}");
                this.SystemBackdrop = null;
                _systemBackdropInstalled = false;
            }
        }

        /// <summary>
        /// Resolves the chrome band surface. With a system backdrop the band
        /// uses the semi-transparent <c>ThemeChromeBrush</c> tint (the
        /// material shows through; the service itself flips that key opaque
        /// under high contrast/reduce-transparency). Without a backdrop the
        /// band must be opaque — translucent pixels would composite as
        /// black — so it falls back to <c>ThemeToolbarBrush</c>. Re-resolved
        /// on every <c>ThemeApplied</c> because the service replaces the
        /// brush objects in place.
        /// </summary>
        private void ApplyChromeSurface()
        {
            if (ChromeBand == null)
                return;
            ChromeBand.Background = ResolveThemeBrush(
                _systemBackdropInstalled ? "ThemeChromeBrush" : "ThemeToolbarBrush",
                "#FFFFFF");
        }

        private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
        {
            if (args.DidPresenterChange)
            {
                // A presenter swap drops the SetBorderAndTitleBar config —
                // re-apply or the system caption buttons come back over the
                // custom chrome.
                _presenter = sender.Presenter as OverlappedPresenter;
                ApplyCustomChrome(_presenter);
                // A presenter swap also resets PreferredMinimum* to defaults.
                ApplyMinimumSize(_appliedScale);
            }
            UpdateMaximizeGlyph();

            // WPF MainWindow_StateChanged parity: minimize gates the ACTIVE
            // editor (window-global pen hotkeys still arrive while
            // minimized); restore resumes interaction — but NOT while a
            // close/navigation workflow owns the editor: AppWindow.Changed
            // fires on every geometry event, so an unguarded resume could
            // reopen edit admission inside the final-generation barrier.
            if (_activeTab?.Frame?.Content is EditorPage activeEditor)
            {
                bool minimized = _appWindow?.Presenter is OverlappedPresenter p
                    && p.State == OverlappedPresenterState.Minimized;
                activeEditor.SetHostActive(!minimized);
                if (!minimized &&
                    !_windowCloseWorkflowActive &&
                    !_navigationWorkflowActive &&
                    _tabCloseWorkflows.Count == 0)
                {
                    activeEditor.ResumeDocumentInteraction();
                }
            }
        }

        private void MainWindow_Activated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
        {
            // Fluent chrome cue: caption buttons dim while the window is
            // inactive (gated fade, same convention as the tab hover tint).
            if (CaptionButtonsPanel != null)
            {
                AnimateChromeOpacity(CaptionButtonsPanel,
                    args.WindowActivationState == WindowActivationState.Deactivated ? 0.55 : 1.0);
            }
            if (args.WindowActivationState != WindowActivationState.Deactivated)
                return;
            // Sweep every tab's editor (hidden tabs are already input-gated,
            // but an armed thumbnail drag / flyout on the ACTIVE editor must
            // not survive an app switch — WPF swept all retained editors).
            // Also clear hover/focus-reveal state: PointerExited may never
            // fire once the window deactivates mid-hover, and focus restoration
            // after reactivation is retracked by FocusManager. Without the sweep
            // a stale revealed close button AND lit TabHoverTint could remain on
            // an inactive pill (the tint is animated from code, not bound to
            // IsPointerOver — it must be faded back explicitly).
            foreach (var tab in _tabs)
            {
                tab.IsPointerOver = false;
                tab.IsKeyboardFocusWithin = false;
                if (TabStrip?.ContainerFromItem(tab) is ListViewItem item &&
                    item.ContentTemplateRoot is Border pill)
                {
                    AnimateChromeOpacity(pill.FindName("TabHoverTint") as UIElement, 0.0);
                }
                (tab.Frame?.Content as EditorPage)?.OnWindowDeactivated();
            }
        }

        private void UpdateMaximizeGlyph()
        {
            bool maximized = _presenter?.State == OverlappedPresenterState.Maximized;
            // ChromeMaximize / ChromeRestore stand-ins for the Lucide
            // Square/Restore icons until the icon port lands.
            MaximizeIcon.Glyph = maximized ? "\uE923" : "\uE922";
        }

        /// <summary>
        /// Window-side half of the editor's F11 immersive mode (WPF
        /// <c>ToggleImmersiveMode</c> hid page chrome; the WPF window itself
        /// was already borderless so no presenter swap existed there).
        /// <see cref="AppWindowPresenterKind.FullScreen"/> covers the
        /// taskbar; Default restores the pre-immersive placement.
        /// <see cref="AppWindow_Changed"/> re-applies the custom chrome +
        /// minimum size on each presenter swap (<c>DidPresenterChange</c>).
        /// </summary>
        internal void SetImmersiveFullscreen(bool immersive)
        {
            _appWindow?.SetPresenter(immersive
                ? AppWindowPresenterKind.FullScreen
                : AppWindowPresenterKind.Default);
        }

        /// <summary>
        /// WPF OnClosing parity: the first close attempt is cancelled and the
        /// save/release protocol completes before Close() is requested again
        /// — the process cannot exit while a snapshot is still in flight.
        /// </summary>
        private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
        {
            if (_allowWindowClose)
                return;

            args.Cancel = true;
            if (_windowCloseWorkflowActive)
                return;

            _windowCloseWorkflowActive = true;
            _windowCloseCts?.Dispose();
            _windowCloseCts = new CancellationTokenSource(CloseWorkflowTimeout);
            _ = CompleteWindowCloseAsync(_windowCloseCts.Token);
        }

        /// <summary>
        /// Saves (dirty generations included) and releases every live editor,
        /// then reissues the real window close. A failed prepare/release
        /// keeps the window open with the editor interactive again.
        /// </summary>
        private async Task CompleteWindowCloseAsync(CancellationToken cancellationToken)
        {
            var preparedEditors = new List<EditorPage>();
            var releasesStarted = new HashSet<EditorPage>();
            var releasedEditors = new HashSet<EditorPage>();
            bool releaseHandoff = false;
            bool closeDispatched = false;
            try
            {
                var allEditors = _tabs
                    .Select(tab => tab.Frame?.Content as EditorPage)
                    .Where(editor => editor != null)
                    .Distinct()
                    .ToList();

                foreach (var editor in allEditors)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Task<bool> prepareTask = editor.PrepareForCloseAsync(cancellationToken);
                    bool prepareCompleted;
                    try
                    {
                        prepareCompleted = await prepareTask.WaitAsync(cancellationToken);
                    }
                    catch (OperationCanceledException) when (prepareTask.IsCompleted)
                    {
                        // Timeout-boundary race, same task-state
                        // classification contract as the release waits
                        // below: the wait's cancellation edged out a
                        // prepare that COMPLETED in the same instant, so
                        // the completed task owns the outcome rather than
                        // the lost wait. Unlike CloseTab there is no
                        // activeEditor-style defensive rollback in this
                        // workflow — a successful race-completion left out
                        // of preparedEditors would stay input/autosave-
                        // blocked forever — so the real result must decide:
                        // success joins the prepared set below (the fired
                        // token then aborts the workflow at the next
                        // cancellation checkpoint and the rollback
                        // re-admits it), false keeps the silent
                        // self-recovered abort, a fault rethrows into the
                        // outer catch. A GENUINE timeout (prepare still in
                        // flight) is deliberately not caught at all: the
                        // prepare observes the same token and folds the
                        // cancellation into a self-recovering false.
                        prepareCompleted = await prepareTask;
                    }
                    if (!prepareCompleted)
                        return;
                    preparedEditors.Add(editor);
                }

                for (int releaseIndex = 0; releaseIndex < preparedEditors.Count; releaseIndex++)
                {
                    var editor = preparedEditors[releaseIndex];
                    cancellationToken.ThrowIfCancellationRequested();
                    releasesStarted.Add(editor);
                    Task<bool> releaseTask = editor.ReleaseResourcesAsync();
                    bool releaseCompleted;
                    try
                    {
                        releaseCompleted = await releaseTask.WaitAsync(cancellationToken);
                    }
                    catch (OperationCanceledException) when (!releaseTask.IsCompleted)
                    {
                        // The underlying release is deliberately not aborted
                        // mid-disposal. The window workflow stays active
                        // while the native release settles in the background.
                        releaseHandoff = true;
                        _ = ContinueTimedOutWindowCloseAsync(
                            preparedEditors.ToList(),
                            releaseIndex,
                            releaseTask,
                            releasedEditors);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // Timeout-boundary race (same classification contract
                        // as CloseTab): the filtered catch above owns the
                        // genuine timeout — the release is still in flight.
                        // Reaching this sibling means the wait's cancellation
                        // edged out a release that COMPLETED in the same
                        // instant, so the completed release owns the outcome,
                        // not the wait: re-awaiting either yields its real
                        // result (a successful race-completion is a released
                        // editor — recorded below so the rollback sweep
                        // removes its zombie tab instead of stranding it
                        // behind a phantom SaveFailed toast, and when it was
                        // the last editor the re-close is dispatched exactly
                        // like an unraced success) or rethrows its real
                        // fault, which the outer catch then reports as the
                        // failure it actually is.
                        releaseCompleted = await releaseTask;
                    }
                    if (!releaseCompleted)
                        return;
                    releasedEditors.Add(editor);
                }

                QueueWindowCloseAfterProtocol();
                closeDispatched = true;
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "", 3500);
            }
            finally
            {
                if (!closeDispatched)
                {
                    // A handoff is still an active close, not a rollback. The
                    // continuation owns the prepared suffix now and must keep
                    // its admission closed: the escalation below is allowed to
                    // abandon resource disposal precisely because every editor
                    // in this list already finished its final save and cannot
                    // mutate again. Re-admitting them here would make a later
                    // force-close potentially skip new unsaved edits. If the
                    // continuation observes an explicit release failure, its
                    // catch performs the bounded rollback instead.
                    if (!releaseHandoff)
                    {
                        foreach (var editor in preparedEditors)
                        {
                            if (releasesStarted.Contains(editor))
                                continue;
                            // Per-item guard: a faulted cancel must not strand
                            // _windowCloseWorkflowActive (and its close gate).
                            try
                            {
                                editor.CancelClosePreparation();
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine(
                                    $"[MainWindow] CancelClosePreparation faulted: {ex}");
                            }
                        }
                    }

                    // Editors whose release already settled are dead
                    // objects — a partial close failure must not leave them
                    // displayed as usable zombie tabs.
                    foreach (var tab in _tabs.ToList())
                    {
                        if (releasedEditors.Contains(GetTabEditor(tab)))
                            RemoveTabAfterResourcesReleased(tab);
                    }
                }

                if (!releaseHandoff)
                {
                    _windowCloseWorkflowActive = false;
                    _windowCloseCts?.Dispose();
                    _windowCloseCts = null;
                    if (!closeDispatched)
                    {
                        // Zero-tab reseed: the rollback sweep above removes
                        // released zombie tabs while the window-close gate is
                        // still up, so the keep-one-tab fallback inside the
                        // removal funnel is refused by the very workflow that
                        // owns the sweep. With the gate now cleared, a shell
                        // that drained to zero tabs reseeds its Home tab once
                        // here — synchronous and deterministic, rather than
                        // depending on dispatcher-ordering retries — instead
                        // of staying empty until the user presses Ctrl+T.
                        // (A close workflow marker always implies its tab is
                        // still in _tabs, so a zero-count strip cannot be
                        // creation-gated by tab closes at this point.)
                        if (_tabs.Count == 0)
                            AddNewHomeTab(activate: true);
                        // A tab close that finished while the window-close
                        // gate was up may have deferred replacement activation.
                        // Re-sync it only on the failure/rollback path; the
                        // dispatched re-close owns the successful path.
                        EnsureActiveTabSelection();
                    }
                }
            }
        }

        /// <summary>
        /// Queues the real close after the save/release protocol. The latch is
        /// armed only inside the queued callback: if the dispatcher is already
        /// shutting down, the failed enqueue must not leave a bypass armed for
        /// the next user close. The queue hop also lets the close workflow
        /// unwind before the second <see cref="Window.Close"/> re-enters
        /// <see cref="AppWindow_Closing"/>.
        /// </summary>
        private void QueueWindowCloseAfterProtocol()
        {
            if (!DispatcherQueue.TryEnqueue(
                    Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                    () =>
                    {
                        _allowWindowClose = true;
                        Close();
                    }))
            {
                throw new InvalidOperationException(
                    "The window re-close could not be queued on the dispatcher.");
            }
        }

        /// <summary>
        /// Applies the window-close analogue of tab-close force completion.
        /// Unlike a tab close there is no individual survivor tab to remove:
        /// the entire window is the resource boundary, so after the bounded
        /// escalation the shell stops waiting and proceeds with the close.
        /// The incomplete native release remains orphaned in the background —
        /// leaked-but-abandoned in exactly the same end state as process exit.
        /// This is data-safe only because every editor admitted to the release
        /// phase already completed its final save and the handoff deliberately
        /// keeps close admission closed; escalation never applies to saving.
        /// Recording the editor keeps a failed close dispatch honest too: if
        /// the queueing step itself faults, rollback treats the abandoned
        /// editor as unrecoverable rather than re-admitting a half-disposed
        /// document.
        /// </summary>
        private void ForceCompleteHungWindowClose(
            EditorPage editor,
            HashSet<EditorPage> forceCompletedEditors)
        {
            forceCompletedEditors.Add(editor);
            Debug.WriteLine(
                "[MainWindow] Window-close release escalation elapsed; proceeding with the close while the native release remains abandoned.");
            QueueWindowCloseAfterProtocol();
        }

        /// <summary>
        /// Finishes a window close after its bounded UI wait elapsed. The
        /// continuation receives one further full <see cref="CloseWorkflowTimeout"/>
        /// across all remaining release waits, mirroring the tab-close
        /// escalation. A still-incomplete release at that point force-completes
        /// the WINDOW close (not one tab removal): because the window is the
        /// resource boundary and every prepared editor is already saved and
        /// admission-closed, the shell proceeds with close and abandons only
        /// resource disposal. An explicit false/fault before that boundary
        /// still cancels the close and rolls back honestly.
        /// </summary>
        private async Task ContinueTimedOutWindowCloseAsync(
            IReadOnlyList<EditorPage> preparedEditors,
            int releaseIndex,
            Task<bool> releaseTask,
            HashSet<EditorPage> releasedEditors)
        {
            var forceCompletedEditors = new HashSet<EditorPage>();
            try
            {
                // This private continuation is only started from UI-thread
                // workflow code. WinUI's generated startup installs a
                // DispatcherQueueSynchronizationContext, so ConfigureAwait(true)
                // already resumes on that UI context — no extra dispatcher hop.
                // The first CloseWorkflowTimeout already elapsed inside
                // CompleteWindowCloseAsync; this one shared escalation budget
                // bounds the total additional wait rather than multiplying it
                // by tab count.
                using var escalationTimeout = new CancellationTokenSource(CloseWorkflowTimeout);
                bool releaseCompleted;
                try
                {
                    releaseCompleted = await releaseTask
                        .WaitAsync(escalationTimeout.Token)
                        .ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (!releaseTask.IsCompleted)
                {
                    ForceCompleteHungWindowClose(preparedEditors[releaseIndex], forceCompletedEditors);
                    return;
                }
                catch (OperationCanceledException)
                {
                    // Timeout-boundary race, identical to the tab-close
                    // contract: cancellation edged out a release that had
                    // already completed, so the completed task owns its real
                    // result/fault. This re-await cannot hang — the filtered
                    // catch above is the only branch for a still-in-flight
                    // task.
                    releaseCompleted = await releaseTask.ConfigureAwait(true);
                }

                if (!releaseCompleted)
                    throw new InvalidOperationException("The document release did not complete.");
                releasedEditors.Add(preparedEditors[releaseIndex]);

                for (int i = releaseIndex + 1; i < preparedEditors.Count; i++)
                {
                    Task<bool> suffixReleaseTask = preparedEditors[i].ReleaseResourcesAsync();
                    bool suffixReleaseCompleted;
                    try
                    {
                        suffixReleaseCompleted = await suffixReleaseTask
                            .WaitAsync(escalationTimeout.Token)
                            .ConfigureAwait(true);
                    }
                    catch (OperationCanceledException) when (!suffixReleaseTask.IsCompleted)
                    {
                        ForceCompleteHungWindowClose(preparedEditors[i], forceCompletedEditors);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // Same completion-race classification as the primary
                        // wait: a completed suffix release is a completion,
                        // never a hang.
                        suffixReleaseCompleted = await suffixReleaseTask.ConfigureAwait(true);
                    }

                    if (!suffixReleaseCompleted)
                        throw new InvalidOperationException("The document release did not complete.");
                    releasedEditors.Add(preparedEditors[i]);
                }

                QueueWindowCloseAfterProtocol();
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "", 3500);
                // The suffix was prepared but never released — a
                // timeout/failure must not strand those editors in a
                // close-preparation state or leave them half-detached.
                // Per-item guard: one faulted cancel must not skip the rest
                // or strand _windowCloseWorkflowActive. Released and force-
                // completed editors are both unrecoverable dead objects, so
                // rollback must not re-admit either kind.
                for (int i = releaseIndex + 1; i < preparedEditors.Count; i++)
                {
                    if (releasedEditors.Contains(preparedEditors[i]) ||
                        forceCompletedEditors.Contains(preparedEditors[i]))
                    {
                        continue;
                    }
                    try
                    {
                        preparedEditors[i].CancelClosePreparation();
                    }
                    catch (Exception cancelEx)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[MainWindow] CancelClosePreparation faulted: {cancelEx}");
                    }
                }
                // Editors whose release already settled are dead objects —
                // never leave them displayed as usable zombie tabs. A force-
                // completed editor is in the same unrecoverable category when
                // close dispatch itself failed: its background release may
                // still finish, but the shell must not present it as live.
                foreach (var tab in _tabs.ToList())
                {
                    if (releasedEditors.Contains(GetTabEditor(tab)))
                        RemoveTabAfterResourcesReleased(tab);
                    else if (forceCompletedEditors.Contains(GetTabEditor(tab)))
                        RemoveTabAfterResourcesReleased(tab);
                }
                _windowCloseWorkflowActive = false;
                _windowCloseCts?.Dispose();
                _windowCloseCts = null;
                // Same zero-tab reseed as the CompleteWindowCloseAsync
                // rollback path: the sweep above can drain the strip while
                // the gate is still up, which silently refuses the removal
                // funnel's keep-one-tab fallback.
                if (_tabs.Count == 0)
                    AddNewHomeTab(activate: true);
                EnsureActiveTabSelection();
            }
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e) => _presenter?.Minimize();

        private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_presenter == null)
                return;
            if (_presenter.State == OverlappedPresenterState.Maximized)
                _presenter.Restore();
            else
                _presenter.Maximize();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        // ── Startup settings / localization ─────────────────────────────────

        private void ApplyStartupSettings()
        {
            var startupSettings = AppSettingsService.Load();
            WinUiThemeService.Apply(startupSettings.Theme, workspaceBackdrop: startupSettings.WorkspaceBackdrop);
            LocalizationService.ApplyLanguage(startupSettings.Language);
        }

        private void ApplyLocalization()
        {
            Title = ProductInfo.DisplayName;
            if (ProductNameTextBlock != null)
                ProductNameTextBlock.Text = ProductInfo.DisplayName;
            string newTabLabel = LocalizationService.Get("Main.NewTabTooltip");
            ToolTipService.SetToolTip(NewTabButton, newTabLabel);
            // Every shell accessible name is re-stamped from the catalog here
            // (startup + each language change); the XAML literals only carry
            // the English design-time fallback and never reach UIA in a
            // non-English session.
            AutomationProperties.SetName(NewTabButton, newTabLabel);
            if (NavBackButton != null)
                AutomationProperties.SetName(NavBackButton, LocalizationService.Get("Home.NavigateUp"));
            if (NavForwardButton != null)
                AutomationProperties.SetName(NavForwardButton, LocalizationService.Get("Main.NavigateForward"));
            if (NavHomeButton != null)
                AutomationProperties.SetName(NavHomeButton, LocalizationService.Get("Main.HomeTabTitle"));
            if (MoreButton != null)
                AutomationProperties.SetName(MoreButton, LocalizationService.Get("Main.More"));
            if (MinimizeButton != null)
                AutomationProperties.SetName(MinimizeButton, LocalizationService.Get("Main.Minimize"));
            if (MaximizeButton != null)
                AutomationProperties.SetName(MaximizeButton, LocalizationService.Get("Main.Maximize"));
            if (CloseButton != null)
                AutomationProperties.SetName(CloseButton, LocalizationService.Get("Common.Close"));
            if (SearchBox != null)
            {
                SearchBox.PlaceholderText = LocalizationService.Get("Main.SearchPlaceholder");
                AutomationProperties.SetName(SearchBox, LocalizationService.Get("Main.SearchPlaceholder"));
            }
            if (SelectButton != null)
                AutomationProperties.SetName(SelectButton, LocalizationService.Get("Main.Select"));
            if (SortButton != null)
                AutomationProperties.SetName(SortButton, LocalizationService.Get("Main.Sort"));
            if (SelectButtonLabel != null)
                SelectButtonLabel.Text = LocalizationService.Get("Main.Select");
            if (SortByNameMenuItem != null)
            {
                SortByNameMenuItem.Text = LocalizationService.Get("Main.SortByName");
                SortByNameMenuItem.Icon ??= MenuIcon("ArrowDownAZ");
            }
            if (SortByDateMenuItem != null)
            {
                SortByDateMenuItem.Text = LocalizationService.Get("Main.SortByDate");
                SortByDateMenuItem.Icon ??= MenuIcon("Clock");
            }
            if (SettingsMenuItem != null)
            {
                SettingsMenuItem.Text = LocalizationService.Get("Main.Settings");
                SettingsMenuItem.Icon ??= MenuIcon("Settings");
            }
            if (CheckForUpdatesMenuItem != null)
            {
                CheckForUpdatesMenuItem.Icon ??= MenuIcon("RefreshCw");
                if (!_isUpdateCheckInProgress)
                    CheckForUpdatesMenuItem.Text = _lastNotifiedUpdate == null
                        ? LocalizationService.Get("Main.CheckForUpdates")
                        : LocalizationService.Get("Main.UpdateAvailableTitle");
            }
            if (AboutMenuItem != null)
            {
                AboutMenuItem.Text = LocalizationService.Get("Main.About");
                AboutMenuItem.Icon ??= MenuIcon("Info");
            }
        }

        /// <summary>
        /// T13-B shell-menu glyph (T13-A convention): a 16-DIP PathIcon
        /// carrying the Lucide geometry. Foreground inherits the menu item's
        /// themed foreground.
        /// </summary>
        private static PathIcon MenuIcon(string kind) => new()
        {
            Data = LucideIcon.GetIconGeometry(kind),
            Width = 16,
            Height = 16,
        };

        private void LocalizationService_LanguageChanged(object sender, EventArgs e)
        {
            ApplyLocalization();
            // Pages built at navigation time re-localize on their own; the
            // live HomePage rebinds through its ApplyLocalization too.
            (ActiveFrame?.Content as HomePage)?.ApplyLocalization();
            // Tab chrome binds computed properties — CloseTooltip re-reads
            // the catalog on RefreshVisualState, and IsHome tabs re-take
            // the localized "Home" title (editor titles are file names).
            foreach (var tab in _tabs)
            {
                if (tab.IsHome)
                    tab.Title = GetHomeTabTitle();
                tab.RefreshVisualState();
            }
        }

        private void WinUiThemeService_ThemeApplied(object sender, EventArgs e)
        {
            // The service replaced the brush objects in place — re-resolve
            // the chrome band tint/opaque surface. (The system backdrop
            // itself derives its light/dark configuration from the root
            // element's RequestedTheme via
            // SystemBackdrop.GetDefaultSystemBackdropConfiguration, so the
            // ApplyRequestedThemeTo flip already keeps the material on the
            // app theme; the ThemeChromeBrush tint adds the brand cohesion.)
            ApplyChromeSurface();
            // Tab chrome binds to brush values computed by AppTab; re-resolve
            // them so a palette swap cannot leave stale brushes painted.
            foreach (var tab in _tabs)
                tab.RefreshVisualState();
            // Theme-resolved brushes on tiles are plain objects — re-raise
            // them the way the WPF DynamicResource bindings did implicitly.
            foreach (var tab in _tabs)
                (tab.Frame?.Content as HomePage)?.RefreshTileVisualState();
            // T12-C: ReduceMotion is recomputed per Apply — re-evaluate the
            // frame transition gate (empty collection = fully instant nav).
            foreach (var tab in _tabs)
                ApplyNavigationTransitions(tab.Frame);
            // V7: the strip's add/delete/reposition transitions follow the
            // same lifecycle. Replacing the collection object is documented
            // and safe; an empty collection means no container motion.
            ApplyTabStripTransitions(TabStrip);
            RefreshSelectButtonVisualState();
            // The focused search hairline is code-painted (the custom chrome
            // replaces the stock TextBox underline) — re-resolve on Apply.
            UpdateSearchBoxBorder();
        }

        // ── Window-scoped pen service (WPF WindowsPenService parity) ──────
        //
        // Exactly ONE PenService per window: it subclasses this HWND once
        // and owns the Win+F19/F20 RegisterHotKey pair. The earlier
        // per-EditorPage construction raced every page onto the same HWND —
        // duplicate hotkey ids fail for tabs 2+ (leaving them without
        // hotkeys, and the owning tab's teardown killed the registration
        // app-wide) while every subclass proc still observed the shared
        // WM_HOTKEY, so the eraser toggle landed on inactive editors.

        private PenService _penService;

        /// <summary>
        /// The single window-owned <see cref="PenService"/> — created and
        /// HWND-initialized on first access (<c>Initialize</c> is
        /// idempotent, so a HWND that wasn't ready yet simply retries on the
        /// next call), disposed in <see cref="MainWindow_Closed"/>. Editor
        /// pages pull it to feed pen probing; this window routes its events
        /// to the ACTIVE editor only.
        /// </summary>
        internal PenService GetOrCreatePenService()
        {
            if (_penService == null)
            {
                _penService = new PenService();
                _penService.ToolToggleRequested += PenService_ToolToggleRequested;
                _penService.PenDeviceDetected += PenService_PenDeviceDetected;
            }
            _penService.Initialize(this);
            return _penService;
        }

        /// <summary>
        /// Huawei M-Pencil double-tap → eraser toggle on the ACTIVE editor
        /// only — the window-level half of WPF's IsActiveEditorPage gate
        /// (the editor re-checks its host-active/released state inside the
        /// queued callback).
        /// </summary>
        private void PenService_ToolToggleRequested(object sender, EventArgs e)
            => (_activeTab?.Frame?.Content as EditorPage)?.HandlePenToolToggle();

        /// <summary>
        /// First-pen-packet toast — routed to the ACTIVE editor only. When
        /// no editor tab is active (Home tab) WPF's IsActiveEditorPage gate
        /// dropped the toast entirely; same here.
        /// </summary>
        private void PenService_PenDeviceDetected(object sender, PenDeviceInfo info)
            => (_activeTab?.Frame?.Content as EditorPage)?.HandlePenDeviceDetected(info);

        private void MainWindow_Closed(object sender, WindowEventArgs args)
        {
            // Static event: unsubscribe BEFORE any other teardown so the
            // focus manager cannot retain this closed window through the
            // instance handler.
            FocusManager.GettingFocus -= FocusManager_GettingFocus;
            WinUiThemeService.ThemeApplied -= WinUiThemeService_ThemeApplied;
            LocalizationService.LanguageChanged -= LocalizationService_LanguageChanged;
            _updateTimer.Stop();
            _updateCheckCts?.Cancel();
            _toastCts?.Cancel();
            // The window owns the single PenService — drop the HWND
            // subclass + Win+F19/F20 registrations with the window.
            _penService?.Dispose();
            _penService = null;
            _windowCloseCts?.Dispose();
            _windowCloseCts = null;
            if (ReferenceEquals(Current, this))
                Current = null;
            this.Activated -= MainWindow_Activated;
            if (_appWindow != null)
            {
                _appWindow.Changed -= AppWindow_Changed;
                _appWindow.Closing -= AppWindow_Closing;
            }
            var xamlRoot = RootGrid?.XamlRoot;
            if (xamlRoot != null)
                xamlRoot.Changed -= XamlRoot_Changed;
            // RegisterWindow removes this window itself via its Closed hook.
        }

        // ── Tab Management (WPF MainWindow parity, minimal slice) ───────────

        private Frame ActiveFrame => _activeTab?.Frame;

        /// <summary>Debug/smoke seam: number of live tabs.</summary>
        internal int TabCount => _tabs.Count;

        /// <summary>Debug/smoke seam: ordered tab list.</summary>
        internal IReadOnlyList<AppTab> Tabs => _tabs;

        internal AppTab ActiveTab => _activeTab;

        public void AddNewHomeTab(bool activate = true)
        {
            // Workflow gate (WPF parity): while a close/navigation workflow
            // holds an editor's lifecycle, no new surface may appear —
            // ActivateTab is already gated, so an un-gated creation would
            // strand a dead, never-activated tab mid-close.
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;
            CreateAndInsertTab(
                filePath: null,
                title: null,
                icon: null,
                activate: activate,
                insertionIndex: _tabs.Count);
        }

        /// <summary>
        /// Shared tab construction used by the public append-only entry
        /// points and by closed-tab reopen. A null/blank <paramref name="filePath"/>
        /// creates a Home tab; otherwise the file path is navigated as an
        /// editor document. <paramref name="insertionIndex"/> is clamped into
        /// the live strip range, so normal callers pass the current count for
        /// the historical append behavior while reopen can restore order.
        /// </summary>
        private AppTab CreateAndInsertTab(
            string filePath,
            string title,
            string icon,
            bool activate,
            int insertionIndex)
        {
            bool isHome = string.IsNullOrWhiteSpace(filePath);
            string resolvedTitle = title;
            if (string.IsNullOrWhiteSpace(resolvedTitle))
                resolvedTitle = isHome ? GetHomeTabTitle() : Path.GetFileNameWithoutExtension(filePath);
            string resolvedIcon = icon;
            if (string.IsNullOrWhiteSpace(resolvedIcon))
                resolvedIcon = isHome ? "Home" : "FileText";

            var tab = new AppTab
            {
                Title = resolvedTitle,
                Icon = resolvedIcon,
                FilePath = isHome ? null : filePath
            };
            var frame = new Frame();
            frame.Navigated += Frame_Navigated;
            ApplyNavigationTransitions(frame);
            tab.Frame = frame;
            TabContentArea.Children.Add(frame);
            frame.Visibility = Visibility.Collapsed;

            int boundedInsertionIndex = Math.Max(0, Math.Min(insertionIndex, _tabs.Count));
            _tabs.Insert(boundedInsertionIndex, tab);

            if (isHome)
                frame.Navigate(typeof(HomePage), null, GetNavigationTransitionInfo(drillIn: false));
            else
                frame.Navigate(typeof(EditorPage), filePath, GetNavigationTransitionInfo(drillIn: true));

            if (activate)
                ActivateTab(tab);

            UpdateCloseButtonVisibility();
            return tab;
        }

        private bool ActivateTab(AppTab tab)
        {
            // Workflow gate (WPF parity): window-wide and navigation workflows
            // still block every activation, and a tab cannot activate while its
            // OWN close workflow is preparing/releasing it. Another tab's close
            // workflow must not orphan the strip, though — activating an
            // unrelated live tab cannot re-enter the editor being closed.
            if (tab == null ||
                _windowCloseWorkflowActive ||
                _navigationWorkflowActive ||
                _tabCloseWorkflows.Contains(tab))
            {
                return false;
            }

            if (_activeTab == tab)
            {
                // A previously blocked close replacement can leave selection
                // behind even when model activation is already correct.
                SyncTabSelection(tab);
                ScrollTabStripItemIntoView(tab);
                if (_tabFocusRestorePending)
                {
                    _tabFocusRestorePending = false;
                    QueueTabStripFocusRestore(tab, GetTabFocusRestoreSource());
                }
                return true;
            }

            foreach (var t in _tabs)
            {
                t.IsActive = false;
                if (t.Frame != null)
                    t.Frame.Visibility = Visibility.Collapsed;
                // Hidden editors gate page input + stop the marching-ants
                // timer (WPF SetHostActive parity).
                (t.Frame?.Content as EditorPage)?.SetHostActive(false);
            }

            tab.IsActive = true;
            if (tab.Frame != null)
                tab.Frame.Visibility = Visibility.Visible;
            if (tab.Frame?.Content is EditorPage activeEditor)
            {
                activeEditor.SetHostActive(true);
                // WPF ActivateTab parity: an editor that was prepared for a
                // navigation that never materialized stays admission-closed
                // — reopen it when it becomes the active surface again.
                activeEditor.ResumeDocumentInteraction();
            }
            _activeTab = tab;
            SyncTabSelection(tab);
            // Programmatic activation (Ctrl+Tab cycling, Ctrl+Shift+T reopen,
            // close replacement) must also bring the pill inside the visible
            // strip region — a clipped or overflowed active pill reads as no
            // activation feedback at all.
            ScrollTabStripItemIntoView(tab);

            UpdateNavButtons();
            UpdateToolbarForActivePage();

            if (_tabFocusRestorePending)
            {
                _tabFocusRestorePending = false;
                QueueTabStripFocusRestore(tab, GetTabFocusRestoreSource());
            }
            return true;
        }

        /// <summary>
        /// Brings a programmatically activated pill back inside the visible
        /// strip region. ScrollIntoView is minimal — a fully visible item
        /// does not move — but it can no-op inside this synchronous pass for
        /// a freshly inserted or virtualized-overflow item whose container is
        /// not realized yet, so the FocusTabStripContainer precedent forces
        /// one layout pass before the final scroll.
        /// </summary>
        private void ScrollTabStripItemIntoView(AppTab tab)
        {
            if (TabStrip == null || tab == null || !_tabs.Contains(tab))
                return;

            TabStrip.ScrollIntoView(tab);
            if (TabStrip.ContainerFromItem(tab) == null)
            {
                TabStrip.UpdateLayout();
                TabStrip.ScrollIntoView(tab);
            }
        }

        /// <summary>
        /// Programmatically re-asserts strip selection without letting the
        /// ListView's SelectionChanged feed back into activation. Passing null
        /// is a real state during overlapping closes: no live replacement may
        /// be selectable yet, and a later workflow completion re-syncs it.
        /// </summary>
        private void SyncTabSelection(AppTab tab)
        {
            if (TabStrip == null || ReferenceEquals(TabStrip.SelectedItem, tab))
                return;

            _syncingTabSelection = true;
            try
            {
                TabStrip.SelectedItem = tab;
            }
            finally
            {
                _syncingTabSelection = false;
            }
        }

        /// <summary>
        /// WinUI has no journal-resident pages: a tab's only live editor is
        /// its Frame.Content.
        /// </summary>
        private static EditorPage GetTabEditor(AppTab tab) => tab?.Frame?.Content as EditorPage;

        /// <summary>
        /// Normalizes a path for duplicate-open comparison only. The original
        /// user/path string remains what navigation and recents receive; when
        /// even defensive canonicalization fails, the raw string is the key so
        /// normalization itself can never refuse an open.
        /// </summary>
        private static string NormalizeOpenFilePathForComparison(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return filePath;

            try
            {
                return Path.GetFullPath(filePath);
            }
            catch (Exception)
            {
                return filePath;
            }
        }

        /// <summary>
        /// Claims an open request when the normalized path is already present
        /// in any live tab: promotes it in recents and activates that tab
        /// instead of creating a second editor for the same document. The
        /// ordinal-ignore-case comparison is deliberate for the Windows file
        /// system. A tab already inside its own close workflow is still
        /// treated as OPEN for this decision: <see cref="ActivateTab"/> will
        /// refuse it, but claiming the request is safer than duplicating a
        /// document whose native owner may still be releasing. Callers are
        /// lifecycle-gated before they reach this helper, so that edge is
        /// defensive rather than the normal path; the user can retry once the
        /// close settles.
        /// </summary>
        private bool TryReuseAlreadyOpenFileTab(string filePath)
        {
            string normalizedPath = NormalizeOpenFilePathForComparison(filePath);
            foreach (var tab in _tabs)
            {
                if (string.IsNullOrWhiteSpace(tab.FilePath))
                    continue;

                string openPath = NormalizeOpenFilePathForComparison(tab.FilePath);
                if (!string.Equals(openPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                RecentFilesService.AddOrPromote(filePath);
                ActivateTab(tab);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Pushes metadata for a tab whose removal has already completed.
        /// This is deliberately not part of close preparation: failed or
        /// merely in-flight save/release workflows must not become
        /// reopenable history entries.
        /// </summary>
        private void RecordClosedTab(AppTab tab, int tabStripIndex)
        {
            if (tab == null)
                return;

            _closedTabStack.Add(new ClosedTabSnapshot(
                tab.FilePath,
                tab.Title,
                tab.Icon,
                tabStripIndex));
            if (_closedTabStack.Count > ClosedTabHistoryCapacity)
                _closedTabStack.RemoveAt(0);
        }

        /// <summary>
        /// Browser-like Ctrl+Shift+T behavior. Reopen uses only the recorded
        /// metadata, so a released frame/editor is never resurrected. File
        /// tabs reload from the path that the close protocol already saved —
        /// except when that normalized path is already open, in which case the
        /// existing tab is activated instead of duplicated. Home tabs get a
        /// fresh Home surface whose title/icon are resolved from the current
        /// catalog rather than a stale-language snapshot. The original strip
        /// index is restored when it still fits the current collection.
        /// </summary>
        private void ReopenLastClosedTab()
        {
            // Match the creation gates on AddNewHomeTab/OpenFileInNewTab:
            // an in-flight close still owns editor lifecycles even when its
            // native release continuation is running in the background.
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;
            if (_closedTabStack.Count == 0)
                return;

            int lastIndex = _closedTabStack.Count - 1;
            ClosedTabSnapshot closedTab = _closedTabStack[lastIndex];
            // Consume even an unopenable top entry so it cannot trap every
            // older history entry behind repeated Ctrl+Shift+T presses.
            _closedTabStack.RemoveAt(lastIndex);

            int insertionIndex = Math.Max(0, Math.Min(closedTab.TabStripIndex, _tabs.Count));
            if (string.IsNullOrWhiteSpace(closedTab.FilePath))
            {
                CreateAndInsertTab(
                    filePath: null,
                    title: null,
                    icon: null,
                    activate: true,
                    insertionIndex: insertionIndex);
                return;
            }

            // An already-open path needs no disk probe or replacement editor:
            // activate the existing surface instead of duplicating it. The
            // history entry remains consumed either way — it must not trap
            // older entries behind a path that is already visible.
            if (TryReuseAlreadyOpenFileTab(closedTab.FilePath))
                return;

            if (!TryValidateClosedFileForReopen(closedTab.FilePath))
                return;

            // Reopening a file tab is an explicit open gesture — promote the
            // file in recents exactly like NavigateActiveTabToFile and
            // OpenFileInNewTab do. The already-open branch promotes inside
            // the shared reuse helper before returning.
            RecentFilesService.AddOrPromote(closedTab.FilePath);
            CreateAndInsertTab(
                filePath: closedTab.FilePath,
                title: closedTab.Title,
                icon: closedTab.Icon,
                activate: true,
                insertionIndex: insertionIndex);
        }

        /// <summary>
        /// Reopen admission check. The real load remains the editor's
        /// responsibility (and retains its own localized failure toast), but
        /// a file that disappeared or cannot even be opened for reading must
        /// not create an empty shell tab. The probe is deliberately one
        /// synchronous open/close with no separate Exists metadata round
        /// trip, no document parse, and no byte read. A network/hung-share
        /// open can still cost UI time, but not yielding keeps repeated
        /// Ctrl+Shift+T presses from racing the history pop/insert ordering;
        /// the expensive parse/load still happens asynchronously inside
        /// EditorPage.
        /// </summary>
        private bool TryValidateClosedFileForReopen(string filePath)
        {
            // The failure collapse is deliberate: this probe runs inside the
            // synchronous PreviewKeyDown chain AFTER the history entry has
            // already been consumed, so no exception shape may escape — not
            // an exception type the filters do not name (security/backing-
            // store faults), and not a fault inside one of the filtered
            // handlers themselves. Every failure shape therefore lands on
            // the same refusal path with the existing localized feedback.
            string failureKey = "Home.ErrorAccessDenied";
            try
            {
                try
                {
                    using (File.OpenRead(filePath))
                    {
                    }

                    return true;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    failureKey = "Home.ErrorFileNotFound";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
                {
                    failureKey = "Home.ErrorAccessDenied";
                }
            }
            catch (Exception)
            {
                // Terminal catch-all (audit hardening): the unexpected-type
                // or handler-fault collapse documented above — refusal with
                // the access feedback instead of a crash.
                failureKey = "Home.ErrorAccessDenied";
            }

            try
            {
                ShowToast(LocalizationService.Get(failureKey), "", 3500);
            }
            catch (Exception)
            {
                // Feedback is best-effort: the refusal below is the contract.
            }

            return false;
        }

        /// <summary>
        /// T9 close protocol (WPF CloseTab parity): the tab is not removed
        /// until the editor has persisted its newest generation and released
        /// its native resources. A failed save keeps the tab/document alive
        /// for recovery; a timed-out release continues in the background
        /// while the tab stays guarded.
        /// </summary>
        private async void CloseTab(AppTab tab)
        {
            if (tab == null || !_tabs.Contains(tab))
                return;
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || !_tabCloseWorkflows.Add(tab))
                return;

            // Capture the keyboard focus victim BEFORE close preparation
            // disables the editor subtree. Ctrl+W normally starts with focus
            // in that subtree; the IsEnabled barrier can clear/move it long
            // before the visual tree is removed, so probing only at removal
            // would miss the orphaning this workflow caused.
            WeakReference<DependencyObject> closeFocusRestoreSource = null;
            if (IsFocusWithinTabSurface(tab, out DependencyObject focusAtCloseStart))
                closeFocusRestoreSource = new WeakReference<DependencyObject>(focusAtCloseStart);

            EditorPage activeEditor = null;
            var preparedEditors = new List<EditorPage>();
            var releasesStarted = new HashSet<EditorPage>();
            bool releaseHandoff = false;
            try
            {
                using var timeout = new CancellationTokenSource(CloseWorkflowTimeout);
                var editor = GetTabEditor(tab);
                if (editor != null)
                {
                    activeEditor = editor;
                    bool wasDirty = editor.IsDirty;
                    // Retain the real prepare task so the wait race is
                    // classified exactly like the window-close boundary (WPF
                    // CloseTab parity). A timeout that fires while prepare is
                    // still in flight is a genuine close abort, but a timeout
                    // that merely edges out an already-completed task must not
                    // turn a successful final save into a phantom
                    // SaveFailed/rollback. The live code deliberately awaits
                    // the retained task rather than re-invoking
                    // PrepareForCloseAsync at the boundary — re-invoking would
                    // be a retry of a false result instead of an observation
                    // of the outcome that already settled.
                    Task<bool> prepareTask = editor.PrepareForCloseAsync(timeout.Token);
                    bool prepareCompleted;
                    try
                    {
                        prepareCompleted = await prepareTask.WaitAsync(timeout.Token);
                    }
                    catch (OperationCanceledException) when (prepareTask.IsCompleted)
                    {
                        // Boundary-completed work owns the outcome, not the
                        // wait that lost the race. Awaiting the completed task
                        // cannot hang: success joins the prepared set (the
                        // already-fired token is then handled by the existing
                        // release-wait classification, so the close continues
                        // under the bounded escalation instead of aborting a
                        // finished save as a false failure), false remains the
                        // protocol's self-recovered abort, and a fault rethrows
                        // into the outer catch as the real failure. A genuine
                        // in-flight timeout is deliberately not caught here:
                        // escalation never applies to the save phase.
                        prepareCompleted = await prepareTask;
                    }
                    if (!prepareCompleted)
                    {
                        // PrepareForCloseAsync's false return is deliberately
                        // NOT re-cancelled here: its core has already reopened
                        // input/autosave admission when the failure is safe to
                        // resume. Only earlier editors that DID prepare
                        // successfully need their close state rolled back.
                        foreach (var prepared in preparedEditors)
                            TryCancelClosePreparation(prepared);
                        return;
                    }
                    if (wasDirty)
                        ShowToast(LocalizationService.Get("Main.FileAutoSaved"));
                    preparedEditors.Add(editor);
                }

                for (int releaseIndex = 0; releaseIndex < preparedEditors.Count; releaseIndex++)
                {
                    var prepared = preparedEditors[releaseIndex];
                    activeEditor = prepared;
                    releasesStarted.Add(prepared);
                    Task<bool> releaseTask = prepared.ReleaseResourcesAsync();
                    bool releaseCompleted;
                    try
                    {
                        releaseCompleted = await releaseTask.WaitAsync(timeout.Token);
                    }
                    catch (OperationCanceledException) when (!releaseTask.IsCompleted)
                    {
                        // The underlying release is deliberately not aborted
                        // mid-disposal. The workflow marker stays installed
                        // while the bounded continuation either observes the
                        // native release settle or force-completes the close;
                        // the marker is exactly what refuses a re-entered
                        // close attempt for this tab in the meantime — there
                        // is no join-and-finish retry path.
                        releaseHandoff = true;
                        _ = ContinueTimedOutTabCloseAsync(
                            tab,
                            preparedEditors.ToList(),
                            releaseIndex,
                            releaseTask,
                            closeFocusRestoreSource);
                        ShowToast(LocalizationService.Get("Editor.CloseTimedOut"), "", 3500);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // Timeout-boundary race: the filtered catch above
                        // owns the genuine timeout (the release is still
                        // in flight). Reaching this sibling means the wait's
                        // cancellation edged out a release that COMPLETED in
                        // the same instant — the wait lost the race even
                        // though the work did not. The completed release owns
                        // the outcome, not the wait: awaiting it either yields
                        // its real result (the normal suffix/removal flow
                        // continues, so a fully released editor is never kept
                        // as a zombie tab beside a phantom SaveFailed toast)
                        // or rethrows its real fault/cancellation, which the
                        // outer catch then reports as the failure it actually
                        // is.
                        releaseCompleted = await releaseTask;
                    }
                    if (!releaseCompleted)
                    {
                        TryCancelClosePreparation(prepared);
                        // A false release must not strand later editors that
                        // completed the prepare barrier but never entered
                        // native cleanup (the list is single-editor today,
                        // but the protocol is intentionally shape-stable).
                        foreach (var preparedButUnreleased in preparedEditors)
                        {
                            if (!releasesStarted.Contains(preparedButUnreleased))
                                TryCancelClosePreparation(preparedButUnreleased);
                        }
                        return;
                    }
                }

                RemoveTabAfterResourcesReleased(tab, closeFocusRestoreSource);
            }
            catch (Exception ex)
            {
                // Mirror the window-close release bookkeeping: a faulted
                // release owns the editor it started on, but prepared editors
                // whose release never began must be re-admitted instead of
                // remaining input/autosave-blocked forever.
                foreach (var prepared in preparedEditors)
                {
                    if (!releasesStarted.Contains(prepared))
                        TryCancelClosePreparation(prepared);
                }
                // If PrepareForCloseAsync itself faulted before the editor was
                // added to preparedEditors, keep the pre-existing defensive
                // rollback. The false-return path above remains different —
                // that protocol already reopens the editor when resumable.
                if (activeEditor != null &&
                    !preparedEditors.Contains(activeEditor) &&
                    !releasesStarted.Contains(activeEditor))
                {
                    TryCancelClosePreparation(activeEditor);
                }
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "", 3500);
            }
            finally
            {
                if (!releaseHandoff)
                {
                    _tabCloseWorkflows.Remove(tab);
                    EnsureActiveTabSelection();
                }
            }
        }

        /// <summary>
        /// Completes a tab close after the UI timeout stopped waiting. The
        /// continuation wait is itself bounded by one further full
        /// <see cref="CloseWorkflowTimeout"/>: a release that outlives even
        /// that escalation is treated as hung and the close is force-
        /// completed through the normal removal funnel. Without the second
        /// bound a never-settling release would keep its workflow marker
        /// forever — and the marker refuses every creation/open/reopen
        /// entry point, permanently wedging the shell.
        /// </summary>
        private async Task ContinueTimedOutTabCloseAsync(
            AppTab tab,
            IReadOnlyList<EditorPage> preparedEditors,
            int releaseIndex,
            Task<bool> releaseTask,
            WeakReference<DependencyObject> closeFocusRestoreSource)
        {
            // Window-close releasedEditors parity: every editor whose release
            // actually completes is recorded, so the failure rollback never
            // re-cancels close preparation on an already released (dead)
            // editor when a later suffix release fails.
            var releasedEditors = new HashSet<EditorPage>();
            try
            {
                // Same UI-context contract as ContinueTimedOutWindowCloseAsync:
                // invocation starts on the UI thread and ConfigureAwait(true)
                // resumes through the DispatcherQueueSynchronizationContext.
                // The first CloseWorkflowTimeout already elapsed inside
                // CloseTab; this escalation grants one more full timeout
                // across every remaining release wait and then force-completes.
                using var escalationTimeout = new CancellationTokenSource(CloseWorkflowTimeout);
                bool releaseCompleted;
                try
                {
                    releaseCompleted = await releaseTask
                        .WaitAsync(escalationTimeout.Token)
                        .ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (!releaseTask.IsCompleted)
                {
                    ForceCompleteHungTabClose(tab, closeFocusRestoreSource);
                    return;
                }
                catch (OperationCanceledException)
                {
                    // Timeout-boundary race (same classification contract as
                    // CloseTab): the escalation wait's cancellation edged out
                    // a release that COMPLETED in the same instant. The task's
                    // own state owns the outcome — force-completing here would
                    // tear down a tab whose editor finished releasing cleanly
                    // and double-report a timeout for a successful close.
                    // Awaiting the completed task either yields its real result
                    // or rethrows its real fault into the outer catch; either
                    // way exactly one terminal path runs, so no double
                    // force-complete is possible.
                    releaseCompleted = await releaseTask.ConfigureAwait(true);
                }

                if (!releaseCompleted)
                    throw new InvalidOperationException("The document release did not complete.");
                releasedEditors.Add(preparedEditors[releaseIndex]);

                for (int i = releaseIndex + 1; i < preparedEditors.Count; i++)
                {
                    Task<bool> suffixReleaseTask = preparedEditors[i].ReleaseResourcesAsync();
                    bool suffixReleaseCompleted;
                    try
                    {
                        suffixReleaseCompleted = await suffixReleaseTask
                            .WaitAsync(escalationTimeout.Token)
                            .ConfigureAwait(true);
                    }
                    catch (OperationCanceledException) when (!suffixReleaseTask.IsCompleted)
                    {
                        ForceCompleteHungTabClose(tab, closeFocusRestoreSource);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // Same timeout-boundary race as the primary wait: a
                        // completed suffix release is a completion, never a
                        // hang — classify by the task's own state so its real
                        // result/fault decides instead of the lost wait race.
                        suffixReleaseCompleted = await suffixReleaseTask.ConfigureAwait(true);
                    }

                    if (!suffixReleaseCompleted)
                        throw new InvalidOperationException("The document release did not complete.");
                    releasedEditors.Add(preparedEditors[i]);
                }

                RemoveTabAfterResourcesReleased(tab, closeFocusRestoreSource);
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "", 3500);
                // Editors after the failed release were only prepared,
                // never admitted to native cleanup — re-open their
                // input/autosave admission while the failed/current
                // release remains blocked for an explicit retry. Editors
                // whose release already COMPLETED are dead objects —
                // re-cancelling their preparation cannot resurrect them
                // and would only re-assert the input block on a disposed
                // editor, so the rollback skips them exactly like the
                // window-close path's releasedEditors bookkeeping.
                for (int i = releaseIndex + 1; i < preparedEditors.Count; i++)
                {
                    if (releasedEditors.Contains(preparedEditors[i]))
                        continue;
                    TryCancelClosePreparation(preparedEditors[i]);
                }
                _tabCloseWorkflows.Remove(tab);
                EnsureActiveTabSelection();
            }
        }

        /// <summary>
        /// Force-completes a tab close whose native release outlived even the
        /// bounded escalation wait. No user data is lost by abandoning the
        /// wait: the T9 protocol persists the newest generation inside
        /// PrepareForCloseAsync BEFORE ReleaseResourcesAsync ever starts, so
        /// the on-disk document is already the saved one and the recorded
        /// reopen history reloads exactly that. The orphaned editor object
        /// stays referenced only by its own still-running release task and
        /// may finish disposing in the background — unreferenced and
        /// invisible, which is strictly preferable to a permanently wedged
        /// shell: a never-ending release would otherwise keep its close
        /// marker forever and refuse every AddNewHomeTab/OpenFileInNewTab/
        /// ReopenLastClosedTab/Ctrl+T entry point.
        /// </summary>
        /// <remarks>
        /// Reopen/file-lock race: the orphaned background release can still
        /// hold the document's file handle (or mid-dispose native resources
        /// bound to it) when the same path is reopened through Ctrl+Shift+T
        /// history, recents, or a drop. The reopen probe or the editor load
        /// can therefore transiently fail with a sharing/access violation
        /// even though the document itself is healthy. The race is
        /// self-resolving — the orphan finishes disposing and a later reopen
        /// succeeds — so the failure deliberately surfaces through the
        /// existing localized refusal/load-error feedback rather than
        /// blocking the orphan behind yet another wait.
        /// </remarks>
        private void ForceCompleteHungTabClose(AppTab tab, WeakReference<DependencyObject> closeFocusRestoreSource)
        {
            // The funnel drops the workflow marker, removes the tab, records
            // the reopen history entry and repairs activation/selection
            // exactly like a normally completed close.
            RemoveTabAfterResourcesReleased(tab, closeFocusRestoreSource);
            ShowToast(LocalizationService.Get("Editor.CloseTimedOut"), "", 3500);
        }

        /// <summary>
        /// Per-item close-preparation cancel: a faulted cancel inside a
        /// workflow's cleanup loop must not skip the remaining editors or
        /// escape an async-void caller (no App.UnhandledException backstop).
        /// </summary>
        private static void TryCancelClosePreparation(EditorPage editor)
        {
            try
            {
                editor?.CancelClosePreparation();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[MainWindow] CancelClosePreparation faulted: {ex}");
            }
        }

        /// <summary>
        /// Removes a tab only after its editor resources have settled —
        /// never while a release may still be running (WPF parity).
        /// </summary>
        private void RemoveTabAfterResourcesReleased(
            AppTab tab,
            WeakReference<DependencyObject> closeFocusRestoreSource = null)
        {
            if (tab?.Frame == null || !_tabs.Contains(tab))
                return;

            bool restoreFocusAfterClose = IsFocusWithinTabSurface(tab, out DependencyObject focusBeforeRemoval);
            if (!restoreFocusAfterClose && closeFocusRestoreSource != null)
            {
                // The initiation-time capture proves this close orphaned the
                // keyboard focus even if the editor's IsEnabled barrier later
                // cleared it. The deferred restore still yields to any newer
                // live focus target before acting.
                restoreFocusAfterClose = true;
                closeFocusRestoreSource.TryGetTarget(out focusBeforeRemoval);
            }

            int originalTabStripIndex = _tabs.IndexOf(tab);
            tab.Frame.Navigated -= Frame_Navigated;
            TabContentArea.Children.Remove(tab.Frame);
            tab.Frame = null;
            _tabCloseWorkflows.Remove(tab);
            bool wasActive = ReferenceEquals(tab, _activeTab);
            // Suppress the ListView's auto-selection while the item leaves
            // the collection; the explicit activate-below decides what is next.
            bool tabRemoved;
            _syncingTabSelection = true;
            try
            {
                tabRemoved = _tabs.Remove(tab);
            }
            finally
            {
                _syncingTabSelection = false;
            }

            // Successful collection removal is the single recording point.
            // Both the normal close path and the timed-out continuation reach
            // it only after the T9 save/release protocol has completed, so a
            // tab whose own close failed or is still in flight never enters
            // reopen history. Window-close rollback also reaches this point
            // for editors whose release already succeeded: those dead objects
            // cannot remain usable zombie tabs, so history is their recovery
            // path even though the overall window close was aborted.
            if (tabRemoved)
                RecordClosedTab(tab, originalTabStripIndex);

            if (_tabs.Count == 0)
            {
                // Always keep at least one tab (WPF parity).
                _activeTab = null;
                AddNewHomeTab(activate: true);
            }
            else
            {
                if (wasActive)
                    _activeTab = null;
                // Pick the last live non-closing replacement when one
                // exists. Overlapping close workflows no longer suppress that
                // activation; if EVERY remaining tab is still closing, this
                // safely leaves selection empty until a close settles/fails.
                EnsureActiveTabSelection();
            }

            UpdateCloseButtonVisibility();

            if (restoreFocusAfterClose)
                RequestTabStripFocusRestore(focusBeforeRemoval);
        }

        /// <summary>
        /// Reorders <paramref name="draggedTab"/> relative to
        /// <paramref name="targetTab"/> (WPF MoveTab parity). The ListView's
        /// built-in reorder mutates the collection itself; this helper covers
        /// programmatic moves and the drag-completed verification path.
        /// </summary>
        private bool MoveTab(AppTab draggedTab, AppTab targetTab, bool insertAfter)
        {
            if (draggedTab == null || targetTab == null || ReferenceEquals(draggedTab, targetTab))
                return false;

            int sourceIndex = _tabs.IndexOf(draggedTab);
            int targetIndex = _tabs.IndexOf(targetTab);
            if (sourceIndex < 0 || targetIndex < 0)
                return false;

            // Suppress ListView auto-selection while the collection mutates —
            // otherwise removing the item lets the strip select a neighbor
            // mid-move and SelectionChanged would flip _activeTab.
            _syncingTabSelection = true;
            try
            {
                _tabs.RemoveAt(sourceIndex);
                if (sourceIndex < targetIndex)
                    targetIndex--;

                int insertIndex = insertAfter ? targetIndex + 1 : targetIndex;
                insertIndex = Math.Max(0, Math.Min(insertIndex, _tabs.Count));

                _tabs.Insert(insertIndex, draggedTab);
                TabStrip.SelectedItem = _activeTab;
            }
            finally
            {
                _syncingTabSelection = false;
            }

            return true;
        }

        private void UpdateCloseButtonVisibility()
        {
            bool visible = _tabs.Count > 1;
            foreach (var tab in _tabs)
                tab.IsCloseButtonVisible = visible;
        }

        /// <summary>
        /// Repairs shell activation after close workflows overlap. A still-live
        /// active tab is only re-selected; a null/torn-down active tab is
        /// replaced by the last tab that is not itself closing. When no such
        /// replacement exists, selection is intentionally empty until the last
        /// close settles or fails instead of silently selecting a half-disposed
        /// editor.
        /// </summary>
        private void EnsureActiveTabSelection()
        {
            if (_activeTab != null && _tabs.Contains(_activeTab))
            {
                SyncTabSelection(_activeTab);
                return;
            }

            _activeTab = null;
            var replacement = _tabs.LastOrDefault(candidate => !_tabCloseWorkflows.Contains(candidate));
            if (replacement != null && ActivateTab(replacement))
                return;

            SyncTabSelection(null);
            UpdateNavButtons();
            UpdateToolbarForActivePage();
        }

        // ── Tab strip keyboard focus + transition lifecycle ───────────────

        /// <summary>
        /// True when keyboard focus is inside the closing tab's strip chrome
        /// OR its frame content. The frame half matters for Ctrl+W: the editor
        /// disappears with the tab even though the focus orphan started below
        /// TabContentArea rather than inside the pill.
        /// </summary>
        private bool IsFocusWithinTabSurface(AppTab tab, out DependencyObject focusedElement)
        {
            focusedElement = null;
            if (tab == null || RootGrid?.XamlRoot == null)
                return false;
            if (FocusManager.GetFocusedElement(RootGrid.XamlRoot) is not DependencyObject focused)
                return false;

            focusedElement = focused;
            return ReferenceEquals(FindOwningTab(focusedElement), tab) ||
                   (tab.Frame != null && IsWithinVisualSubtree(focusedElement, tab.Frame));
        }

        private static bool IsWithinVisualSubtree(DependencyObject element, DependencyObject root)
        {
            if (element == null || root == null)
                return false;
            for (DependencyObject current = element;
                 current != null;
                 current = VisualTreeHelper.GetParent(current))
            {
                if (ReferenceEquals(current, root))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Marks close-initiated focus for restoration. If a valid active tab
        /// already exists it is used immediately; otherwise the pending flag
        /// rides until the replacement activation becomes legal (overlapping
        /// closes or a failed window-close rollback).
        /// </summary>
        private void RequestTabStripFocusRestore(DependencyObject focusBeforeRemoval)
        {
            _tabFocusRestorePending = true;
            _tabFocusRestoreSource = focusBeforeRemoval == null
                ? null
                : new WeakReference<DependencyObject>(focusBeforeRemoval);
            if (_activeTab != null &&
                _tabs.Contains(_activeTab) &&
                !_tabCloseWorkflows.Contains(_activeTab))
            {
                _tabFocusRestorePending = false;
                QueueTabStripFocusRestore(_activeTab, focusBeforeRemoval);
            }
        }

        private DependencyObject GetTabFocusRestoreSource()
        {
            return _tabFocusRestoreSource != null &&
                   _tabFocusRestoreSource.TryGetTarget(out DependencyObject source)
                ? source
                : null;
        }

        /// <summary>
        /// Focus restoration is deferred one dispatcher turn so item removal,
        /// selection sync and container generation settle first. The request
        /// is only armed when focus was captured inside the closing surface.
        /// It still yields when focus has since landed on any other element:
        /// the framework/user won the race and forcing the strip would be
        /// focus theft rather than repair of an orphaned keyboard focus.
        /// </summary>
        private void QueueTabStripFocusRestore(AppTab tab, DependencyObject focusBeforeRemoval)
        {
            if (tab == null)
                return;

            int version = ++_tabFocusRestoreVersion;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (version != _tabFocusRestoreVersion ||
                    !ReferenceEquals(_activeTab, tab) ||
                    !_tabs.Contains(tab) ||
                    _tabCloseWorkflows.Contains(tab))
                {
                    return;
                }

                object focusedNow = RootGrid?.XamlRoot == null
                    ? null
                    : FocusManager.GetFocusedElement(RootGrid.XamlRoot);
                if (focusedNow != null && !ReferenceEquals(focusedNow, focusBeforeRemoval))
                {
                    _tabFocusRestoreSource = null;
                    return;
                }

                FocusTabStripContainer(tab);
                _tabFocusRestoreSource = null;
            });
        }

        /// <summary>
        /// Moves keyboard focus to the replacement tab's ListViewItem so the
        /// system focus visual lands in the same strip the user was operating.
        /// ScrollIntoView + UpdateLayout covers a just-materialized/offscreen
        /// container; the strip itself and then the pinned + button are the
        /// explicit sensible fallbacks.
        /// </summary>
        private void FocusTabStripContainer(AppTab tab)
        {
            if (TabStrip == null || tab == null)
                return;

            var container = TabStrip.ContainerFromItem(tab) as ListViewItem;
            if (container == null)
            {
                TabStrip.ScrollIntoView(tab);
                TabStrip.UpdateLayout();
                container = TabStrip.ContainerFromItem(tab) as ListViewItem;
            }

            if (container != null && container.Focus(FocusState.Keyboard))
                return;
            if (TabStrip.Focus(FocusState.Keyboard))
                return;
            NewTabButton?.Focus(FocusState.Keyboard);
        }

        /// <summary>
        /// Static, application-wide focus notification. The handler resolves
        /// only the newly focused element: exactly the tab whose container or
        /// template child is receiving focus inside <see cref="TabStrip"/> is
        /// marked focused; every other tab is cleared in the same pass. Focus
        /// leaving the strip (or the window) therefore hides inactive close
        /// affordances again without needing a second LosingFocus subscription.
        /// </summary>
        private void FocusManager_GettingFocus(object sender, GettingFocusEventArgs e)
        {
            AppTab owningTab = FindOwningTab(e?.NewFocusedElement);
            foreach (var tab in _tabs)
                tab.IsKeyboardFocusWithin = ReferenceEquals(tab, owningTab);
        }

        /// <summary>
        /// Walks the focused element's visual ancestry until the strip itself
        /// is reached. The preferred identity is the ListViewItem container
        /// (<see cref="ItemsControl.ItemFromContainer"/>); the inherited AppTab
        /// DataContext is only a fallback for template children because
        /// DataContext alone cannot prove strip ownership (flyouts and reused
        /// templates may carry the same item outside this visual tree).
        /// </summary>
        private AppTab FindOwningTab(DependencyObject focusedElement)
        {
            if (focusedElement == null || TabStrip == null)
                return null;

            ListViewItem owningContainer = null;
            AppTab dataContextTab = null;
            bool insideTabStrip = false;

            for (DependencyObject current = focusedElement;
                 current != null;
                 current = VisualTreeHelper.GetParent(current))
            {
                if (ReferenceEquals(current, TabStrip))
                {
                    insideTabStrip = true;
                    break;
                }

                if (owningContainer == null && current is ListViewItem item)
                    owningContainer = item;

                if (dataContextTab == null &&
                    current is FrameworkElement frameworkElement &&
                    frameworkElement.DataContext is AppTab tab)
                {
                    dataContextTab = tab;
                }
            }

            if (!insideTabStrip)
                return null;

            if (owningContainer != null &&
                TabStrip.ItemFromContainer(owningContainer) is AppTab containerTab)
            {
                return containerTab;
            }

            return dataContextTab != null && _tabs.Contains(dataContextTab)
                ? dataContextTab
                : null;
        }

        /// <summary>
        /// Gates tab add/delete/reposition motion on
        /// <see cref="WinUiThemeService.ShouldAnimate"/>. Unlike removing
        /// individual children from a live transition collection, assigning a
        /// replacement collection is the documented settable-property path;
        /// the empty collection is the reduced-motion state. Re-applied on
        /// ThemeApplied for the same lifecycle as frame navigation transitions.
        /// </summary>
        private static void ApplyTabStripTransitions(ItemsControl strip)
        {
            if (strip == null)
                return;

            var transitions = new TransitionCollection();
            if (WinUiThemeService.ShouldAnimate)
            {
                transitions.Add(new AddDeleteThemeTransition());
                transitions.Add(new RepositionThemeTransition());
                transitions.Add(new ContentThemeTransition());
            }
            strip.ItemContainerTransitions = transitions;
        }

        // ── Tab strip events ────────────────────────────────────────────────

        private void TabStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_syncingTabSelection)
                return;
            if (TabStrip.SelectedItem is AppTab tab && !ReferenceEquals(tab, _activeTab))
            {
                // Closing/window workflow guards are directional activation
                // gates, not permission for the visual selection to drift.
                // Re-assert the model selection when activation is refused so
                // a later completion starts from a consistent strip state.
                if (!ActivateTab(tab))
                    SyncTabSelection(_activeTab);
            }
        }

        /// <summary>
        /// Recycling lifecycle guard: a container reused for another tab must
        /// not inherit the prior pill's held hover opacity or press scale.
        /// Stopping the retained storyboards first also releases their HoldEnd
        /// ownership before the local reset values are written.
        /// </summary>
        private void TabStrip_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
        {
            if (args?.ItemContainer?.ContentTemplateRoot is not Border pill)
                return;

            if (pill.FindName("TabHoverTint") is UIElement hoverTint)
            {
                StopRetainedStoryboard(_chromeOpacityStoryboards, hoverTint);
                hoverTint.Opacity = 0.0;
            }
            if (pill.RenderTransform is ScaleTransform scale)
            {
                StopRetainedStoryboard(_pillScaleStoryboards, scale);
                scale.ScaleX = 1.0;
                scale.ScaleY = 1.0;
            }
        }

        private void TabStrip_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
        {
#if DEBUG
            // Smoke seam: proves the pointer drag actually became an item drag
            // (DragItemsCompleted only fires if the gesture got this far).
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "opennotes_winui_tabsmoke.log"),
                    $"drag-items-starting count={_tabs.Count}{Environment.NewLine}");
            }
            catch
            {
                // Smoke logging is best-effort only.
            }
#endif
        }

        private void TabStrip_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
        {
            // CanReorderItems reorders the bound ObservableCollection in place,
            // so _tabs already matches the visual order here.
#if DEBUG
            // Smoke seam: lets tools/winui-uia-pointer-smoke.ps1 prove a REAL
            // pointer drag reordered the collection (UIA can't distinguish
            // same-titled tabs).
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "opennotes_winui_tabsmoke.log"),
                    $"drag-items-completed count={_tabs.Count} order={string.Join(":", _tabs.Select(t => t.Id.Substring(0, 6)))} active={_activeTab?.Id?.Substring(0, 6)}{Environment.NewLine}");
            }
            catch
            {
                // Smoke logging is best-effort only.
            }
#endif
        }

        /// <summary>
        /// Horizontal wheel affordance for the overflow lane. WinUI wheel
        /// input does not reliably bubble out of a ListView, so the pill
        /// template AND the strip forward the gesture to the owning scroller;
        /// the same handler also covers the thin exposed lane around it. The
        /// strip has no vertical scroll dimension, so an unmodified wheel
        /// gesture maps onto HorizontalOffset; reduced motion disables the
        /// smooth scroll step.
        /// </summary>
        private void TabStrip_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
        {
            if (TabStripScroller is not ScrollViewer scroller)
                return;

            int wheelDelta = e.GetCurrentPoint(scroller).Properties.MouseWheelDelta;
            if (wheelDelta == 0 || scroller.ScrollableWidth <= 0)
                return;

            double targetOffset = scroller.HorizontalOffset - wheelDelta;
            targetOffset = Math.Max(0, Math.Min(scroller.ScrollableWidth, targetOffset));
            if (Math.Abs(targetOffset - scroller.HorizontalOffset) < 0.1)
                return;

            scroller.ChangeView(
                targetOffset,
                verticalOffset: null,
                zoomFactor: null,
                disableAnimation: !WinUiThemeService.ShouldAnimate);
            e.Handled = true;
        }

        private void TabItem_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            var point = e.GetCurrentPoint(sender as UIElement);
            // Fluent press feedback: subtle 0.97 pill scale on any primary
            // press (does not consume the gesture — ListViewItem drag-
            // reorder still owns the move path).
            if (sender is Border pressedPill &&
                (point.Properties.IsLeftButtonPressed || point.Properties.IsMiddleButtonPressed))
            {
                AnimatePillScale(pressedPill, 0.97);
            }

            // Middle-click to close (WPF border.MouseDown parity).
            if (!point.Properties.IsMiddleButtonPressed || _tabs.Count <= 1)
                return;
            if ((sender as FrameworkElement)?.DataContext is not AppTab tab)
                return;

            e.Handled = true;
            CloseTab(tab);
        }

        private void TabItem_PointerReleased(object sender, PointerRoutedEventArgs e)
            => AnimatePillScale(sender as Border, 1.0);

        private void TabItem_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
            => AnimatePillScale(sender as Border, 1.0);

        private void TabItem_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            // Fluent hover: inactive pills fade in their StateLayer tint and
            // reveal the close button; the ACTIVE pill keeps its surface.
            if (sender is not Border border || border.DataContext is not AppTab tab)
                return;

            tab.IsPointerOver = true;
            if (!ReferenceEquals(tab, _activeTab))
                AnimateChromeOpacity(border.FindName("TabHoverTint") as UIElement, 1.0);
        }

        private void TabItem_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (sender is Border border && border.DataContext is AppTab tab)
            {
                tab.IsPointerOver = false;
                AnimateChromeOpacity(border.FindName("TabHoverTint") as UIElement, 0.0);
                AnimatePillScale(border, 1.0);
                // Defensive re-sync only: nothing writes Background outside
                // the x:Bind anymore (hover paints TabHoverTint, press
                // scales the transform), so this is a no-op in the normal
                // path. Kept because a future direct write/ClearValue would
                // otherwise leave a stale pill — ClearValue in particular
                // nulls it (x:Bind has no BindingExpression to restore).
                border.SetValue(Border.BackgroundProperty, tab.TabBackground);
            }
        }

        /// <summary>
        /// Opacity fade gated by <see cref="WinUiThemeService.ShouldAnimate"/>
        /// + the <c>ThemeAnimationDuration</c> resource — the XAML-side
        /// VisualTransitions stay at fixed ≤200 ms durations (XAML cannot
        /// bind Duration to a resource), so the code-driven fades are the
        /// ones that fully honor Reduce Motion by snapping instantly.
        /// </summary>
        private void AnimateChromeOpacity(UIElement target, double to)
        {
            if (target == null)
                return;

            // Capture the live value first, THEN stop the prior owner: Stop
            // reverts the dependency property to its base value, so skipping
            // the re-pin would make rapid hover/deactivation reversals snap
            // back to zero/one before the replacement animation begins.
            double currentOpacity = target.Opacity;
            StopRetainedStoryboard(_chromeOpacityStoryboards, target);
            target.Opacity = currentOpacity;

            var duration = WinUiThemeService.GetAnimationDuration(TimeSpan.FromMilliseconds(160));
            if (!WinUiThemeService.ShouldAnimate ||
                duration <= TimeSpan.Zero ||
                Math.Abs(currentOpacity - to) < 0.001)
            {
                target.Opacity = to;
                return;
            }
            var animation = new DoubleAnimation
            {
                From = currentOpacity,
                To = to,
                Duration = duration,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                // Opacity is normally optimized as an independent animation;
                // dependent mode keeps the DP live value readable for the
                // interruption handoff above.
                EnableDependentAnimation = true
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Completed += (_, _) =>
            {
                if (!_chromeOpacityStoryboards.TryGetValue(target, out var active) ||
                    !ReferenceEquals(active, storyboard))
                {
                    return;
                }
                _chromeOpacityStoryboards.Remove(target);
                // Release HoldEnd ownership before pinning the exact end
                // value locally; recycled pills then see no stale animation.
                storyboard.Stop();
                target.Opacity = to;
            };
            BeginRetainedStoryboard(_chromeOpacityStoryboards, target, storyboard);
        }

        /// <summary>Stops and forgets the animation currently owning a per-visual property.</summary>
        private static void StopRetainedStoryboard(
            ConditionalWeakTable<DependencyObject, Storyboard> storyboards,
            DependencyObject key)
        {
            if (storyboards == null || key == null)
                return;
            if (storyboards.TryGetValue(key, out var previous))
                previous.Stop();
            storyboards.Remove(key);
        }

        /// <summary>
        /// Retains a storyboard by its animated visual so the next trigger can
        /// stop its HoldEnd. The weak key is the recycled visual itself; the
        /// table does not keep dead containers or their template tree alive.
        /// </summary>
        private static void BeginRetainedStoryboard(
            ConditionalWeakTable<DependencyObject, Storyboard> storyboards,
            DependencyObject key,
            Storyboard storyboard)
        {
            StopRetainedStoryboard(storyboards, key);
            storyboards.Add(key, storyboard);
            try
            {
                storyboard.Begin();
            }
            catch
            {
                storyboards.Remove(key);
                throw;
            }
        }

        /// <summary>
        /// Pill press-scale (~0.97) / restore on the template's
        /// <see cref="ScaleTransform"/> — same Reduce-Motion gating as
        /// <see cref="AnimateChromeOpacity"/>.
        /// </summary>
        private void AnimatePillScale(Border pill, double to)
        {
            if (pill?.RenderTransform is not ScaleTransform scale)
                return;

            // Press/release can arrive faster than the 90ms animation. Capture
            // before Stop (same dependent-animation handoff as hover opacity)
            // so the reverse starts at the visible squish rather than jumping
            // back to the transform's base value.
            double currentX = scale.ScaleX;
            double currentY = scale.ScaleY;
            StopRetainedStoryboard(_pillScaleStoryboards, scale);
            scale.ScaleX = currentX;
            scale.ScaleY = currentY;

            var duration = WinUiThemeService.GetAnimationDuration(TimeSpan.FromMilliseconds(90));
            if (!WinUiThemeService.ShouldAnimate ||
                duration <= TimeSpan.Zero ||
                (Math.Abs(currentX - to) < 0.001 && Math.Abs(currentY - to) < 0.001))
            {
                scale.ScaleX = to;
                scale.ScaleY = to;
                return;
            }
            var storyboard = new Storyboard();
            foreach (var property in new[] { "ScaleX", "ScaleY" })
            {
                var animation = new DoubleAnimation
                {
                    From = property == "ScaleX" ? currentX : currentY,
                    To = to,
                    Duration = duration,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    EnableDependentAnimation = true
                };
                Storyboard.SetTarget(animation, scale);
                Storyboard.SetTargetProperty(animation, property);
                storyboard.Children.Add(animation);
            }
            storyboard.Completed += (_, _) =>
            {
                if (!_pillScaleStoryboards.TryGetValue(scale, out var active) ||
                    !ReferenceEquals(active, storyboard))
                {
                    return;
                }
                _pillScaleStoryboards.Remove(scale);
                storyboard.Stop();
                scale.ScaleX = to;
                scale.ScaleY = to;
            };
            BeginRetainedStoryboard(_pillScaleStoryboards, scale, storyboard);
        }

        private void TabCloseButton_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            // WPF PreviewMouseLeftButtonDown parity: consume the press so the
            // ListView never turns a close click into an activate-then-close.
            var point = e.GetCurrentPoint(sender as UIElement);
            if (!point.Properties.IsLeftButtonPressed)
                return;

            e.Handled = true;
            if (sender is FrameworkElement element && element.DataContext is AppTab tab)
            {
                // Tag the press-target so a trailing Click (if one ever
                // arrives on this same button) cannot re-close a DIFFERENT
                // tab after the ListView recycled the container.
                element.Tag = tab;
                CloseTab(tab);
            }
        }

        private void TabCloseButton_Click(object sender, RoutedEventArgs e)
        {
            // Keyboard activation path (Enter/Space on a focused close button)
            // and a safety net if the press path was skipped. When a press did
            // close a tab, the tag tells us which tab the press targeted —
            // ignore the Click if the container was recycled onto another tab.
            if (sender is not FrameworkElement element || element.DataContext is not AppTab tab)
                return;
            if (element.Tag is AppTab pressedTab)
            {
                element.Tag = null;
                if (!ReferenceEquals(pressedTab, tab))
                    return;
            }
            CloseTab(tab);
        }

        private void NewTab_Click(object sender, RoutedEventArgs e)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;
            AddNewHomeTab(activate: true);
        }

        // ── Navigation (operates on active tab's frame) ─────────────────────

        private void Frame_Navigated(object sender, Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
        {
            if (e.Content is EditorPage navigatedEditor &&
                ReferenceEquals(sender, _activeTab?.Frame))
            {
                // WPF Frame_Navigated parity: a freshly hosted editor on the
                // active tab is host-active; ResumeDocumentInteraction is a
                // no-op for new instances but reopens admission if the same
                // editor ever survives a cancelled navigation.
                navigatedEditor.SetHostActive(true);
                navigatedEditor.ResumeDocumentInteraction();
            }

            if (ReferenceEquals(sender, _activeTab?.Frame))
            {
                UpdateNavButtons();
                UpdateActiveTabInfo();
            }
        }

        private void UpdateNavButtons()
        {
            var frame = ActiveFrame;
            NavBackButton.IsEnabled = frame?.CanGoBack == true;
            NavForwardButton.IsEnabled = frame?.CanGoForward == true;
        }

        private async void NavBack_Click(object sender, RoutedEventArgs e)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;

            _navigationWorkflowActive = true;
            try
            {
                using var timeout = new CancellationTokenSource(CloseWorkflowTimeout);
                EditorPage preparedEditor = ActiveFrame?.Content as EditorPage;
                bool wasDirty = preparedEditor?.IsDirty == true;
                // WinUI destroys the outgoing page (NavigationCacheMode is
                // disabled), so the prepare/save barrier is required even
                // though the WPF journal kept the editor alive.
                bool navigated = await NavigationCloseCoordinator.TryNavigateBackAsync(
                    () => preparedEditor == null
                        ? Task.FromResult(true)
                        : preparedEditor.PrepareForNavigationAsync(timeout.Token),
                    () => ActiveFrame?.CanGoBack == true,
                    () => preparedEditor?.CancelClosePreparation(),
                    () =>
                    {
                        if (ActiveFrame?.Content is EditorPage currentEditor)
                            currentEditor.SetHostActive(false);
                        ActiveFrame?.GoBack(GetNavigationTransitionInfo(drillIn: false));
                        return Task.CompletedTask;
                    });
                if (navigated && wasDirty)
                    ShowToast(LocalizationService.Get("Main.FileAutoSaved"));
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "", 3500);
                if (ActiveFrame?.Content is EditorPage editor)
                    editor.CancelClosePreparation();
            }
            finally
            {
                _navigationWorkflowActive = false;
            }
        }

        private async void NavForward_Click(object sender, RoutedEventArgs e)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;
            if (ActiveFrame?.CanGoForward != true)
                return;

            _navigationWorkflowActive = true;
            try
            {
                // The outgoing editor is destroyed on navigation — persist
                // its newest generation first (see NavBack_Click).
                if (ActiveFrame?.Content is EditorPage editor)
                {
                    using var timeout = new CancellationTokenSource(CloseWorkflowTimeout);
                    bool wasDirty = editor.IsDirty;
                    if (!await editor.PrepareForNavigationAsync(timeout.Token))
                        return;
                    if (wasDirty)
                        ShowToast(LocalizationService.Get("Main.FileAutoSaved"));
                    editor.SetHostActive(false);
                }
                // GoForward has no transition-info overload (GoBack does) —
                // the frame's ContentTransitions supplies the entrance, or
                // stays empty under reduced motion.
                ActiveFrame.GoForward();
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "", 3500);
                if (ActiveFrame?.Content is EditorPage editor)
                    editor.CancelClosePreparation();
            }
            finally
            {
                _navigationWorkflowActive = false;
            }
        }

        private async void NavHome_Click(object sender, RoutedEventArgs e)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0 || ActiveFrame == null)
                return;

            _navigationWorkflowActive = true;
            try
            {
                if (ActiveFrame.Content is EditorPage editor)
                {
                    using var timeout = new CancellationTokenSource(CloseWorkflowTimeout);
                    bool wasDirty = editor.IsDirty;
                    if (!await editor.PrepareForNavigationAsync(timeout.Token))
                        return;
                    if (wasDirty)
                        ShowToast(LocalizationService.Get("Main.FileAutoSaved"));
                    editor.SetHostActive(false);
                }
                ActiveFrame.Navigate(typeof(HomePage), null, GetNavigationTransitionInfo(drillIn: false));
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "", 3500);
                if (ActiveFrame?.Content is EditorPage failedEditor)
                    failedEditor.CancelClosePreparation();
            }
            finally
            {
                _navigationWorkflowActive = false;
            }
        }

        private void UpdateActiveTabInfo()
        {
            if (_activeTab == null)
                return;
            if (ActiveFrame?.Content is HomePage)
            {
                _activeTab.Title = GetHomeTabTitle();
                _activeTab.Icon = "Home";
                _activeTab.FilePath = null;
            }
            else if (ActiveFrame?.Content is EditorPage editorPage)
            {
                var pdfPath = editorPage.CurrentPdfPath;
                if (!string.IsNullOrWhiteSpace(pdfPath))
                {
                    _activeTab.Title = Path.GetFileNameWithoutExtension(pdfPath);
                    _activeTab.Icon = "FileText";
                    _activeTab.FilePath = pdfPath;
                }
            }
            UpdateToolbarForActivePage();
        }

        // ── Home toolbar (WPF title-bar cluster port) ──────────────────────

        /// <summary>
        /// SearchBox + SelectButton + SortButton live on Home only — the
        /// cluster collapses on editor tabs (WPF showed the cluster but the
        /// buttons are no-ops off-Home; collapsing keeps the chrome honest).
        /// </summary>
        private void UpdateToolbarForActivePage()
        {
            if (HomeToolbarPanel != null)
                HomeToolbarPanel.Visibility =
                    ActiveFrame?.Content is HomePage ? Visibility.Visible : Visibility.Collapsed;
            RefreshSelectButtonVisualState();
        }

        private HomePage GetActiveHomePage() => ActiveFrame?.Content as HomePage;

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            GetActiveHomePage()?.Filter(SearchBox?.Text ?? string.Empty);
        }

        /// <summary>
        /// Clears the library search box — the empty-state "Clear search"
        /// CTA routes here so the filter text and the chrome stay in sync
        /// (TextChanged re-filters the tiles on the way out).
        /// </summary>
        internal void ClearHomeSearch()
        {
            if (SearchBox != null && !string.IsNullOrEmpty(SearchBox.Text))
                SearchBox.Text = string.Empty;
        }

        /// <summary>
        /// Fluent accent underline/hairline while the search box has focus —
        /// the custom search chrome replaces the stock TextBox template, so
        /// the focus ring is painted here instead.
        /// </summary>
        private void UpdateSearchBoxBorder()
        {
            if (SearchBoxBorder == null)
                return;

            bool focused = SearchBox?.FocusState is FocusState.Programmatic
                or FocusState.Pointer
                or FocusState.Keyboard;
            SearchBoxBorder.BorderBrush = focused
                ? ResolveThemeBrush("ThemeAccentBrush", "#2563EB")
                : ResolveThemeBrush("ThemeBorderBrush", "#D1D5DB");
        }

        private void SearchBox_GotFocus(object sender, RoutedEventArgs e) => UpdateSearchBoxBorder();

        private void SearchBox_LostFocus(object sender, RoutedEventArgs e) => UpdateSearchBoxBorder();

        private void SortByName_Click(object sender, RoutedEventArgs e)
        {
            GetActiveHomePage()?.SortByName();
        }

        private void SortByDate_Click(object sender, RoutedEventArgs e)
        {
            GetActiveHomePage()?.SortByDate();
        }

        private void SelectButton_Click(object sender, RoutedEventArgs e)
        {
            var homePage = GetActiveHomePage();
            if (homePage == null)
            {
                // The editor selection-mode branch lands with the Task 6
                // editor port — WPF's EditorPage.IsSelectionMode counterpart.
                return;
            }

            homePage.ToggleSelectionMode();
            ShowToast(homePage.IsSelectionMode
                ? LocalizationService.Get("Main.SelectionEnabled")
                : LocalizationService.Get("Main.SelectionDisabled"), "\uE762");
            RefreshSelectButtonVisualState();
        }

        /// <summary>
        /// Active-state pill on SelectButton — the WinUI stand-in for the WPF
        /// <c>SelectToolbarButtonStyle</c> DataTrigger on IsSelectionMode.
        /// Foregrounds are set on the inner icon/label explicitly so the
        /// accent color lands regardless of the NavButtonStyle hover setters.
        /// </summary>
        public void RefreshSelectButtonVisualState()
        {
            if (SelectButton == null)
                return;

            bool isActive = GetActiveHomePage()?.IsSelectionMode == true;
            SelectButton.Background = isActive
                ? ResolveThemeBrush("ThemeSelectionBrush", "#DBEAFE")
                : new SolidColorBrush(Colors.Transparent);
            var foreground = isActive
                ? ResolveThemeBrush("ThemeAccentBrush", "#2563EB")
                : ResolveThemeBrush("ThemeSubtleForegroundBrush", "#4B5563");
            if (SelectButtonIcon != null)
                SelectButtonIcon.Stroke = foreground;
            if (SelectButtonLabel != null)
                SelectButtonLabel.Foreground = foreground;
        }

        // ── Toast (WPF ShowToast parity) ───────────────────────────────────

        /// <summary>
        /// Transient overlay toast — same contract as the WPF version:
        /// a Lucide icon name OR a raw Segoe MDL2 glyph string (LucideIcon's
        /// LegacyKinds table resolves the latter), ~2.2 s hold, fade+rise in
        /// and fade out on the border. A new toast cancels the pending
        /// dismissal — and stops the in-flight storyboard — of the previous
        /// one, so rapid back-to-back toasts never fight or get stuck.
        /// </summary>
        public void ShowToast(string message, string iconGlyph = null, int durationMs = 2200)
        {
            if (ToastBorder == null || ToastText == null || ToastIcon == null)
                return;

            _toastCts?.Cancel();
            _toastCts?.Dispose();
            var cts = new CancellationTokenSource();
            _toastCts = cts;

            // Stop the retained storyboard before re-seeding — a HoldEnd
            // opacity would otherwise outrank the local sets below and
            // freeze the re-shown toast at its faded-out value.
            _toastStoryboard?.Stop();

            string toastMessage = message ?? string.Empty;
            bool wasVisible = ToastBorder.Visibility == Visibility.Visible;
            bool sameText = string.Equals(ToastText.Text, toastMessage, StringComparison.Ordinal);

            // UIA live regions do not reliably announce a text mutation that
            // happens while the owning subtree is collapsed, and assigning the
            // same string is no mutation at all. Clear stale identical text
            // while still collapsed, make the toast visible FIRST, then update
            // ToastText. A repeat shown over an already-visible toast takes a
            // one-tick empty→message transition so the announcement is real.
            if (!wasVisible && sameText)
                ToastText.Text = string.Empty;

            ToastBorder.Visibility = Visibility.Visible;
            ToastIcon.Kind = NormalizeToastIconKind(iconGlyph);

            if (wasVisible && sameText && toastMessage.Length > 0)
            {
                ToastText.Text = string.Empty;
                var announcementCts = cts;
                if (!DispatcherQueue.TryEnqueue(
                        Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
                        () =>
                        {
                            if (!announcementCts.IsCancellationRequested &&
                                ReferenceEquals(_toastCts, announcementCts))
                            {
                                ToastText.Text = toastMessage;
                            }
                        }))
                {
                    ToastText.Text = toastMessage;
                }
            }
            else
            {
                ToastText.Text = toastMessage;
            }

            var fadeIn = WinUiThemeService.GetAnimationDuration(TimeSpan.FromMilliseconds(140));
            var fadeOut = WinUiThemeService.GetAnimationDuration(TimeSpan.FromMilliseconds(200));
            if (!WinUiThemeService.ShouldAnimate || fadeIn == TimeSpan.Zero)
            {
                ToastBorder.Opacity = 1.0;
                if (ToastRiseTransform != null)
                    ToastRiseTransform.Y = 0;
            }
            else
            {
                AnimateToastIn(fadeIn);
            }

            _ = DismissToastAfterDelayAsync(cts, durationMs, fadeOut);
        }

        private async Task DismissToastAfterDelayAsync(CancellationTokenSource cts, int durationMs, TimeSpan fadeOut)
        {
            try
            {
                await Task.Delay(durationMs, cts.Token);
            }
            catch (TaskCanceledException)
            {
                return;
            }

            // A superseding toast re-showed the border while this delay ran.
            if (cts.IsCancellationRequested)
                return;

            if (!WinUiThemeService.ShouldAnimate || fadeOut == TimeSpan.Zero)
            {
                // A completed HoldEnd fade-in still owns Opacity — the local
                // 0.0 set would lose to it. Same retained-storyboard stop as
                // the ShowToast re-seed path.
                _toastStoryboard?.Stop();
                ToastBorder.Opacity = 0.0;
                ToastBorder.Visibility = Visibility.Collapsed;
            }
            else
            {
                AnimateToastOut(fadeOut, cts);
            }
        }

        /// <summary>Fade + 6px rise-in; the retained storyboard is stopped by the next show.</summary>
        private void AnimateToastIn(TimeSpan duration)
        {
            if (ToastRiseTransform != null)
                ToastRiseTransform.Y = 6;

            var storyboard = new Storyboard();
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

            var fade = new DoubleAnimation { To = 1.0, Duration = duration, EasingFunction = ease };
            Storyboard.SetTarget(fade, ToastBorder);
            Storyboard.SetTargetProperty(fade, nameof(UIElement.Opacity));
            storyboard.Children.Add(fade);

            if (ToastRiseTransform != null)
            {
                var rise = new DoubleAnimation { To = 0.0, Duration = duration, EasingFunction = ease };
                Storyboard.SetTarget(rise, ToastRiseTransform);
                Storyboard.SetTargetProperty(rise, nameof(TranslateTransform.Y));
                storyboard.Children.Add(rise);
            }

            _toastStoryboard = storyboard;
            storyboard.Begin();
        }

        /// <summary>Fade-out; collapses the border on completion unless a newer toast superseded it.</summary>
        private void AnimateToastOut(TimeSpan duration, CancellationTokenSource cts)
        {
            var animation = new DoubleAnimation
            {
                To = 0.0,
                Duration = duration,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            Storyboard.SetTarget(animation, ToastBorder);
            Storyboard.SetTargetProperty(animation, nameof(UIElement.Opacity));
            var storyboard = new Storyboard();
            storyboard.Children.Add(animation);
            storyboard.Completed += (_, _) =>
            {
                // Only collapse when this fade belongs to the live toast —
                // a cancelled cts means a newer ShowToast already re-showed.
                if (cts.IsCancellationRequested)
                    return;
                // Opacity can be composition-owned at completion, so do not
                // gate collapse on reading 0.0 back from the DP. Release the
                // HoldEnd, pin the end state, then hide the live-region
                // subtree deterministically.
                storyboard.Stop();
                if (ToastBorder != null)
                {
                    ToastBorder.Opacity = 0.0;
                    ToastBorder.Visibility = Visibility.Collapsed;
                }
            };
            // Stop the still-HoldEnd fade-in before reassigning the field —
            // an orphaned fade-in keeps owning ToastBorder.Opacity against
            // this fade-out and accumulates one live storyboard per toast
            // (the ShowToast re-seed path already stops it the same way).
            _toastStoryboard?.Stop();
            _toastStoryboard = storyboard;
            storyboard.Begin();
        }

        /// <summary>
        /// HomePage toasts pass Lucide icon names (WPF parity) or raw Segoe
        /// MDL2 glyph strings — LucideIcon's LegacyKinds table resolves the
        /// glyphs to kinds; anything unrecognized lands on the neutral
        /// Circle glyph. Null/empty keeps the Check default.
        /// </summary>
        private static string NormalizeToastIconKind(string icon) =>
            string.IsNullOrWhiteSpace(icon) ? "Check" : icon;

        // ── Editor navigation + rename flow (WPF ports) ────────────────────

        /// <summary>
        /// Opens <paramref name="filePath"/> in the active tab — WPF parity:
        /// promote in recents, retitle the tab, then navigate its Frame to
        /// the editor. A normalized path already open in any tab activates
        /// that tab instead, so no duplicate owner is created. T9: the
        /// outgoing editor is destroyed by the navigation (no journal-resident
        /// pages), so a dirty document is persisted through the same prepare
        /// barrier as Back/Home first.
        /// </summary>
        public async void NavigateActiveTabToFile(string filePath)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0 ||
                string.IsNullOrWhiteSpace(filePath) || _activeTab == null)
                return;

            // Home/library open gestures share the same duplicate contract:
            // an already-open normalized path activates its existing tab.
            // Since the current tab is not being replaced in that branch, its
            // outgoing editor does not need the navigation save barrier here.
            if (TryReuseAlreadyOpenFileTab(filePath))
                return;

            _navigationWorkflowActive = true;
            try
            {
                if (ActiveFrame?.Content is EditorPage editor)
                {
                    using var timeout = new CancellationTokenSource(CloseWorkflowTimeout);
                    bool wasDirty = editor.IsDirty;
                    if (!await editor.PrepareForNavigationAsync(timeout.Token))
                        return;
                    if (wasDirty)
                        ShowToast(LocalizationService.Get("Main.FileAutoSaved"));
                    editor.SetHostActive(false);
                }

                RecentFilesService.AddOrPromote(filePath);
                _activeTab.Title = Path.GetFileNameWithoutExtension(filePath);
                _activeTab.Icon = "FileText";
                _activeTab.FilePath = filePath;
                ActiveFrame?.Navigate(typeof(EditorPage), filePath, GetNavigationTransitionInfo(drillIn: true));
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "", 3500);
                if (ActiveFrame?.Content is EditorPage editor)
                    editor.CancelClosePreparation();
            }
            finally
            {
                _navigationWorkflowActive = false;
            }
        }

        /// <summary>
        /// Library-rename flow: retitle/repath every tab whose file moved so
        /// the tab strip and the open editor track the new path (WPF
        /// <c>HandleFilePathChanged</c> parity).
        /// </summary>
        public void HandleFilePathChanged(string oldPath, string newPath)
        {
            if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
                return;

            foreach (var tab in _tabs)
            {
                if (string.IsNullOrWhiteSpace(tab.FilePath) ||
                    !string.Equals(tab.FilePath, oldPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                tab.FilePath = newPath;
                tab.Title = Path.GetFileNameWithoutExtension(newPath);
                tab.Icon = "FileText";
                if (tab.Frame?.Content is EditorPage editor)
                    editor.UpdateCurrentPdfPath(newPath);
            }

            UpdateActiveTabInfo();
        }

        /// <summary>
        /// WPF <c>OpenFileInNewTab</c>: drop-onto-window and future "open
        /// externally" flows create a file tab rather than hijacking the
        /// active one. A normalized path that is already open activates that
        /// existing tab instead of creating a duplicate document owner.
        /// </summary>
        public void OpenFileInNewTab(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return;
            // Workflow gate (WPF parity): refuse new tabs while a
            // close/navigation workflow owns the editor lifecycle.
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;

            // Drop and external-open entry points funnel here; an existing
            // normalized path is activated rather than duplicated (recents
            // promotion is part of the shared reuse claim).
            if (TryReuseAlreadyOpenFileTab(filePath))
                return;

            RecentFilesService.AddOrPromote(filePath);
            CreateAndInsertTab(
                filePath: filePath,
                title: null,
                icon: null,
                activate: true,
                insertionIndex: _tabs.Count);
        }

        // ── Frame navigation transitions (T12-C Fluent motion) ──────────

        /// <summary>
        /// Per-tab <see cref="Frame.ContentTransitions"/> gate: a
        /// <see cref="NavigationThemeTransition"/> executing the caller's
        /// <see cref="NavigationTransitionInfo"/> covers Navigate/GoBack/
        /// GoForward uniformly; under reduced motion or high contrast the
        /// collection stays EMPTY so no transition can ever play (the built-
        /// in default frame transition is realized through exactly this
        /// mechanism). Re-applied on ThemeApplied because ReduceMotion is
        /// recomputed per <see cref="WinUiThemeService.Apply"/>.
        /// </summary>
        private static void ApplyNavigationTransitions(Frame frame)
        {
            if (frame == null)
                return;

            var transitions = new TransitionCollection();
            if (WinUiThemeService.ShouldAnimate)
            {
                transitions.Add(new NavigationThemeTransition
                {
                    DefaultNavigationTransitionInfo = new EntranceNavigationTransitionInfo()
                });
            }
            frame.ContentTransitions = transitions;
        }

        /// <summary>
        /// Picks the per-navigation transition: entrance for home/back/
        /// forward, drill-in for home → editor (the Fluent "open a detail"
        /// motif), explicit suppress under reduced motion so every call site
        /// stays instant regardless of the frame's ContentTransitions state.
        /// </summary>
        private static NavigationTransitionInfo GetNavigationTransitionInfo(bool drillIn)
        {
            if (!WinUiThemeService.ShouldAnimate)
                return new SuppressNavigationTransitionInfo();
            return drillIn
                ? (NavigationTransitionInfo)new DrillInNavigationTransitionInfo()
                : new EntranceNavigationTransitionInfo();
        }

        // ── Window-level file drop (WPF Window_Drop parity) ────────────────
        // When the Home page is active it owns file drops on its own surface
        // (WPF ShouldDeferWindowFileDrop); on non-Home pages the window
        // imports each dropped file and opens it in a NEW tab. WinUI drag
        // events bubble: HomePage's root Grid marks accepted drops handled,
        // so these handlers only ever see drops HomePage declined or drops
        // that land while a non-Home page is active.
        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (GetActiveHomePage() != null)
                return;

            e.AcceptedOperation = HomePageDragDropHelper.HasStorageItems(e.DataView)
                ? DataPackageOperation.Copy
                : DataPackageOperation.None;
            e.Handled = true;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (GetActiveHomePage() != null)
                return;
            // Workflow gate: a drop that arrives while a close/navigation
            // workflow owns the lifecycle is refused — OpenFileInNewTab is
            // gated anyway, and the conversion work would be wasted.
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;

            var deferral = e.GetDeferral();
            string[] paths;
            try
            {
                paths = await HomePageDragDropHelper.GetDroppedImportablePathsAsync(e.DataView);
            }
            catch (Exception ex)
            {
                // async-void: the deferral must still complete (finally
                // runs on return) and nothing may escape.
                System.Diagnostics.Debug.WriteLine($"[MainWindow] Drop path collection failed: {ex}");
                return;
            }
            finally
            {
                deferral.Complete();
            }

            if (paths.Length == 0)
                return;

            try
            {
                foreach (var path in paths)
                {
                    var pdfPath = await TryImportDroppedDocumentAsync(path);
                    if (!string.IsNullOrWhiteSpace(pdfPath))
                        OpenFileInNewTab(pdfPath);
                }
                e.Handled = true;
            }
            catch (Exception ex)
            {
                // async-void last-resort guard: no App.UnhandledException
                // backstop exists, so nothing may escape.
                System.Diagnostics.Debug.WriteLine($"[MainWindow] Drop processing failed: {ex}");
            }
        }

        /// <summary>WPF <c>TryImportDroppedDocumentAsync</c>: PDFs pass
        /// through untouched; Word docs convert to a sibling PDF first.</summary>
        private async Task<string> TryImportDroppedDocumentAsync(string path)
        {
            if (WordDocumentImport.IsPdfPath(path))
                return path;
            if (!WordDocumentImport.IsWordPath(path))
                return null;

            ShowToast(LocalizationService.Get("Home.ConvertingWord"), "");
            // WPF swapped in a wait cursor via Mouse.OverrideCursor; WinUI's
            // only cursor hook is UIElement.ProtectedCursor — protected, so a
            // Window can't reach it on RootGrid. The toast carries the
            // progress signal instead.
            try
            {
                return await WordToPdfConverter.Default.ImportAsync(path);
            }
            catch (WordConverterNotFoundException)
            {
                await WinUiDialogService.ShowErrorAsync(
                    RootGrid?.XamlRoot,
                    LocalizationService.Get("Common.Error"),
                    LocalizationService.Get("Home.WordConverterMissing"));
                return null;
            }
            catch (Exception ex)
            {
                await WinUiDialogService.ShowErrorAsync(
                    RootGrid?.XamlRoot,
                    LocalizationService.Get("Common.Error"),
                    LocalizationService.Format("Home.WordConvertFailed", Path.GetFileName(path), ex.Message));
                return null;
            }
        }

        // ── More menu: settings + updates + about (WPF ports) ──────────────

        private async void Settings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await OpenSettingsDialogAsync();
            }
            catch (Exception ex)
            {
                // async-void menu handler: no App.UnhandledException backstop.
                Debug.WriteLine($"[MainWindow] Settings dialog faulted: {ex}");
            }
        }

        /// <summary>
        /// WPF <c>PreviewSettings</c> parity: pushes a staged settings
        /// snapshot live — language, theme/backdrop and every open editor's
        /// tool state — without persisting. The settings dialog calls this on
        /// each control change and again with the original snapshot when it
        /// closes unconfirmed.
        /// </summary>
        public void PreviewSettings(AppSettings settings)
        {
            if (settings == null)
                return;
            LocalizationService.ApplyLanguage(settings.Language);
            WinUiThemeService.Apply(settings.Theme, workspaceBackdrop: settings.WorkspaceBackdrop);
            foreach (var editor in _tabs
                .Select(tab => tab?.Frame?.Content)
                .OfType<EditorPage>())
            {
                try
                {
                    editor.ApplySettings(settings);
                }
                catch (Exception ex)
                {
                    // One faulting editor must not fault the preview for the
                    // remaining tabs (or escape into the dialog's handlers).
                    Debug.WriteLine($"[MainWindow] PreviewSettings editor apply faulted: {ex}");
                }
            }
        }

        /// <summary>WPF <c>ApplySettings</c> parity: persist → live-apply.</summary>
        private void ApplySettings(AppSettings settings)
        {
            var savedSettings = AppSettingsService.Save(settings);
            PreviewSettings(savedSettings);
        }

        /// <summary>
        /// WPF <c>OpenSettingsDialog</c> parity — the WPF borderless
        /// <c>SettingsWindow</c> becomes a gated <see cref="SettingsDialog"/>
        /// (ContentDialog); confirm persists + toasts, cancel/dismiss was
        /// already reverted by the dialog's Closed handler and the final
        /// <see cref="PreviewSettings"/> keeps the post-cancel restore
        /// ordering identical to WPF.
        /// </summary>
        private async Task OpenSettingsDialogAsync()
        {
            var xamlRoot = RootGrid?.XamlRoot;
            if (xamlRoot == null)
                return;

            var originalSettings = AppSettingsService.Load();
            var dialog = new SettingsDialog(originalSettings) { XamlRoot = xamlRoot };
            await WinUiDialogService.RunUnderDialogGateAsync(
                () => dialog.ShowAsync().AsTask());

            if (dialog.SelectedSettings != null)
            {
                ApplySettings(dialog.SelectedSettings);
                ShowToast(LocalizationService.Get("Main.SettingsSaved"), "");
                return;
            }

            PreviewSettings(originalSettings);
        }

        private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
            => await CheckForUpdatesAsync(interactive: true);

        private async Task CheckForUpdatesAsync(bool interactive)
        {
            if (_isUpdateCheckInProgress || _windowCloseWorkflowActive)
                return;

            _isUpdateCheckInProgress = true;
            if (CheckForUpdatesMenuItem != null)
            {
                CheckForUpdatesMenuItem.IsEnabled = false;
                CheckForUpdatesMenuItem.Text = LocalizationService.Get("Main.CheckingForUpdates");
            }

            var requestCts = new CancellationTokenSource();
            _updateCheckCts = requestCts;
            try
            {
                Version installedVersion = typeof(App).Assembly.GetName().Version
                    ?? Version.Parse(ProductInfo.Version);
                UpdateCheckResult result = await _updateCheckService.CheckAsync(installedVersion, requestCts.Token);
                if (requestCts.IsCancellationRequested || _windowCloseWorkflowActive)
                    return;

                if (!interactive)
                {
                    if (result.IsUpdateAvailable && _lastNotifiedUpdate != result.LatestVersion)
                    {
                        _lastNotifiedUpdate = result.LatestVersion;
                        ShowToast(LocalizationService.Get("Main.UpdateAvailableTitle"), durationMs: 5500);
                    }
                    return;
                }

                string installedDisplay = FormatDisplayVersion(result.InstalledVersion);
                var xamlRoot = RootGrid?.XamlRoot;

                if (!result.IsUpdateAvailable)
                {
                    await WinUiDialogService.ShowInfoAsync(
                        xamlRoot,
                        LocalizationService.Get("Main.UpToDateTitle"),
                        string.Format(LocalizationService.CurrentCulture,
                            LocalizationService.Get("Main.UpToDateMessage"), installedDisplay));
                    return;
                }

                bool canInstall = result.Installer != null && UpdateCheckService.IsInstalledCopy();
                string updateMessage = LocalizationService.Format("Main.UpdateAvailableMessage",
                    installedDisplay, FormatDisplayVersion(result.LatestVersion));
                if (canInstall)
                    updateMessage += "\n\n" + LocalizationService.Get("Main.UpdateInstallerMessage");
                bool? openRelease = await WinUiDialogService.ShowDialogAsync(
                    xamlRoot,
                    LocalizationService.Get("Main.UpdateAvailableTitle"),
                    updateMessage,
                    LocalizationService.Get("Common.Cancel"),
                    canInstall ? LocalizationService.Get("Main.InstallUpdate") : LocalizationService.Get("Main.ViewRelease"));
                if (openRelease == true && !requestCts.IsCancellationRequested && !_windowCloseWorkflowActive)
                {
                    if (canInstall)
                    {
                        await InstallUpdateAsync(result, requestCts.Token);
                        return;
                    }
                    try
                    {
                        OpenTrustedReleasePage(result.ReleaseUri);
                    }
                    catch (UpdateCheckException)
                    {
                        throw; // untrusted release URI — still a check failure
                    }
                    catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
                    {
                        // The update CHECK succeeded — Process.Start found no
                        // browser/association for the release page.
                        Debug.WriteLine($"[MainWindow] Release page launch failed: {ex}");
                        await WinUiDialogService.ShowErrorAsync(
                            xamlRoot,
                            LocalizationService.Get("Common.Error"),
                            LocalizationService.Get("Main.OpenReleaseFailed"));
                    }
                }
            }
            catch (OperationCanceledException) when (requestCts.IsCancellationRequested)
            {
                // Window closed mid-check — nothing to report.
            }
            catch (Exception ex) when (ex is UpdateCheckException or Win32Exception)
            {
                if (!interactive || requestCts.IsCancellationRequested || _windowCloseWorkflowActive)
                    return;
                await WinUiDialogService.ShowErrorAsync(
                    RootGrid?.XamlRoot,
                    LocalizationService.Get("Main.UpdateCheckFailedTitle"),
                    GetUpdateCheckFailureMessage(ex));
            }
            catch (Exception ex)
            {
                // async-void last-resort guard: an unexpected failure must
                // not escape (no App.UnhandledException backstop). Surface
                // the generic update-check error where the dialog allows.
                System.Diagnostics.Debug.WriteLine($"[MainWindow] Update check faulted: {ex}");
                if (!interactive || requestCts.IsCancellationRequested || _windowCloseWorkflowActive)
                    return;
                try
                {
                    await WinUiDialogService.ShowErrorAsync(
                        RootGrid?.XamlRoot,
                        LocalizationService.Get("Main.UpdateCheckFailedTitle"),
                        ex.Message);
                }
                catch (Exception dialogEx)
                {
                    System.Diagnostics.Debug.WriteLine($"[MainWindow] Update-check error dialog faulted: {dialogEx}");
                }
            }
            finally
            {
                requestCts.Dispose();
                if (ReferenceEquals(_updateCheckCts, requestCts))
                    _updateCheckCts = null;
                _isUpdateCheckInProgress = false;
                if (CheckForUpdatesMenuItem != null)
                {
                    CheckForUpdatesMenuItem.IsEnabled = true;
                    CheckForUpdatesMenuItem.Text = _lastNotifiedUpdate == null
                        ? LocalizationService.Get("Main.CheckForUpdates")
                        : LocalizationService.Get("Main.UpdateAvailableTitle");
                }
            }
        }

        private async Task InstallUpdateAsync(UpdateCheckResult result, CancellationToken cancellationToken)
        {
            CheckForUpdatesMenuItem.Text = LocalizationService.Get("Main.DownloadingUpdate");
            ShowToast(LocalizationService.Get("Main.DownloadingUpdate"), durationMs: 4500);
            try
            {
                string installer = await _updateCheckService.DownloadInstallerAsync(result, cancellationToken);
                if (cancellationToken.IsCancellationRequested || _windowCloseWorkflowActive)
                    File.Delete(installer);
                else
                    UpdateCheckService.LaunchInstaller(installer);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested && !_windowCloseWorkflowActive)
            {
                Debug.WriteLine(ex);
                await WinUiDialogService.ShowErrorAsync(RootGrid?.XamlRoot, LocalizationService.Get("Common.Error"),
                    LocalizationService.Get("Main.UpdateInstallFailed"));
            }
        }

        private static string FormatDisplayVersion(Version version)
        {
            if (version == null)
                return "0.0.0";
            return version.Revision > 0 ? version.ToString(4) : version.ToString(3);
        }

        private static string GetUpdateCheckFailureMessage(Exception ex)
        {
            if (ex is UpdateCheckException update)
            {
                return update.Kind switch
                {
                    UpdateCheckFailureKind.Network => LocalizationService.Get("Main.UpdateCheckFailedNetwork"),
                    UpdateCheckFailureKind.Timeout => LocalizationService.Get("Main.UpdateCheckFailedTimeout"),
                    UpdateCheckFailureKind.HttpStatus => LocalizationService.Get("Main.UpdateCheckFailedHttp"),
                    UpdateCheckFailureKind.InvalidResponse => LocalizationService.Get("Main.UpdateCheckFailedInvalid"),
                    _ => LocalizationService.Get("Main.UpdateCheckFailedMessage")
                };
            }

            return LocalizationService.Get("Main.UpdateCheckFailedMessage");
        }

        private static void OpenTrustedReleasePage(Uri releaseUri)
        {
            if (!UpdateCheckService.IsTrustedReleaseUri(releaseUri))
            {
                throw new UpdateCheckException(
                    UpdateCheckFailureKind.InvalidResponse,
                    "The release URL is not trusted.");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = releaseUri.AbsoluteUri,
                UseShellExecute = true
            });
        }

        private async void About_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await WinUiDialogService.ShowInfoAsync(
                    RootGrid?.XamlRoot,
                    LocalizationService.Get("Main.AboutTitle"),
                    LocalizationService.Get("Main.AboutMessage"));
            }
            catch (System.Exception ex)
            {
                // async-void click handler: no App.UnhandledException backstop.
                System.Diagnostics.Debug.WriteLine($"[MainWindow] About faulted: {ex}");
            }
        }

        // ── Keyboard shortcuts (WPF MainWindow_KeyDown parity) ──────────────

        private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control);
            if (!ctrl.HasFlag(CoreVirtualKeyStates.Down))
                return;

            // Alt disqualifies every shell chord below — none of them may
            // engage, and none may be owned: Ctrl+Alt+Tab is the Windows
            // persistent task switcher, and on AltGr layouts AltGr IS
            // Ctrl+Alt, so AltGr+T/W/F/Tab keypresses are text input or
            // system input the focused control/OS must still receive.
            // Returning before any e.Handled assignment lets the keypress
            // tunnel on untouched instead of being eaten as a tab action.
            var alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu);
            if (alt.HasFlag(CoreVirtualKeyStates.Down))
                return;

            var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift);
            bool shiftDown = shift.HasFlag(CoreVirtualKeyStates.Down);
            if (e.Key == VirtualKey.T && shiftDown)
            {
                // The shell owns this chord whenever the branch matches —
                // even while a workflow gate refuses the action — so the
                // keypress can never leak into the focused control as stray
                // input mid-close/navigation (Ctrl+W parity below).
                e.Handled = true;
                if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                    return;
                ReopenLastClosedTab();
            }
            else if (e.Key == VirtualKey.T)
            {
                // Same shell-ownership rule: the creation gate refuses the
                // action, not the chord.
                e.Handled = true;
                if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                    return;
                AddNewHomeTab(activate: true);
            }
            else if (e.Key == VirtualKey.W && _tabs.Count > 0)
            {
                CloseTab(_activeTab);
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.F && ActiveFrame?.Content is EditorPage editor)
            {
                // Ctrl+F must reach the editor regardless of which chrome
                // element currently holds focus (the WPF shell treats it as a
                // window-level accelerator).
                editor.OpenSearchPanel();
                e.Handled = true;
            }
            else if (e.Key == VirtualKey.Tab && _tabs.Count > 1)
            {
                // Window/navigation workflows still suppress cycling. A tab
                // close suppresses only ITS OWN editor, so the strip can keep
                // cycling through unrelated live tabs while skipping pills
                // whose release is in flight. The shell owns the chord in
                // every branch outcome — the workflow gate AND a ring-walk
                // that finds no activatable candidate included — so Ctrl+Tab
                // never falls through to the focused control as a literal
                // focus navigation while the shell is mid-workflow.
                e.Handled = true;
                if (_windowCloseWorkflowActive || _navigationWorkflowActive)
                    return;
                int currentIndex = Math.Max(0, _tabs.IndexOf(_activeTab));
                bool backwards = shiftDown;
                int direction = backwards ? -1 : 1;
                for (int step = 1; step <= _tabs.Count; step++)
                {
                    int nextIndex = (currentIndex + direction * step + _tabs.Count * step) % _tabs.Count;
                    var candidate = _tabs[nextIndex];
                    if (_tabCloseWorkflows.Contains(candidate))
                        continue;
                    if (ActivateTab(candidate))
                        return;
                }
            }
        }

        // ── Helpers ─────────────────────────────────────────────────────────

        private string GetHomeTabTitle() => LocalizationService.Get("Main.HomeTabTitle");

        private static Brush ResolveThemeBrush(string key, string fallbackHex)
        {
            if (Application.Current?.Resources?.TryGetValue(key, out var value) == true &&
                value is Brush brush)
                return brush;
            return WinUiThemeService.CreateBrush(fallbackHex);
        }

        // ── Debug smoke hook (Debug builds only) ────────────────────────────

#if DEBUG
        /// <summary>
        /// Code-driven verification seam for environments without UI
        /// automation: `OpenNotes.WinUI.exe --tabsmoke` exercises the tab
        /// model (add / activate / reorder / close) ~800ms after activation
        /// and appends a line-delimited state log to
        /// %TEMP%\opennotes_winui_tabsmoke.log. No production behavior change.
        /// </summary>
        private void MaybeRunTabSmoke()
        {
            var args = Environment.GetCommandLineArgs();
            if (args == null || !args.Any(a => string.Equals(a, "--tabsmoke", StringComparison.Ordinal)))
                return;

            var timer = this.DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromMilliseconds(800);
            timer.IsRepeating = false;
            timer.Tick += (s, e) => RunTabSmoke();
            timer.Start();
        }

        private void RunTabSmoke()
        {
            var lines = new List<string>
            {
                $"tabs-start={_tabs.Count}",
                $"active-start={_activeTab?.Title}"
            };

            AddNewHomeTab(activate: true);
            AddNewHomeTab(activate: true);
            lines.Add($"after-add={_tabs.Count}");

            ActivateTab(_tabs[0]);
            lines.Add($"active-after-activate-first={_tabs.IndexOf(_activeTab)}");

            // Exercise the same reorder semantics as ListView drag reorder.
            var first = _tabs[0];
            var last = _tabs[_tabs.Count - 1];
            MoveTab(first, last, insertAfter: true);
            lines.Add($"after-move-first-to-end={string.Join(":", _tabs.Select(t => t.Title))}");
            lines.Add($"first-now-at={_tabs.IndexOf(first)}");

            CloseTab(_tabs[0]);
            lines.Add($"after-close={_tabs.Count}");
            lines.Add($"active-final={_activeTab?.Title}");

            try
            {
                System.IO.File.AppendAllLines(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "opennotes_winui_tabsmoke.log"),
                    lines);
            }
            catch
            {
                // Smoke logging is best-effort only.
            }
        }
#else
        private void MaybeRunTabSmoke() { }
#endif
    }
}
