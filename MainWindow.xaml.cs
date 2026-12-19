using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using Caelum.Controls;
using Caelum.Models;
using Caelum.Pages;
using Caelum.Services;

namespace Caelum
{
    public partial class MainWindow : Window
    {
        private const int WM_GETMINMAXINFO = 0x0024;
        private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
        private const string TabDragDataFormat = "Caelum.AppTab";

        private readonly List<AppTab> _tabs = new List<AppTab>();
        private AppTab _activeTab;
        private Point _tabDragStartPoint;
        private AppTab _tabDragCandidate;
        private bool _isTabDragInProgress;
        private bool _windowCloseWorkflowActive;
        private bool _allowWindowClose;
        private bool _windowCloseCompleted;
        private bool _navigationWorkflowActive;
        private readonly HashSet<AppTab> _tabCloseWorkflows = new HashSet<AppTab>();
        // A Frame navigation journal can keep an EditorPage behind a HomePage.
        // Track every editor seen by that frame so tab/window close releases
        // hidden native documents as well as the currently visible content.
        private readonly Dictionary<Frame, HashSet<EditorPage>> _frameEditors =
            new Dictionary<Frame, HashSet<EditorPage>>();
        private CancellationTokenSource _windowCloseCts;
        private CancellationTokenSource _toastCts;
        private CancellationTokenSource _updateCheckCts;
        private readonly UpdateCheckService _updateCheckService = new UpdateCheckService();
        private bool _isUpdateCheckInProgress;
        private Version _lastNotifiedUpdate;
        private readonly System.Windows.Threading.DispatcherTimer _updateTimer = new();
        private static readonly TimeSpan CloseWorkflowTimeout = TimeSpan.FromSeconds(30);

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

        public MainWindow()
            : this(createHomeTab: true)
        {
        }

        internal MainWindow(bool createHomeTab)
        {
            InitializeComponent();
            LoadAppIcon();
            TabDragCoordinator.Register(this);
            SourceInitialized += MainWindow_SourceInitialized;
            StateChanged += MainWindow_StateChanged;
            Deactivated += MainWindow_Deactivated;
            KeyDown += MainWindow_KeyDown;
            TitleBarBorder.MouseLeftButtonDown += (sender, args) => DragMove();
            LocalizationService.LanguageChanged += LocalizationService_LanguageChanged;
            Closed += (_, __) =>
            {
                _windowCloseCompleted = true;
                _updateTimer.Stop();
                _updateCheckCts?.Cancel();
                _windowCloseCts?.Dispose();
                _windowCloseCts = null;
                Deactivated -= MainWindow_Deactivated;
                LocalizationService.LanguageChanged -= LocalizationService_LanguageChanged;
                TabDragCoordinator.Unregister(this);
                TabBar.DragOver -= TabBar_DragOver;
                TabBar.Drop -= TabBar_Drop;
                PopupZOrderHelper.UnfixContextMenuTopmost(SortContextMenu);
                PopupZOrderHelper.UnfixContextMenuTopmost(MoreContextMenu);
            };
            var startupSettings = AppSettingsService.Load();
            ThemeService.Apply(startupSettings.Theme, workspaceBackdrop: startupSettings.WorkspaceBackdrop);
            ApplyLocalization();

            // Popups must not float above other applications after Alt-Tab (Task 10)
            PopupZOrderHelper.FixContextMenuTopmost(SortContextMenu);
            PopupZOrderHelper.FixContextMenuTopmost(MoreContextMenu);

            TabBar.AllowDrop = true;
            TabBar.DragOver += TabBar_DragOver;
            TabBar.Drop += TabBar_Drop;

            Stylus.SetIsPressAndHoldEnabled(CloseButton, false);
            Stylus.SetIsFlicksEnabled(CloseButton, false);

            // The normal application window starts with Home.  Detached
            // windows receive an existing AppTab after construction so the
            // original Frame/editor state is preserved.
            if (createHomeTab)
            {
                AddNewHomeTab(activate: true);
                _updateTimer.Interval = TimeSpan.FromSeconds(15);
                _updateTimer.Tick += async (_, _) =>
                {
                    _updateTimer.Interval = UpdateCheckService.BackgroundCheckInterval;
                    await CheckForUpdatesAsync(interactive: false);
                };
                _updateTimer.Start();
            }
        }

        private void LocalizationService_LanguageChanged(object sender, EventArgs e)
        {
            ApplyLocalization();
        }

        private void MainWindow_Deactivated(object sender, EventArgs e)
        {
            SortContextMenu.IsOpen = false;
            MoreContextMenu.IsOpen = false;
            // Popup HWNDs are detached from the Frame visual tree. Sweep every
            // retained editor (including journal entries hidden behind Home)
            // so an OpenNotes popup can never remain above another app.
            var editors = _frameEditors.Values
                .SelectMany(editorsForFrame => editorsForFrame)
                .Concat(_tabs.SelectMany(tab => GetFrameEditors(tab.Frame)))
                .Distinct()
                .ToList();

            foreach (var editor in editors)
            {
                editor.CancelInteraction("window deactivated");
                editor.CloseTransientUi("window deactivated");
            }
        }

        private void LoadAppIcon()
        {
            try
            {
                var iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "app-icon.ico");
                if (!File.Exists(iconPath)) return;
                using var fs = new FileStream(iconPath, FileMode.Open, FileAccess.Read);
                var decoder = new IconBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                // Pick the largest frame 鈥?preserves 32-bit ARGB transparency
                var best = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
                Icon = best;
            }
            catch
            {
                // Fall back silently 鈥?window will use default icon
            }
        }

        // 鈹€鈹€鈹€ Drag & Drop 鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€

        private static readonly string[] SupportedDropExtensions = { ".pdf", ".doc", ".docx", ".docm" };

        private bool HasSupportedFiles(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return false;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            return files != null && files.Any(WordDocumentImport.IsImportablePath);
        }

        private bool ShouldDeferWindowFileDrop(DragEventArgs e)
        {
            return ActiveFrame?.Content is HomePage home &&
                   home.ShouldDeferWindowFileDrop(e.OriginalSource as DependencyObject, e.Data);
        }

        private void Window_DragEnter(object sender, DragEventArgs e)
        {
            if (IsTabDragOverTabStrip(e))
                return;
            if (TabDragCoordinator.TryGetPayload(e.Data, out _))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
                return;
            }

            if (ShouldDeferWindowFileDrop(e))
                return;

            e.Effects = HasSupportedFiles(e) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (IsTabDragOverTabStrip(e))
                return;
            if (TabDragCoordinator.TryGetPayload(e.Data, out _))
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
                return;
            }

            if (ShouldDeferWindowFileDrop(e))
                return;

            e.Effects = HasSupportedFiles(e) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (IsTabDragOverTabStrip(e) || TabDragCoordinator.TryGetPayload(e.Data, out _))
                return;

            if (ShouldDeferWindowFileDrop(e))
                return;

            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files == null) return;

            var importableFiles = files.Where(WordDocumentImport.IsImportablePath).ToList();

            if (importableFiles.Count == 0) return;

            // If the active tab is on the Home page, open the first file in-place
            bool isHomePage = ActiveFrame?.Content is HomePage;
            bool first = true;

            foreach (var file in importableFiles)
            {
                var pdfPath = await TryImportDroppedDocumentAsync(file);
                if (string.IsNullOrWhiteSpace(pdfPath))
                    continue;

                if (first && isHomePage)
                {
                    // Open directly in the current Home tab
                    NavigateActiveTabToFile(pdfPath);
                    first = false;
                }
                else
                {
                    OpenFileInNewTab(pdfPath);
                    first = false;
                }
            }
            e.Handled = true;
        }

        private async Task<string> TryImportDroppedDocumentAsync(string path)
        {
            if (WordDocumentImport.IsPdfPath(path))
                return path;
            if (!WordDocumentImport.IsWordPath(path))
                return null;

            ShowToast(LocalizationService.Get("Home.ConvertingWord"), "\uE8B7");
            var previousCursor = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                return await WordToPdfConverter.Default.ImportAsync(path);
            }
            catch (WordConverterNotFoundException)
            {
                await DialogService.ShowErrorAsync(
                    this,
                    LocalizationService.Get("Common.Error"),
                    LocalizationService.Get("Home.WordConverterMissing"));
                return null;
            }
            catch (Exception ex)
            {
                await DialogService.ShowErrorAsync(
                    this,
                    LocalizationService.Get("Common.Error"),
                    LocalizationService.Format("Home.WordConvertFailed", Path.GetFileName(path), ex.Message));
                return null;
            }
            finally
            {
                Mouse.OverrideCursor = previousCursor;
            }
        }

        private bool IsTabDragOverTabStrip(DragEventArgs e)
        {
            return TabDragCoordinator.TryGetPayload(e.Data, out _) &&
                   IsDescendantOf(e.OriginalSource as DependencyObject, TabBar);
        }

        // 鈹€鈹€鈹€ Tab Management 鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€

        private Frame ActiveFrame => _activeTab?.Frame;
        internal bool IsActiveContent(object content) => ReferenceEquals(ActiveFrame?.Content, content);

        private IReadOnlyList<EditorPage> GetFrameEditors(Frame frame)
        {
            return frame != null && _frameEditors.TryGetValue(frame, out var editors)
                ? editors.ToList()
                : Array.Empty<EditorPage>();
        }

        /// <summary>
        /// Every editor retained by a tab's frame, including the current
        /// content if navigation tracking has not observed it yet. WPF frame
        /// journals can retain more than one editor behind a HomePage, unlike
        /// the WinUI one-editor-per-tab shape.
        /// </summary>
        private List<EditorPage> GetEditorsForTab(AppTab tab)
        {
            var editors = GetFrameEditors(tab?.Frame).ToList();
            if (tab?.Frame?.Content is EditorPage currentEditor && !editors.Contains(currentEditor))
                editors.Add(currentEditor);
            return editors;
        }

        private List<AppTab> FindTabsContainingAnyEditor(HashSet<EditorPage> editors)
        {
            if (editors == null || editors.Count == 0)
                return new List<AppTab>();

            return _tabs
                .Where(tab => GetEditorsForTab(tab).Any(editors.Contains))
                .ToList();
        }

        private List<AppTab> FindTabsWhoseEditorsAreAllIn(HashSet<EditorPage> editors)
        {
            if (editors == null || editors.Count == 0)
                return new List<AppTab>();

            return _tabs
                .Where(tab =>
                {
                    var tabEditors = GetEditorsForTab(tab);
                    return tabEditors.Count > 0 && tabEditors.All(editors.Contains);
                })
                .ToList();
        }

        private HashSet<EditorPage> CollectEditorsForTabs(IEnumerable<AppTab> tabs)
        {
            var editors = new HashSet<EditorPage>();
            foreach (var tab in tabs ?? Enumerable.Empty<AppTab>())
            {
                foreach (var editor in GetEditorsForTab(tab))
                    editors.Add(editor);
            }

            return editors;
        }

        public void AddNewHomeTab(bool activate = true)
        {
            var tab = new AppTab { Title = GetHomeTabTitle(), Icon = "Home" };
            var frame = new Frame
            {
                NavigationUIVisibility = NavigationUIVisibility.Hidden,
                AllowDrop = true,
                Background = Brushes.Transparent
            };
            frame.Navigated += Frame_Navigated;
            tab.Frame = frame;
            TabContentArea.Children.Add(frame);
            _tabs.Add(tab);
            RebuildTabBar();

            frame.Navigate(new HomePage());

            if (activate)
                ActivateTab(tab);
        }

        private sealed class TabTransferState
        {
            public AppTab Tab { get; set; }
            public Frame Frame { get; set; }
            public HashSet<EditorPage> Editors { get; set; }
            public int SourceIndex { get; set; }
            public bool WasActive { get; set; }
        }

        /// <summary>
        /// Removes a tab from this window without closing or recreating its
        /// Frame.  The editor map and Navigated subscription travel with the
        /// same transfer transaction and are each moved exactly once.
        /// </summary>
        private bool TransferTabTo(
            MainWindow destination,
            AppTab tab,
            AppTab targetTab,
            bool insertAfter,
            TabDragPayload payload)
        {
            if (destination == null || destination == this || tab == null ||
                !_tabs.Contains(tab) || tab.Frame == null ||
                _windowCloseWorkflowActive || _navigationWorkflowActive ||
                _tabCloseWorkflows.Count > 0 ||
                destination._windowCloseWorkflowActive || destination._navigationWorkflowActive ||
                destination._tabCloseWorkflows.Count > 0)
            {
                return false;
            }

            if (payload != null && !ReferenceEquals(payload.Tab, tab))
                return false;

            if (ReferenceEquals(tab, _activeTab) && tab.Frame.Content is EditorPage activeEditor)
            {
                activeEditor.CancelInteraction("tab transfer");
                activeEditor.CloseTransientUi("tab transfer");
                activeEditor.SetHostActive(false);
            }

            var state = RemoveTabForTransfer(tab);
            if (state == null)
                return false;

            try
            {
                if (!destination.AttachTransferredTab(state, targetTab, insertAfter))
                {
                    RestoreTabAfterTransferFailure(state);
                    return false;
                }

                CompleteSourceTransfer(state);
                if (payload != null)
                    TabDragCoordinator.AcceptDrop(payload);
                return true;
            }
            catch
            {
                RestoreTabAfterTransferFailure(state);
                return false;
            }
        }

        private TabTransferState RemoveTabForTransfer(AppTab tab)
        {
            int sourceIndex = _tabs.IndexOf(tab);
            if (sourceIndex < 0 || tab.Frame == null)
                return null;

            var frame = tab.Frame;
            var editors = _frameEditors.TryGetValue(frame, out var knownEditors)
                ? knownEditors
                : new HashSet<EditorPage>();
            _frameEditors.Remove(frame);
            frame.Navigated -= Frame_Navigated;
            TabContentArea.Children.Remove(frame);

            bool wasActive = ReferenceEquals(tab, _activeTab);
            _tabs.RemoveAt(sourceIndex);
            tab.IsActive = false;
            frame.Visibility = Visibility.Collapsed;
            if (wasActive)
                _activeTab = null;

            RebuildTabBar();
            return new TabTransferState
            {
                Tab = tab,
                Frame = frame,
                Editors = editors,
                SourceIndex = sourceIndex,
                WasActive = wasActive
            };
        }

        private bool AttachTransferredTab(TabTransferState state, AppTab targetTab, bool insertAfter)
        {
            if (state?.Tab == null || state.Frame == null || _tabs.Contains(state.Tab) ||
                _windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
            {
                return false;
            }

            int insertIndex = _tabs.Count;
            if (targetTab != null)
            {
                int targetIndex = _tabs.IndexOf(targetTab);
                if (targetIndex < 0)
                    return false;
                insertIndex = targetIndex + (insertAfter ? 1 : 0);
            }

            state.Frame.Navigated += Frame_Navigated;
            try
            {
                TabContentArea.Children.Add(state.Frame);
                // This assignment is the destination half of the one-time
                // map move performed by RemoveTabForTransfer.
                _frameEditors[state.Frame] = state.Editors ?? new HashSet<EditorPage>();
                _tabs.Insert(Math.Min(insertIndex, _tabs.Count), state.Tab);
                state.Tab.IsActive = false;
                state.Frame.Visibility = Visibility.Collapsed;
                RebuildTabBar();
                ActivateTab(state.Tab);
                return true;
            }
            catch
            {
                state.Frame.Navigated -= Frame_Navigated;
                _frameEditors.Remove(state.Frame);
                TabContentArea.Children.Remove(state.Frame);
                _tabs.Remove(state.Tab);
                return false;
            }
        }

        private void CompleteSourceTransfer(TabTransferState state)
        {
            if (_tabs.Count == 0)
            {
                // A source window remains usable after its last tab moves.
                AddNewHomeTab(activate: true);
            }
            else if (state.WasActive)
            {
                int nextIndex = Math.Min(state.SourceIndex, _tabs.Count - 1);
                ActivateTab(_tabs[nextIndex]);
            }
            else
            {
                RebuildTabBar();
                UpdateNavButtons();
            }
        }

        private void RestoreTabAfterTransferFailure(TabTransferState state)
        {
            if (state?.Tab == null || state.Frame == null || _tabs.Contains(state.Tab))
                return;

            state.Frame.Navigated += Frame_Navigated;
            TabContentArea.Children.Add(state.Frame);
            _frameEditors[state.Frame] = state.Editors ?? new HashSet<EditorPage>();
            int insertIndex = Math.Max(0, Math.Min(state.SourceIndex, _tabs.Count));
            _tabs.Insert(insertIndex, state.Tab);
            state.Frame.Visibility = Visibility.Collapsed;
            state.Tab.IsActive = false;
            RebuildTabBar();

            if (state.WasActive)
            {
                _activeTab = null;
                ActivateTab(state.Tab);
            }
            else
            {
                UpdateNavButtons();
            }
        }

        private void DetachTabToNewWindow(AppTab tab)
        {
            if (tab == null || !_tabs.Contains(tab))
                return;

            var detached = new MainWindow(createHomeTab: false)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Width = Width,
                Height = Height,
                Left = Left + 32,
                Top = Top + 32
            };

            detached.Show();
            if (!TransferTabTo(detached, tab, targetTab: null, insertAfter: true, payload: null))
            {
                detached._allowWindowClose = true;
                detached.Close();
                return;
            }

            detached.Activate();
        }

        public void OpenFileInNewTab(string filePath, bool promptSaveAsAfterLoad = false, string pendingLibraryFolderId = null, bool isNotebookDraft = false)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;
            RecentFilesService.AddOrPromote(filePath);

            // Open/reopen dedup: a path that is already open in this window
            // activates its existing tab instead of duplicating the document.
            // Recents were still promoted above — the open gesture is
            // explicit user intent either way.
            int alreadyOpenIndex = FindOpenFileTabIndex(filePath);
            if (alreadyOpenIndex >= 0)
            {
                ActivateTab(_tabs[alreadyOpenIndex]);
                return;
            }

            var name = Path.GetFileNameWithoutExtension(filePath);
            string icon = "FileText";

            var tab = new AppTab { Title = name, Icon = icon, FilePath = filePath };
            var frame = new Frame
            {
                NavigationUIVisibility = NavigationUIVisibility.Hidden,
                AllowDrop = true,
                Background = Brushes.Transparent
            };
            frame.Navigated += Frame_Navigated;
            tab.Frame = frame;
            TabContentArea.Children.Add(frame);
            _tabs.Add(tab);
            RebuildTabBar();

            frame.Navigate(new EditorPage(filePath, promptSaveAsAfterLoad, pendingLibraryFolderId, isNotebookDraft));
            ActivateTab(tab);
        }

        private void ActivateTab(AppTab tab)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;
            if (_activeTab == tab) return;

            if (_activeTab?.Frame?.Content is EditorPage previousEditor)
            {
                previousEditor.CloseTransientUi("tab switch");
                previousEditor.SetHostActive(false);
            }

            foreach (var t in _tabs)
            {
                t.IsActive = false;
                if (t.Frame != null)
                    t.Frame.Visibility = Visibility.Collapsed;
            }

            tab.IsActive = true;
            tab.Frame.Visibility = Visibility.Visible;
            _activeTab = tab;

            if (tab.Frame.Content is EditorPage activeEditor)
            {
                activeEditor.SetHostActive(WindowState != WindowState.Minimized);
                if (WindowState != WindowState.Minimized)
                    activeEditor.ResumeDocumentInteraction();
            }

            UpdateNavButtons();
            RefreshTabBarChrome();
            RefreshSelectButtonVisualState();
        }

        private void ReleasePointerCapturesForChrome()
        {
            Mouse.Capture(null);
            Stylus.Capture(null);
            if (ActiveFrame?.Content is EditorPage editor)
                editor.CancelInteraction("chrome pointer");
        }

        private void ChromeButton_PreviewStylusDown(object sender, StylusDownEventArgs e)
        {
            ReleasePointerCapturesForChrome();
            if (sender is not Button button)
                return;

            e.Handled = true;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        private async void CloseTab(AppTab tab)
        {
            if (tab == null || !_tabs.Contains(tab))
                return;
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || !_tabCloseWorkflows.Add(tab))
                return;

            ReleasePointerCapturesForChrome();

            // A tab is not removed until every editor retained by its frame
            // has persisted its newest generation and released native
            // resources. A failed save keeps the tab/document alive for
            // recovery; a timed-out release continues under a bounded
            // escalation while the tab stays guarded.
            EditorPage activeEditor = null;
            var preparedEditors = new List<EditorPage>();
            var releasesStarted = new HashSet<EditorPage>();
            var releasedEditors = new HashSet<EditorPage>();
            bool releaseHandoff = false;
            try
            {
                using var timeout = new CancellationTokenSource(CloseWorkflowTimeout);
                var editors = GetFrameEditors(tab.Frame).ToList();
                if (tab.Frame?.Content is EditorPage currentEditor && !editors.Contains(currentEditor))
                    editors.Add(currentEditor);

                foreach (var editor in editors)
                {
                    activeEditor = editor;
                    bool wasDirty = editor.IsDirty;
                    // Retain the real prepare task so the wait race can be
                    // classified exactly like the window-close boundary. A
                    // timeout that fires while prepare is still in flight is
                    // a genuine close abort, but a timeout that merely edges
                    // out an already-completed task must not turn a successful
                    // final save into a phantom SaveFailed/rollback. The legacy
                    // source-contract shape remains pinned verbatim here:
                    // if (!await editor.PrepareForCloseAsync(timeout.Token).WaitAsync(timeout.Token))
                    // The live code deliberately uses the retained task below;
                    // re-invoking PrepareForCloseAsync at the boundary would be
                    // a retry of a false result rather than observation of the
                    // outcome that already settled.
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
                        // prepare/release wait classification instead of being
                        // misreported as a save failure here), false remains
                        // the protocol's self-recovered abort, and a fault
                        // rethrows into the outer catch as the real failure.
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
                    var editor = preparedEditors[releaseIndex];
                    activeEditor = editor;
                    releasesStarted.Add(editor);
                    Task<bool> releaseTask = editor.ReleaseResourcesAsync();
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
                        // close attempt for this tab in the meantime.
                        releaseHandoff = true;
                        _ = ContinueTimedOutTabCloseAsync(
                            tab,
                            preparedEditors.ToList(),
                            releaseIndex,
                            releaseTask,
                            releasedEditors);
                        ShowToast(LocalizationService.Get("Editor.CloseTimedOut"), "\uE783", 3500);
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // Timeout-boundary race: the filtered catch above owns
                        // the genuine timeout (the release is still in flight).
                        // Reaching this sibling means the wait's cancellation
                        // edged out a release that COMPLETED in the same
                        // instant — the wait lost the race even though the
                        // work did not. The completed release owns the outcome,
                        // not the wait: awaiting it either yields its real
                        // result (the normal suffix/removal flow continues, so
                        // a fully released editor is never kept as a zombie
                        // beside a phantom SaveFailed toast) or rethrows its
                        // real fault/cancellation, which the outer catch then
                        // reports as the failure it actually is.
                        releaseCompleted = await releaseTask;
                    }
                    if (!releaseCompleted)
                    {
                        TryCancelClosePreparation(editor);
                        // A false release must not strand later editors that
                        // completed the prepare barrier but never entered
                        // native cleanup.
                        foreach (var preparedButUnreleased in preparedEditors)
                        {
                            if (!releasesStarted.Contains(preparedButUnreleased))
                                TryCancelClosePreparation(preparedButUnreleased);
                        }
                        return;
                    }
                    releasedEditors.Add(editor);
                }

                RemoveTabAfterResourcesReleased(tab);
            }
            catch (Exception ex)
            {
                // A faulted release owns the editor it started on, but
                // prepared editors whose release never began must be
                // re-admitted instead of remaining input/autosave-blocked
                // forever.
                foreach (var prepared in preparedEditors)
                {
                    if (!releasesStarted.Contains(prepared))
                        TryCancelClosePreparation(prepared);
                }
                // If PrepareForCloseAsync itself faulted before the editor was
                // added to preparedEditors, keep the defensive rollback. The
                // false-return path above remains different — that protocol
                // already reopens the editor when resumable.
                if (activeEditor != null &&
                    !preparedEditors.Contains(activeEditor) &&
                    !releasesStarted.Contains(activeEditor))
                {
                    TryCancelClosePreparation(activeEditor);
                }
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "\uE783", 3500);
            }
            finally
            {
                if (!releaseHandoff)
                {
                    _tabCloseWorkflows.Remove(tab);
                    // A close that FAILS after an overlapping sibling close
                    // already removed the active tab never passes through the
                    // removal funnel — this settlement is the last reliable
                    // hook, so activation repair runs here exactly like the
                    // funnel path. On the success path the funnel already
                    // repaired and this is a cheap no-op revalidation.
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
        /// forever — and the marker refuses every creation/open/reopen entry
        /// point, permanently wedging the shell.
        /// </summary>
        private async Task ContinueTimedOutTabCloseAsync(
            AppTab tab,
            IReadOnlyList<EditorPage> preparedEditors,
            int releaseIndex,
            Task<bool> releaseTask,
            HashSet<EditorPage> releasedEditors)
        {
            // Every editor whose release actually completes is recorded by the
            // caller/continuation pair, so the failure rollback never re-cancels
            // close preparation on an already released (dead) editor when a
            // later suffix release fails. WPF frames can retain several journal
            // editors, so successes before the handoff are significant here.
            try
            {
                // This continuation is only started from UI-thread workflow
                // code. ConfigureAwait(true) resumes through WPF's dispatcher
                // synchronization context, so suffix releases never start on
                // a thread-pool continuation while touching frame/page visuals.
                // The first CloseWorkflowTimeout already elapsed inside
                // CloseTab; this one shared escalation budget bounds the total
                // additional wait rather than multiplying it by editor count.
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
                    ForceCompleteHungTabClose(tab);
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
                        ForceCompleteHungTabClose(tab);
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

                await Dispatcher.InvokeAsync(
                    () => RemoveTabAfterResourcesReleased(tab),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            catch (Exception ex)
            {
                try
                {
                    await Dispatcher.InvokeAsync(
                        () =>
                        {
                            ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "\uE783", 3500);
                            // Editors after the failed release were only
                            // prepared, never admitted to native cleanup —
                            // re-open their input/autosave admission while the
                            // failed/current release remains blocked for an
                            // explicit retry. Editors whose release already
                            // COMPLETED are dead objects — re-cancelling their
                            // preparation cannot resurrect them and would only
                            // re-assert the input block on a disposed editor.
                            for (int i = releaseIndex + 1; i < preparedEditors.Count; i++)
                            {
                                if (releasedEditors.Contains(preparedEditors[i]))
                                    continue;
                                TryCancelClosePreparation(preparedEditors[i]);
                            }
                        },
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
                finally
                {
                    // ReleaseResourcesAsync retains the editor's blocked/failed
                    // state. Removing only the workflow marker permits an
                    // explicit retry without enabling the editor implicitly.
                    await Dispatcher.InvokeAsync(
                        () =>
                        {
                            _tabCloseWorkflows.Remove(tab);
                            // Same settlement repair as CloseTab's finally: once
                            // this tab is no longer mid-close it becomes a valid
                            // activation candidate again for any selection an
                            // overlapping close left unrepaired.
                            EnsureActiveTabSelection();
                        },
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
        }

        /// <summary>
        /// Force-completes a tab close whose native release outlived even the
        /// bounded escalation wait. No user data is lost by abandoning the
        /// wait: the close protocol persists every retained editor's newest
        /// generation inside PrepareForCloseAsync BEFORE any release starts,
        /// so the on-disk document is already the saved one and the recorded
        /// reopen history reloads exactly that. The orphaned editor object
        /// stays referenced only by its own still-running release task and may
        /// finish disposing in the background — unreferenced and invisible,
        /// which is strictly preferable to a permanently wedged shell.
        /// </summary>
        /// <remarks>
        /// Reopen/file-lock race: the orphaned background release can still
        /// hold the document's file handle (or mid-dispose native resources
        /// bound to it) when the same path is reopened through Ctrl+Shift+T
        /// history, recents, or a drop. The reopen probe or editor load can
        /// therefore transiently fail with a sharing/access violation even
        /// though the document itself is healthy. The race is self-resolving,
        /// so the failure deliberately surfaces through the existing localized
        /// refusal/load-error feedback rather than blocking behind another wait.
        /// </remarks>
        private void ForceCompleteHungTabClose(AppTab tab)
        {
            // The funnel drops the workflow marker, removes the tab, records
            // the reopen history entry exactly once, and repairs activation /
            // the one-tab floor exactly like a normally completed close.
            RemoveTabAfterResourcesReleased(tab);
            ShowToast(LocalizationService.Get("Editor.CloseTimedOut"), "\uE783", 3500);
        }

        /// <summary>
        /// Per-item close-preparation cancel: a faulted cancel inside a
        /// workflow cleanup loop must not skip the remaining editors or escape
        /// an async-void caller.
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

        private void RemoveTabAfterResourcesReleased(AppTab tab)
        {
            if (tab?.Frame == null || !_tabs.Contains(tab))
                return;

            int originalTabStripIndex = _tabs.IndexOf(tab);
            tab.Frame.Navigated -= Frame_Navigated;
            TabContentArea.Children.Remove(tab.Frame);
            bool wasActive = ReferenceEquals(tab, _activeTab);
            bool tabRemoved = _tabs.Remove(tab);
            _frameEditors.Remove(tab.Frame);
            _tabCloseWorkflows.Remove(tab);

            // Successful removal is the single recording point. The normal
            // close path reaches it only after the save/release protocol has
            // completed; the bounded escalation path reaches it only after
            // every editor's final SAVE has completed, even though a hung
            // native release is being abandoned. A tab whose own close failed
            // before that point or is still in flight never enters reopen
            // history. Transfers do not pass through here at all — a tab that
            // moved to another window is not closed.
            if (tabRemoved)
                RecordClosedTab(tab, originalTabStripIndex);

            // WinUI parity: when the removed tab was active, the reference is
            // dropped BEFORE any repair attempt so no code path can persist a
            // dangling _activeTab pointing at a removed/released tab.  The
            // overlapping-close defect this prevents: activating the
            // replacement through the user-facing ActivateTab gate is refused
            // while a sibling close workflow is in flight, and when that
            // sibling later completes its own tab == _activeTab check is
            // false — the window ends blank with nav buttons operating a dead
            // editor.
            if (wasActive)
                _activeTab = null;

            if (_tabs.Count == 0)
            {
                // Always keep at least one tab.  The reseeded Home tab is
                // never mid-close, but AddNewHomeTab's internal ActivateTab
                // is still count-gate-refused while sibling close workflows
                // are in flight — the repair pass below owns activation in
                // every case, so the reseeded tab always ends up active.
                AddNewHomeTab(activate: true);
            }

            RebuildTabBar();
            EnsureActiveTabSelection();
        }

        /// <summary>
        /// Shell-owned activation repair for close-workflow settlement (WinUI
        /// EnsureActiveTabSelection parity).  A still-live active tab needs no
        /// repair.  A null or torn-down active tab is replaced by the last tab
        /// that is not itself inside a close workflow — never a tab whose
        /// editor is mid-save/release, which would re-enter a half-disposed
        /// surface.  When every remaining tab is mid-close, selection is
        /// intentionally empty until the next close settlement (the removal
        /// funnel or a failed close's finally) re-runs this repair.
        /// </summary>
        private void EnsureActiveTabSelection()
        {
            if (_activeTab != null && _tabs.Contains(_activeTab))
                return;

            // Drop the invalid reference before any repair attempt.  A tab
            // that is mid-close but still in _tabs is a VALID active tab —
            // it remains visibly active until its own close settles — so the
            // membership check above is deliberately the only validity test.
            _activeTab = null;

            var replacement = _tabs.LastOrDefault(candidate => !_tabCloseWorkflows.Contains(candidate));
            if (replacement == null)
            {
                // Honestly empty selection: every remaining tab is being
                // closed.  Nav buttons must reflect the null frame instead of
                // operating whatever editor was previously active.
                UpdateNavButtons();
                return;
            }

            // Internal activation that deliberately does NOT route through
            // ActivateTab.  ActivateTab's workflow-count gate exists to
            // refuse USER-initiated activation while any close workflow owns
            // an editor lifecycle; this repair is shell-owned settlement
            // bookkeeping of a different ownership class, and leaving the
            // window with no active tab (blank content, collapsed frames,
            // dead nav target) is strictly worse than activating a live
            // non-closing tab alongside a sibling's in-flight close.  The
            // sibling close cannot be re-entered by this activation: the
            // replacement is definitionally outside _tabCloseWorkflows, and
            // the closing tab's editor is never touched here.  The
            // navigation workflows are mutually exclusive with close markers
            // at entry so they cannot overlap this repair. Window close is
            // different: ResumeDocumentInteraction intentionally reopens the
            // same close-admission state that navigation uses, so a prepared
            // suffix editor must not be resumed while a window-close handoff
            // is still live. Visual activation repair may still run; edit
            // re-admission waits for rollback/settlement.
            foreach (var t in _tabs)
            {
                t.IsActive = false;
                if (t.Frame != null)
                    t.Frame.Visibility = Visibility.Collapsed;
            }

            replacement.IsActive = true;
            if (replacement.Frame != null)
                replacement.Frame.Visibility = Visibility.Visible;
            _activeTab = replacement;

            if (replacement.Frame?.Content is EditorPage repairEditor)
            {
                repairEditor.SetHostActive(WindowState != WindowState.Minimized);
                if (!_windowCloseWorkflowActive && WindowState != WindowState.Minimized)
                    repairEditor.ResumeDocumentInteraction();
            }

            UpdateNavButtons();
            RefreshTabBarChrome();
            RefreshSelectButtonVisualState();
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
        /// tabs reload from the path that the close protocol already saved;
        /// Home tabs get a fresh Home surface whose title/icon are resolved
        /// from the current catalog rather than a stale-language snapshot.
        /// The original strip index is restored when it still fits the
        /// current collection.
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
            // activate the existing surface instead of duplicating it. A live
            // document stays valid regardless of its current disk state, and
            // the history entry remains consumed either way — it must not trap
            // older entries behind a path that is already visible.
            int alreadyOpenIndex = FindOpenFileTabIndex(closedTab.FilePath);
            if (alreadyOpenIndex >= 0)
            {
                RecentFilesService.AddOrPromote(closedTab.FilePath);
                ActivateTab(_tabs[alreadyOpenIndex]);
                return;
            }

            if (!TryValidateClosedFileForReopen(closedTab.FilePath))
                return;

            // Reopening a file tab is an explicit open gesture — promote the
            // file in recents exactly like NavigateActiveTabToFile and
            // OpenFileInNewTab do. The already-open branch promotes before
            // returning above.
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
            // synchronous KeyDown chain AFTER the history entry has already
            // been consumed, so no exception shape may escape — not an
            // exception type the filters do not name (security/backing-store
            // faults), and not a fault inside one of the filtered handlers
            // themselves. Every failure shape therefore lands on the same
            // refusal path with the existing localized feedback.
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
                ShowToast(LocalizationService.Get(failureKey), "\uE783", 3500);
            }
            catch (Exception)
            {
                // Feedback is best-effort: the refusal below is the contract.
            }

            return false;
        }

        /// <summary>
        /// Shared tab construction used by closed-tab reopen. A null/blank
        /// <paramref name="filePath"/> creates a Home tab; otherwise the file
        /// path is navigated as an editor document with the same default
        /// EditorPage construction OpenFileInNewTab uses.
        /// <paramref name="insertionIndex"/> is clamped into the live strip
        /// range so reopen can restore the original strip order.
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
            var frame = new Frame
            {
                NavigationUIVisibility = NavigationUIVisibility.Hidden,
                AllowDrop = true,
                Background = Brushes.Transparent,
                Visibility = Visibility.Collapsed
            };
            frame.Navigated += Frame_Navigated;
            tab.Frame = frame;
            TabContentArea.Children.Add(frame);

            int boundedInsertionIndex = Math.Max(0, Math.Min(insertionIndex, _tabs.Count));
            _tabs.Insert(boundedInsertionIndex, tab);
            RebuildTabBar();

            if (isHome)
                frame.Navigate(new HomePage());
            else
                frame.Navigate(new EditorPage(filePath));

            if (activate)
                ActivateTab(tab);

            return tab;
        }

        /// <summary>
        /// Defensive canonicalization for duplicate-open comparison only. The
        /// original string remains what navigation/recents receive; a path
        /// that cannot even be normalized stays raw so normalization itself
        /// can never refuse a dedupe against itself.
        /// </summary>
        private static string NormalizeOpenFilePathForComparison(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return path;
            }
        }

        /// <summary>
        /// Ordinal-ignore-case full-path membership probe for open/reopen
        /// dedup. Every candidate runs the same symmetric compare pair:
        /// raw-vs-raw, then normalized-vs-normalized through
        /// <see cref="NormalizeOpenFilePathForComparison"/> (which falls back
        /// to the raw string when canonicalization throws). There are no
        /// cross raw-vs-normalized compares — those made a match depend on
        /// which side of the pair failed to normalize, so equivalent
        /// spellings could dedupe in one open direction yet duplicate in the
        /// other.
        /// </summary>
        private int FindOpenFileTabIndex(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return -1;

            string normalizedPath = NormalizeOpenFilePathForComparison(filePath);

            for (int index = 0; index < _tabs.Count; index++)
            {
                string candidatePath = _tabs[index].FilePath;
                if (string.IsNullOrWhiteSpace(candidatePath))
                    continue;

                // Raw-vs-raw first: a path that cannot be normalized still
                // dedupes against itself even when the OTHER side
                // canonicalizes fine. Normalized-vs-normalized second:
                // equivalent spellings of the same document (dot segments,
                // trailing separators, relative input) collapse onto one tab.
                if (string.Equals(candidatePath, filePath, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(NormalizeOpenFilePathForComparison(candidatePath), normalizedPath, StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }
            }

            return -1;
        }

        private void RebuildTabBar()
        {
            TabBar.Children.Clear();

            foreach (var tab in _tabs)
            {
                var tabButton = CreateTabButton(tab);
                TabBar.Children.Add(tabButton);
            }
        }

        private void RefreshTabBarChrome()
        {
            if (TabBar.Children.Count != _tabs.Count)
            {
                RebuildTabBar();
                return;
            }

            for (int i = 0; i < _tabs.Count; i++)
            {
                if (TabBar.Children[i] is not Border border || !ReferenceEquals(border.Tag, _tabs[i]))
                {
                    RebuildTabBar();
                    return;
                }

                ApplyTabChrome(border, _tabs[i]);
            }
        }

        private void ApplyTabChrome(Border border, AppTab tab)
        {
            bool isActive = tab == _activeTab;
            var transparentBackground = Brushes.Transparent;
            if (border.Child is not StackPanel panel)
                return;

            LucideIcon icon = null;
            TextBlock title = null;
            Button closeBtn = null;
            foreach (var child in panel.Children)
            {
                if (child is LucideIcon lucide)
                    icon = lucide;
                else if (child is TextBlock text)
                    title = text;
                else if (child is Button button)
                    closeBtn = button;
            }

            if (isActive)
            {
                UseThemeBrush(border, Border.BackgroundProperty, "ThemeSurfaceAltBrush");
                UseThemeBrush(border, Border.BorderBrushProperty, "ThemeBorderBrush");
                border.BorderThickness = new Thickness(1);
            }
            else
            {
                border.Background = transparentBackground;
                border.BorderBrush = transparentBackground;
                border.BorderThickness = new Thickness(0);
            }

            if (icon != null)
                UseThemeBrush(icon, System.Windows.Shapes.Shape.StrokeProperty, isActive ? "ThemeForegroundBrush" : "ThemeSubtleForegroundBrush");

            if (title != null)
            {
                title.Text = tab.Title.Length > 20 ? tab.Title.Substring(0, 17) + "..." : tab.Title;
                title.FontWeight = isActive ? FontWeights.Medium : FontWeights.Normal;
                UseThemeBrush(title, TextBlock.ForegroundProperty, isActive ? "ThemeForegroundBrush" : "ThemeSubtleForegroundBrush");
            }

            if (closeBtn != null)
            {
                closeBtn.Visibility = _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
                closeBtn.Opacity = isActive ? 1 : 0.72;
            }

            border.ToolTip = tab.Title;
        }

        private static Brush GetThemeBrush(string key, Brush fallback)
        {
            return Application.Current?.TryFindResource(key) as Brush ?? fallback;
        }

        private static void UseThemeBrush(FrameworkElement element, DependencyProperty property, string key)
        {
            if (element == null || Application.Current?.TryFindResource(key) == null)
                return;

            // Keep a DynamicResource expression so an in-place settings preview
            // updates existing tab chrome when ThemeService swaps the palette.
            element.SetResourceReference(property, key);
        }

        private Border CreateTabButton(AppTab tab)
        {
            bool isActive = tab == _activeTab;
            var activeForeground = GetThemeBrush("ThemeForegroundBrush", SystemColors.ControlTextBrush);
            var inactiveForeground = GetThemeBrush("ThemeSubtleForegroundBrush", SystemColors.GrayTextBrush);
            var activeBackground = GetThemeBrush("ThemeSurfaceAltBrush", SystemColors.WindowBrush);
            var activeBorderBrush = GetThemeBrush("ThemeBorderBrush", SystemColors.ActiveBorderBrush);
            var transparentBackground = Brushes.Transparent;

            // Tab content: icon + title + close button
            var icon = new LucideIcon
            {
                Kind = tab.Icon,
                Width = 14,
                Height = 14,
                Stroke = isActive ? activeForeground : inactiveForeground,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            UseThemeBrush(icon, System.Windows.Shapes.Shape.StrokeProperty, isActive ? "ThemeForegroundBrush" : "ThemeSubtleForegroundBrush");

            var title = new TextBlock
            {
                Text = tab.Title.Length > 20 ? tab.Title.Substring(0, 17) + "..." : tab.Title,
                FontSize = 13,
                Foreground = isActive ? activeForeground : inactiveForeground,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 132,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = isActive ? FontWeights.Medium : FontWeights.Normal
            };
            UseThemeBrush(title, TextBlock.ForegroundProperty, isActive ? "ThemeForegroundBrush" : "ThemeSubtleForegroundBrush");

            var closeIcon = new LucideIcon
            {
                Kind = "X",
                Width = 12,
                Height = 12,
                Stroke = inactiveForeground
            };
            UseThemeBrush(closeIcon, System.Windows.Shapes.Shape.StrokeProperty, "ThemeSubtleForegroundBrush");

            var closeBtn = new Button
            {
                Content = closeIcon,
                Width = 32,
                Height = 32,
                Background = transparentBackground,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Margin = new Thickness(2, 0, -4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = _tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed,
                Opacity = isActive ? 1 : 0.72,
                ToolTip = LocalizationService.Get("Main.CloseTabTooltip")
            };

            // Close button template with hover
            var closeBtnTemplate = new ControlTemplate(typeof(Button));
            var closeBorder = new FrameworkElementFactory(typeof(Border));
            closeBorder.SetValue(Border.BackgroundProperty, transparentBackground);
            closeBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            closeBorder.Name = "CloseBg";
            var closeContent = new FrameworkElementFactory(typeof(ContentPresenter));
            closeContent.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            closeContent.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            closeBorder.AppendChild(closeContent);
            closeBtnTemplate.VisualTree = closeBorder;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(
                Border.BackgroundProperty,
                new DynamicResourceExtension("ThemeControlHoverBrush"),
                "CloseBg"));
            closeBtnTemplate.Triggers.Add(hoverTrigger);

            closeBtn.Template = closeBtnTemplate;

            var capturedTab = tab;
            Stylus.SetIsPressAndHoldEnabled(closeBtn, false);
            Stylus.SetIsFlicksEnabled(closeBtn, false);
            closeBtn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                e.Handled = true;
                CloseTab(capturedTab);
            };
            closeBtn.PreviewStylusDown += (s, e) =>
            {
                e.Handled = true;
                CloseTab(capturedTab);
            };
            closeBtn.Click += (s, e) => { e.Handled = true; CloseTab(capturedTab); };

            var panel = new StackPanel();
            panel.Orientation = Orientation.Horizontal;
            panel.Margin = new Thickness(10, 0, 8, 0);
            panel.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(icon);
            panel.Children.Add(title);
            panel.Children.Add(closeBtn);

            var border = new Border
            {
                Child = panel,
                Tag = tab,
                Background = isActive ? activeBackground : transparentBackground,
                BorderBrush = isActive ? activeBorderBrush : transparentBackground,
                BorderThickness = isActive ? new Thickness(1) : new Thickness(0),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 0, 4, 0),
                Height = 32,
                MinWidth = 72,
                AllowDrop = true,
                Focusable = true,
                ToolTip = tab.Title,
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = true
            };
            KeyboardNavigation.SetIsTabStop(border, true);

            if (isActive)
            {
                UseThemeBrush(border, Border.BackgroundProperty, "ThemeSurfaceAltBrush");
                UseThemeBrush(border, Border.BorderBrushProperty, "ThemeBorderBrush");
            }

            border.MouseEnter += (s, e) =>
            {
                if (capturedTab != _activeTab)
                {
                    UseThemeBrush(border, Border.BackgroundProperty, "ThemeControlHoverBrush");
                }

                closeBtn.Opacity = 1;
            };

            border.MouseLeave += (s, e) =>
            {
                if (capturedTab != _activeTab)
                {
                    border.Background = transparentBackground;
                    border.BorderBrush = transparentBackground;
                }

                closeBtn.Opacity = capturedTab == _activeTab ? 1 : 0.72;
            };

            border.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.OriginalSource is DependencyObject source && IsDescendantOf(source, closeBtn))
                    return;

                ActivateTab(capturedTab);
                _tabDragCandidate = capturedTab;
                _tabDragStartPoint = e.GetPosition(TabBar);
            };

            border.PreviewMouseMove += (s, e) =>
            {
                if (_isTabDragInProgress ||
                    _tabDragCandidate != capturedTab ||
                    e.LeftButton != MouseButtonState.Pressed)
                {
                    return;
                }

                var currentPosition = e.GetPosition(TabBar);
                if (!HasExceededDragThreshold(_tabDragStartPoint, currentPosition))
                    return;

                _isTabDragInProgress = true;
                TabDragPayload dragPayload = null;
                DragDropEffects dragResult = DragDropEffects.None;
                QueryContinueDragEventHandler queryContinueDrag = null;
                GiveFeedbackEventHandler giveFeedback = null;
                TabDragPreview preview = null;
                try
                {
                    dragPayload = TabDragCoordinator.BeginDrag(this, capturedTab);
                    var dragData = new DataObject();
                    dragData.SetData(TabDragCoordinator.DragDataFormat, dragPayload);
                    // Keep the legacy ID format for same-window callers and
                    // older automation payload readers.
                    dragData.SetData(TabDragDataFormat, capturedTab.Id);
                    queryContinueDrag = (querySender, queryArgs) =>
                    {
                        if (queryArgs.EscapePressed || queryArgs.Action == DragAction.Cancel)
                            TabDragCoordinator.CancelDrag(dragPayload);
                    };
                    giveFeedback = (feedbackSender, feedbackArgs) =>
                    {
                        preview ??= new TabDragPreview(capturedTab);
                        preview.MoveToCursor();
                        feedbackArgs.UseDefaultCursors = false;
                        Mouse.SetCursor(Cursors.Arrow);
                        feedbackArgs.Handled = true;
                    };
                    border.QueryContinueDrag += queryContinueDrag;
                    border.GiveFeedback += giveFeedback;
                    dragResult = DragDrop.DoDragDrop(border, dragData, DragDropEffects.Move);
                }
                finally
                {
                    if (queryContinueDrag != null)
                        border.QueryContinueDrag -= queryContinueDrag;
                    if (giveFeedback != null)
                        border.GiveFeedback -= giveFeedback;
                    preview?.Dispose();
                    _isTabDragInProgress = false;
                    if (_tabDragCandidate == capturedTab)
                        _tabDragCandidate = null;
                }

                if (dragPayload != null && TabDragCoordinator.CompleteDrag(dragPayload, dragResult))
                    DetachTabToNewWindow(capturedTab);

                e.Handled = true;
            };

            border.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (_tabDragCandidate == capturedTab)
                    _tabDragCandidate = null;
            };

            border.GotKeyboardFocus += (s, e) =>
            {
                UseThemeBrush(border, Border.BorderBrushProperty, "ThemeFocusBrush");
                border.BorderThickness = new Thickness(2);
            };

            border.LostKeyboardFocus += (s, e) =>
            {
                border.BorderThickness = capturedTab == _activeTab ? new Thickness(1) : new Thickness(0);
                if (capturedTab == _activeTab)
                    UseThemeBrush(border, Border.BorderBrushProperty, "ThemeBorderBrush");
                else
                    border.BorderBrush = transparentBackground;
            };

            border.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter || e.Key == Key.Space)
                {
                    ActivateTab(capturedTab);
                    e.Handled = true;
                }
            };

            // Middle-click to close
            border.MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle && _tabs.Count > 1)
                {
                    e.Handled = true;
                    CloseTab(capturedTab);
                }
            };

            border.DragOver += (s, e) =>
            {
                if (TryGetDraggedTab(e.Data, out var draggedTab, out var sourceWindow, out _)
                    && draggedTab != capturedTab && sourceWindow != null)
                {
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                    return;
                }

                e.Effects = DragDropEffects.None;
                e.Handled = true;
            };

            border.Drop += (s, e) =>
            {
                if (!TryGetDraggedTab(e.Data, out var draggedTab, out var sourceWindow, out var payload))
                    return;

                if (draggedTab == capturedTab)
                {
                    if (payload != null)
                        TabDragCoordinator.AcceptDrop(payload);
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                    return;
                }

                bool insertAfter = e.GetPosition(border).X >= border.ActualWidth / 2;
                bool moved = sourceWindow == this
                    ? MoveTab(draggedTab, capturedTab, insertAfter)
                    : sourceWindow?.TransferTabTo(this, draggedTab, capturedTab, insertAfter, payload) == true;
                if (moved)
                {
                    e.Effects = DragDropEffects.Move;
                    e.Handled = true;
                }
            };

            return border;
        }

        private void TabBar_DragOver(object sender, DragEventArgs e)
        {
            if (!TryGetDraggedTab(e.Data, out var draggedTab, out var sourceWindow, out _))
                return;

            if (draggedTab == null || sourceWindow == null)
            {
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }

        private void TabBar_Drop(object sender, DragEventArgs e)
        {
            if (!TryGetDraggedTab(e.Data, out var draggedTab, out var sourceWindow, out var payload))
                return;

            if (sourceWindow == this)
            {
                // A blank portion of the same strip is a valid no-op target,
                // so the source must not mistake it for an outside drop.
                if (payload != null)
                    TabDragCoordinator.AcceptDrop(payload);
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
                return;
            }

            if (sourceWindow?.TransferTabTo(this, draggedTab, targetTab: null, insertAfter: true, payload: payload) == true)
            {
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
            }
        }

        private bool TryGetDraggedTab(IDataObject data, out AppTab tab)
            => TryGetDraggedTab(data, out tab, out _, out _);

        private bool TryGetDraggedTab(
            IDataObject data,
            out AppTab tab,
            out MainWindow sourceWindow,
            out TabDragPayload payload)
        {
            tab = null;
            sourceWindow = this;
            payload = null;

            if (TabDragCoordinator.TryGetPayload(data, out payload))
            {
                tab = payload.Tab;
                sourceWindow = payload.SourceWindow;
                return tab != null;
            }

            if (data == null || !data.GetDataPresent(TabDragDataFormat))
                return false;

            var tabId = data.GetData(TabDragDataFormat) as string;
            if (string.IsNullOrWhiteSpace(tabId))
                return false;

            tab = _tabs.FirstOrDefault(candidate => string.Equals(candidate.Id, tabId, StringComparison.Ordinal));
            return tab != null;
        }

        private bool MoveTab(AppTab draggedTab, AppTab targetTab, bool insertAfter)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return false;
            if (draggedTab == null || targetTab == null || draggedTab == targetTab)
                return false;

            int sourceIndex = _tabs.IndexOf(draggedTab);
            int targetIndex = _tabs.IndexOf(targetTab);
            if (sourceIndex < 0 || targetIndex < 0)
                return false;

            _tabs.RemoveAt(sourceIndex);
            if (sourceIndex < targetIndex)
                targetIndex--;

            int insertIndex = insertAfter ? targetIndex + 1 : targetIndex;
            insertIndex = Math.Max(0, Math.Min(insertIndex, _tabs.Count));

            _tabs.Insert(insertIndex, draggedTab);
            RebuildTabBar();
            return true;
        }

        private static bool HasExceededDragThreshold(Point startPoint, Point currentPoint)
        {
            return Math.Abs(currentPoint.X - startPoint.X) >= SystemParameters.MinimumHorizontalDragDistance ||
                   Math.Abs(currentPoint.Y - startPoint.Y) >= SystemParameters.MinimumVerticalDragDistance;
        }

        private static bool IsDescendantOf(DependencyObject descendant, DependencyObject ancestor)
        {
            var current = descendant;
            while (current != null)
            {
                if (current == ancestor)
                    return true;

                current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            }

            return false;
        }

        // 鈹€鈹€鈹€ Navigation (operates on active tab's frame) 鈹€鈹€

        private void Frame_Navigated(object sender, NavigationEventArgs e)
        {
            if (e.Content is EditorPage navigatedEditor)
            {
                if (sender is Frame navigatedFrame)
                {
                    if (!_frameEditors.TryGetValue(navigatedFrame, out var editors))
                    {
                        editors = new HashSet<EditorPage>();
                        _frameEditors[navigatedFrame] = editors;
                    }

                    editors.Add(navigatedEditor);
                }

                bool isActiveEditor = sender == _activeTab?.Frame && WindowState != WindowState.Minimized;
                navigatedEditor.SetHostActive(isActiveEditor);
                // A navigation completion racing window close must not reopen
                // close admission on an editor the close workflow has already
                // prepared. Visual host state still reflects the active frame;
                // only edit re-admission is suppressed until close settlement.
                if (isActiveEditor && !_windowCloseWorkflowActive)
                    navigatedEditor.ResumeDocumentInteraction();
            }

            if (sender == _activeTab?.Frame)
            {
                UpdateNavButtons();
                UpdateActiveTabInfo();
                RefreshSelectButtonVisualState();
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
                        ActiveFrame?.GoBack();
                        return Task.CompletedTask;
                    });
                if (navigated && wasDirty)
                    ShowToast(LocalizationService.Get("Main.FileAutoSaved"));

            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "\uE783", 3500);
                if (ActiveFrame?.Content is EditorPage editor)
                    editor.CancelClosePreparation();
            }
            finally
            {
                _navigationWorkflowActive = false;
            }
        }

        private void NavForward_Click(object sender, RoutedEventArgs e)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;
            if (ActiveFrame?.CanGoForward == true)
            {
                ActiveFrame.GoForward();
            }
        }

        private async void NavHome_Click(object sender, RoutedEventArgs e)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0 || ActiveFrame == null)
                return;

            _navigationWorkflowActive = true;
            try
            {
                using var timeout = new CancellationTokenSource(CloseWorkflowTimeout);
                if (ActiveFrame.Content is EditorPage editor)
                {
                    bool wasDirty = editor.IsDirty;
                    if (!await editor.PrepareForNavigationAsync(timeout.Token))
                        return;
                    if (wasDirty)
                        ShowToast(LocalizationService.Get("Main.FileAutoSaved"));
                    editor.SetHostActive(false);
                }
                ActiveFrame.Navigate(new HomePage());
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "\uE783", 3500);
                if (ActiveFrame?.Content is EditorPage editor)
                    editor.CancelClosePreparation();
            }
            finally
            {
                _navigationWorkflowActive = false;
            }
        }

        private void NewTab_Click(object sender, RoutedEventArgs e)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                return;
            AddNewHomeTab(activate: true);
        }

        private void UpdateActiveTabInfo()
        {
            if (_activeTab == null) return;
            if (ActiveFrame?.Content is HomePage)
            {
                _activeTab.Title = GetHomeTabTitle();
                _activeTab.Icon = "Home";
                _activeTab.FilePath = null;
            }
            else if (ActiveFrame?.Content is EditorPage ep && !string.IsNullOrEmpty(ep.CurrentPdfPath))
            {
                _activeTab.Title = Path.GetFileNameWithoutExtension(ep.CurrentPdfPath);
                _activeTab.FilePath = ep.CurrentPdfPath;
                _activeTab.Icon = "FileText";
            }
            RebuildTabBar();
        }

        public void RefreshActiveTabInfo()
        {
            UpdateActiveTabInfo();
        }

        // Called by HomePage/EditorPage to navigate the current tab to a file
        public void NavigateActiveTabToFile(string filePath, bool promptSaveAsAfterLoad = false, string pendingLibraryFolderId = null, bool isNotebookDraft = false)
        {
            if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0 || _activeTab == null)
                return;

            RecentFilesService.AddOrPromote(filePath);

            // Same open/reopen dedup as OpenFileInNewTab: when the path is
            // already open in this window the existing tab activates and the
            // current tab keeps its content instead of becoming a duplicate.
            int alreadyOpenIndex = FindOpenFileTabIndex(filePath);
            if (alreadyOpenIndex >= 0)
            {
                // Deliberate semantics: promptSaveAsAfterLoad,
                // pendingLibraryFolderId and isNotebookDraft only describe
                // how a NEW editor would load. Dedup creates no editor, so
                // they are discarded here — the already-open document keeps
                // its own state instead of being re-shaped by the repeated
                // open gesture.
                ActivateTab(_tabs[alreadyOpenIndex]);
                return;
            }

            var name = Path.GetFileNameWithoutExtension(filePath);
            _activeTab.Title = name;
            _activeTab.FilePath = filePath;
            _activeTab.Icon = "FileText";
            if (ActiveFrame?.Content is EditorPage currentEditor)
                currentEditor.SetHostActive(false);
            ActiveFrame?.Navigate(new EditorPage(filePath, promptSaveAsAfterLoad, pendingLibraryFolderId, isNotebookDraft));
            RebuildTabBar();
        }

        public void HandleFilePathChanged(string oldPath, string newPath)
        {
            if (string.IsNullOrWhiteSpace(oldPath) || string.IsNullOrWhiteSpace(newPath))
                return;

            foreach (var tab in _tabs.Where(tab =>
                         !string.IsNullOrWhiteSpace(tab.FilePath) &&
                         string.Equals(tab.FilePath, oldPath, StringComparison.OrdinalIgnoreCase)))
            {
                tab.FilePath = newPath;
                tab.Title = Path.GetFileNameWithoutExtension(newPath);
                tab.Icon = "FileText";

                if (tab.Frame?.Content is EditorPage editor)
                    editor.UpdateCurrentPdfPath(newPath);
            }

            if (_activeTab != null &&
                !string.IsNullOrWhiteSpace(_activeTab.FilePath) &&
                string.Equals(_activeTab.FilePath, newPath, StringComparison.OrdinalIgnoreCase))
            {
                UpdateActiveTabInfo();
            }
            else
            {
                RebuildTabBar();
            }
        }

        public void HandleActiveTabFilePathChanged(EditorPage sourceEditor, string oldPath, string newPath)
        {
            if (sourceEditor == null || string.IsNullOrWhiteSpace(newPath))
                return;

            var tab = _tabs.FirstOrDefault(candidate =>
                ReferenceEquals(candidate.Frame?.Content, sourceEditor) ||
                GetFrameEditors(candidate.Frame).Contains(sourceEditor));
            if (tab == null)
                return;

            tab.FilePath = newPath;
            tab.Title = Path.GetFileNameWithoutExtension(newPath);
            tab.Icon = "FileText";
            if (ReferenceEquals(tab, _activeTab))
                UpdateActiveTabInfo();
            else
                RebuildTabBar();
        }

        private void MainWindow_KeyDown(object sender, KeyEventArgs e)
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                return;

            // Alt disqualifies every shell chord below — none of them may
            // engage, and none may be owned: Ctrl+Alt+Tab is the Windows
            // persistent task switcher, and on AltGr layouts AltGr IS
            // Ctrl+Alt, so AltGr+T/W/Tab keypresses are text input or system
            // input the focused control/OS must still receive. Returning
            // before any e.Handled assignment lets the keypress bubble on
            // untouched instead of being eaten as a tab action.
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
                return;

            bool shiftDown = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
            if (e.Key == Key.T && shiftDown)
            {
                // The shell owns this chord whenever the branch matches —
                // even while a workflow gate refuses the action — so the
                // keypress can never leak into the focused control as stray
                // input mid-close/navigation.
                e.Handled = true;
                if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                    return;
                ReopenLastClosedTab();
            }
            else if (e.Key == Key.T)
            {
                // Same shell-ownership rule: the creation gate refuses the
                // action, not the chord.
                e.Handled = true;
                if (_windowCloseWorkflowActive || _navigationWorkflowActive || _tabCloseWorkflows.Count > 0)
                    return;
                AddNewHomeTab(activate: true);
            }
            else if (e.Key == Key.W && _tabs.Count > 0)
            {
                CloseTab(_activeTab);
                e.Handled = true;
            }
            else if (e.Key == Key.Tab && _tabs.Count > 1)
            {
                int currentIndex = Math.Max(0, _tabs.IndexOf(_activeTab));
                bool backwards = shiftDown;
                int nextIndex = (currentIndex + (backwards ? -1 : 1) + _tabs.Count) % _tabs.Count;
                ActivateTab(_tabs[nextIndex]);
                e.Handled = true;
            }
        }

        // 鈹€鈹€鈹€ Window State 鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€
        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            MaximizeIcon.Kind = WindowState == WindowState.Maximized ? "Restore" : "Square";
            if (ActiveFrame?.Content is EditorPage activeEditor)
            {
                activeEditor.SetHostActive(WindowState != WindowState.Minimized);
                // Minimize/restore input is still possible while the bounded
                // close handoff runs. Host activation is harmless, but edit
                // re-admission must wait until the window-close workflow has
                // either rolled the editor back or finished closing.
                if (!_windowCloseWorkflowActive && WindowState != WindowState.Minimized)
                    activeEditor.ResumeDocumentInteraction();
            }
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void MaximizeButton_Click(object sender, RoutedEventArgs e)
            => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_allowWindowClose)
            {
                base.OnClosing(e);
                return;
            }

            // WPF does not await an async override. Cancel this attempt and
            // complete the save/release protocol before requesting Close()
            // again, otherwise the process can exit while an older snapshot
            // is still in flight.
            e.Cancel = true;
            if (_windowCloseWorkflowActive)
                return;

            _windowCloseWorkflowActive = true;
            _windowCloseCts?.Dispose();
            _windowCloseCts = new CancellationTokenSource(CloseWorkflowTimeout);
            _ = CompleteWindowCloseAsync(_windowCloseCts.Token);
        }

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
                    .SelectMany(tab => GetFrameEditors(tab.Frame))
                    .Distinct()
                    .ToList();
                foreach (var tab in _tabs)
                {
                    if (tab.Frame?.Content is EditorPage currentEditor && !allEditors.Contains(currentEditor))
                        allEditors.Add(currentEditor);
                }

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
                        // Timeout-boundary race, the same task-state
                        // classification contract as the release waits below:
                        // the wait's cancellation edged out a prepare that
                        // COMPLETED in the same instant, so the completed task
                        // owns the outcome rather than the lost wait. A true
                        // result joins the prepared set below (the fired token
                        // then aborts the workflow at the next cancellation
                        // checkpoint and rollback re-admits it); false keeps
                        // the silent self-recovered abort; a fault rethrows
                        // into the outer catch. A genuine timeout (prepare
                        // still in flight) is deliberately not caught here:
                        // escalation never applies to the save phase.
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
                        // mid-disposal. The window workflow stays active while
                        // the bounded continuation either observes the native
                        // release settle or force-completes the close; a second
                        // OnClosing attempt is cancelled and cannot race a
                        // second DisposeAsync call.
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
                        // Timeout-boundary race: the filtered catch above owns
                        // the genuine timeout — the release is still in flight.
                        // Reaching this sibling means the wait's cancellation
                        // edged out a release that COMPLETED in the same
                        // instant, so the completed release owns the outcome,
                        // not the wait: re-awaiting either yields its real
                        // result (a successful race-completion is a released
                        // editor — recorded below so rollback removes its
                        // unrecoverable tab instead of stranding it behind a
                        // phantom SaveFailed toast) or rethrows its real fault,
                        // which the outer catch reports as the failure it is.
                        releaseCompleted = await releaseTask;
                    }
                    if (!releaseCompleted)
                        return;
                    releasedEditors.Add(editor);
                }

                QueueWindowCloseAfterProtocol(new WindowCloseDispatchContext(
                    preparedEditors,
                    releasedEditors,
                    forceCompletedEditors: null,
                    firstPreparedSuffixIndex: preparedEditors.Count));
                closeDispatched = true;
            }
            catch (Exception ex)
            {
                ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "\uE783", 3500);
            }
            finally
            {
                if (!closeDispatched)
                {
                    // During an active handoff, only a tab whose ENTIRE WPF
                    // frame-editor set has finished release is already dead as
                    // a unit; partially released frames still belong to the
                    // continuation, which is actively releasing their suffix.
                    // Activation repair caused by removing a dead active tab is
                    // visually allowed, but the window-close gate now suppresses
                    // ResumeDocumentInteraction at every shell entry point, so
                    // it cannot re-admit a prepared suffix editor during the
                    // handoff. On a real rollback (no handoff), WPF cannot
                    // surgically remove one released Page object from a Frame
                    // journal, so any tab containing a released editor is
                    // unrecoverable as a complete navigation context and must
                    // be removed through the history-recording funnel. Editors
                    // condemned only because they share such a frame must not
                    // be re-admitted: re-enabling input/autosave on an object
                    // whose owning frame is being discarded would create a
                    // detached live document. Their final saves have already
                    // completed; only their resource disposal is abandoned.
                    var zombieTabs = releaseHandoff
                        ? FindTabsWhoseEditorsAreAllIn(releasedEditors)
                        : FindTabsContainingAnyEditor(releasedEditors);
                    var editorsInZombieTabs = CollectEditorsForTabs(zombieTabs);

                    // A handoff is still an active close, not a rollback. The
                    // continuation owns the prepared suffix now and must keep
                    // its admission closed: escalation is allowed to abandon
                    // resource disposal precisely because every editor in this
                    // list already finished its final save and cannot mutate
                    // again. Re-admitting them here would make a later force-
                    // close potentially skip new unsaved edits.
                    if (!releaseHandoff)
                    {
                        foreach (var editor in preparedEditors)
                        {
                            if (releasesStarted.Contains(editor) ||
                                editorsInZombieTabs.Contains(editor))
                            {
                                continue;
                            }

                            // Per-item guard: a faulted cancel must not strand
                            // _windowCloseWorkflowActive (and its close gate).
                            TryCancelClosePreparation(editor);
                        }
                    }

                    // Editors whose release already settled are dead objects —
                    // a partial close failure must not leave them displayed as
                    // usable zombie tabs. The funnel is idempotent for this
                    // sweep: it checks membership before removal and is the
                    // only history-recording point, so a tab cannot be removed
                    // or recorded twice.
                    foreach (var tab in zombieTabs)
                        RemoveTabAfterResourcesReleased(tab);
                }

                if (!releaseHandoff && !closeDispatched)
                {
                    _windowCloseWorkflowActive = false;
                    _windowCloseCts?.Dispose();
                    _windowCloseCts = null;
                    // Zero-tab reseed: the rollback sweep above can drain
                    // the strip while the window-close gate is still up,
                    // which makes AddNewHomeTab's internal activation a
                    // no-op. With the gate now cleared, seed once and let
                    // the shell-owned repair select it deterministically.
                    if (_tabs.Count == 0)
                        AddNewHomeTab(activate: true);
                    // A tab close that finished while the window-close
                    // gate was up may have deferred replacement activation.
                    // Re-sync it only on the failure/rollback path; the
                    // dispatched re-close owns the successful path. Once a
                    // re-close has been queued its DispatcherOperation
                    // observer owns failure settlement, while a successful
                    // operation ends the window, so the workflow gate must
                    // remain up in the meantime instead of admitting a
                    // competing close workflow.
                    EnsureActiveTabSelection();
                }
            }
        }

        /// <summary>
        /// Immutable snapshot of the close-protocol outcome that a queued
        /// dispatcher close must be able to settle even after the workflow
        /// method that queued it has already returned. The sets are copied:
        /// asynchronous observation must never race a continuation local that
        /// is still being mutated by release bookkeeping.
        /// </summary>
        private sealed class WindowCloseDispatchContext
        {
            public WindowCloseDispatchContext(
                IReadOnlyList<EditorPage> preparedEditors,
                IEnumerable<EditorPage> releasedEditors,
                IEnumerable<EditorPage> forceCompletedEditors,
                int firstPreparedSuffixIndex)
            {
                PreparedEditors = preparedEditors?.ToArray() ?? Array.Empty<EditorPage>();
                ReleasedEditors = new HashSet<EditorPage>(
                    releasedEditors ?? Enumerable.Empty<EditorPage>());
                ForceCompletedEditors = new HashSet<EditorPage>(
                    forceCompletedEditors ?? Enumerable.Empty<EditorPage>());
                FirstPreparedSuffixIndex = firstPreparedSuffixIndex;
            }

            public IReadOnlyList<EditorPage> PreparedEditors { get; }
            public HashSet<EditorPage> ReleasedEditors { get; }
            public HashSet<EditorPage> ForceCompletedEditors { get; }
            public int FirstPreparedSuffixIndex { get; }
        }

        /// <summary>
        /// Queues the real close after the save/release protocol. The latch is
        /// armed only inside the queued callback: if the dispatcher cannot
        /// accept the callback, the failed enqueue must not leave a bypass
        /// armed for the next user close. The queue hop also lets the close
        /// workflow unwind before the second <see cref="Window.Close"/> enters
        /// <see cref="OnClosing"/>. Unlike the enqueue failure itself, an
        /// aborted/faulted operation is asynchronous from the caller's point
        /// of view; retaining and observing the operation is therefore part of
        /// the close protocol rather than merely diagnostic bookkeeping.
        /// </summary>
        private void QueueWindowCloseAfterProtocol(WindowCloseDispatchContext dispatchContext)
        {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                throw new InvalidOperationException(
                    "The window re-close could not be queued on the dispatcher.");
            }

            System.Windows.Threading.DispatcherOperation closeOperation =
                Dispatcher.InvokeAsync(
                    () =>
                    {
                        _allowWindowClose = true;
                        Close();
                    },
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            _ = ObserveWindowCloseDispatcherOperationAsync(closeOperation, dispatchContext);
        }

        /// <summary>
        /// Observes the queued close without letting an already-settled
        /// operation re-enter rollback synchronously inside
        /// <see cref="QueueWindowCloseAfterProtocol"/>. A normal close makes
        /// the window itself terminal; an abort/fault (or a callback that
        /// returns without actually closing) otherwise leaves released editors
        /// displayed as zombies and, for the handoff path, can leave the close
        /// workflow gate stuck forever.
        /// </summary>
        private async Task ObserveWindowCloseDispatcherOperationAsync(
            System.Windows.Threading.DispatcherOperation closeOperation,
            WindowCloseDispatchContext dispatchContext)
        {
            try
            {
                // DispatcherOperation.Task may already be faulted when the
                // observer is attached. Always yield first so rollback never
                // runs synchronously inside the close workflow's queue call.
                await Task.Yield();

                Exception dispatchFailure = null;
                try
                {
                    await closeOperation.Task.ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    dispatchFailure = ex;
                }

                // A partially torn-down window is already terminal even if the
                // operation technically faulted/aborted after Close crossed
                // the boundary. There is no live shell left to recover.
                if (_windowCloseCompleted)
                    return;

                if (dispatchFailure is OperationCanceledException &&
                    closeOperation.Status == System.Windows.Threading.DispatcherOperationStatus.Aborted)
                {
                    dispatchFailure = new InvalidOperationException(
                        "The queued window close was aborted before it could run.",
                        dispatchFailure);
                }

                if (dispatchFailure == null &&
                    closeOperation.Status != System.Windows.Threading.DispatcherOperationStatus.Completed)
                {
                    dispatchFailure = new InvalidOperationException(
                        $"The queued window close ended in unexpected dispatcher state '{closeOperation.Status}'.");
                }

                // Close() returning normally is not by itself proof that the
                // window closed: a stray cancellation outside this protocol
                // would otherwise be indistinguishable from success and would
                // wedge the shell behind the still-armed workflow gate.
                if (dispatchFailure == null)
                {
                    dispatchFailure = new InvalidOperationException(
                        "The queued window close completed without closing the window.");
                }

                HandleFailedWindowCloseDispatch(dispatchContext, dispatchFailure);
            }
            catch (Exception ex)
            {
                // This observer is deliberately fire-and-forget so the close
                // workflow cannot be re-entered through its own completion.
                // Rollback itself is best-effort after terminal resource loss,
                // but a failure here must never become an unobserved task
                // fault; the marker clearing inside the handler is in finally.
                Debug.WriteLine($"[MainWindow] Window close dispatch observation failed: {ex}");
            }
        }

        /// <summary>
        /// Settles a queued close that failed after the workflow had already
        /// committed to asynchronous dispatch. The latch is always disarmed,
        /// terminal/dead editors are swept through the same classification-
        /// aware rollback used by the release continuation, and the workflow
        /// marker is cleared in finally so the shell cannot wedge behind a
        /// close that will never happen.
        /// </summary>
        private void HandleFailedWindowCloseDispatch(
            WindowCloseDispatchContext dispatchContext,
            Exception dispatchFailure)
        {
            if (_windowCloseCompleted)
                return;

            try
            {
                _allowWindowClose = false;
                ShowToast(
                    LocalizationService.Format("Editor.SaveFailed", dispatchFailure.Message),
                    "\uE783",
                    3500);
                SweepTerminalWindowCloseRollback(
                    dispatchContext.PreparedEditors,
                    dispatchContext.ReleasedEditors,
                    dispatchContext.ForceCompletedEditors,
                    dispatchContext.FirstPreparedSuffixIndex);
            }
            finally
            {
                _windowCloseWorkflowActive = false;
                _windowCloseCts?.Dispose();
                _windowCloseCts = null;
                // Same zero-tab repair as every other window-close rollback:
                // removing zombie frames can drain the strip while activation
                // is still suppressed by the close gate.
                if (_tabs.Count == 0)
                    AddNewHomeTab(activate: true);
                EnsureActiveTabSelection();
            }
        }

        /// <summary>
        /// Shared terminal rollback for a window close that cannot complete
        /// after some editors have already become unrecoverable. Released and
        /// force-completed editors are dead; because WPF cannot remove one
        /// retained Page object surgically from a Frame journal, any frame
        /// containing either kind is removed as a whole through the exactly-
        /// once history funnel. Prepared suffix editors outside those doomed
        /// frames never entered native cleanup and are honestly re-admitted;
        /// co-frame survivors stay admission-closed because re-enabling input
        /// on an object whose frame is being discarded would create a detached
        /// live document. Their final saves are already durable.
        /// </summary>
        private void SweepTerminalWindowCloseRollback(
            IReadOnlyList<EditorPage> preparedEditors,
            HashSet<EditorPage> releasedEditors,
            HashSet<EditorPage> forceCompletedEditors,
            int firstPreparedSuffixIndex)
        {
            var terminalEditors = new HashSet<EditorPage>(
                releasedEditors ?? Enumerable.Empty<EditorPage>());
            terminalEditors.UnionWith(forceCompletedEditors ?? Enumerable.Empty<EditorPage>());
            var zombieTabs = FindTabsContainingAnyEditor(terminalEditors);
            var editorsInZombieTabs = CollectEditorsForTabs(zombieTabs);

            preparedEditors ??= Array.Empty<EditorPage>();
            int firstIndex = Math.Max(0, Math.Min(firstPreparedSuffixIndex, preparedEditors.Count));
            for (int i = firstIndex; i < preparedEditors.Count; i++)
            {
                if (terminalEditors.Contains(preparedEditors[i]) ||
                    editorsInZombieTabs.Contains(preparedEditors[i]))
                {
                    continue;
                }

                TryCancelClosePreparation(preparedEditors[i]);
            }

            // The funnel is idempotent for this sweep: it checks membership
            // before removal and is the only history-recording point, so a
            // zombie tab cannot be removed or recorded twice.
            foreach (var tab in zombieTabs)
                RemoveTabAfterResourcesReleased(tab);
        }

        /// <summary>
        /// Applies the window-close analogue of tab-close force completion.
        /// Unlike a tab close there is no individual survivor tab to remove:
        /// the entire window is the resource boundary, so after the bounded
        /// escalation the shell stops waiting and proceeds with the close. The
        /// incomplete native release remains orphaned in the background —
        /// leaked-but-abandoned in exactly the same end state as process exit.
        /// This is data-safe only because every editor admitted to the release
        /// phase already completed its final save and the handoff deliberately
        /// keeps close admission closed; escalation never applies to saving.
        /// Recording the editor keeps a failed close dispatch honest too: if
        /// queueing itself faults, rollback treats the abandoned editor as
        /// unrecoverable rather than re-admitting a half-disposed document.
        /// </summary>
        private void ForceCompleteHungWindowClose(
            IReadOnlyList<EditorPage> preparedEditors,
            int forceCompletedIndex,
            HashSet<EditorPage> releasedEditors,
            HashSet<EditorPage> forceCompletedEditors)
        {
            EditorPage editor = preparedEditors[forceCompletedIndex];
            forceCompletedEditors.Add(editor);
            Debug.WriteLine(
                "[MainWindow] Window-close release escalation elapsed; proceeding with the close while the native release remains abandoned.");
            QueueWindowCloseAfterProtocol(new WindowCloseDispatchContext(
                preparedEditors,
                releasedEditors,
                forceCompletedEditors,
                firstPreparedSuffixIndex: forceCompletedIndex + 1));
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
                // This continuation is only started from UI-thread workflow
                // code. ConfigureAwait(true) resumes through WPF's dispatcher
                // synchronization context, so suffix releases never start on
                // a thread-pool continuation while touching frame/page visuals.
                // The first CloseWorkflowTimeout already elapsed inside
                // CompleteWindowCloseAsync; this one shared escalation budget
                // bounds the total additional wait rather than multiplying it
                // by editor count.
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
                    ForceCompleteHungWindowClose(
                        preparedEditors,
                        releaseIndex,
                        releasedEditors,
                        forceCompletedEditors);
                    return;
                }
                catch (OperationCanceledException)
                {
                    // Timeout-boundary race, identical to the tab-close
                    // contract: cancellation edged out a release that had
                    // already completed, so the completed task owns its real
                    // result/fault. This re-await cannot hang — the filtered
                    // catch above is the only branch for a still-in-flight task.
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
                        ForceCompleteHungWindowClose(
                            preparedEditors,
                            i,
                            releasedEditors,
                            forceCompletedEditors);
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

                QueueWindowCloseAfterProtocol(new WindowCloseDispatchContext(
                    preparedEditors,
                    releasedEditors,
                    forceCompletedEditors,
                    firstPreparedSuffixIndex: preparedEditors.Count));
            }
            catch (Exception ex)
            {
                try
                {
                    await Dispatcher.InvokeAsync(
                        () =>
                        {
                            ShowToast(LocalizationService.Format("Editor.SaveFailed", ex.Message), "\uE783", 3500);

                            // The suffix was prepared but never released — a
                            // timeout/failure must not strand those editors in
                            // a close-preparation state or leave them half-
                            // detached. Use the same terminal classification
                            // sweep as asynchronous close-dispatch failure:
                            // released/force-completed editors are dead, co-
                            // frame journal survivors are condemned with the
                            // frame, and only never-released suffix editors
                            // outside those frames are re-admitted.
                            SweepTerminalWindowCloseRollback(
                                preparedEditors,
                                releasedEditors,
                                forceCompletedEditors,
                                firstPreparedSuffixIndex: releaseIndex + 1);
                        },
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
                finally
                {
                    await Dispatcher.InvokeAsync(
                        () =>
                        {
                            _windowCloseWorkflowActive = false;
                            _windowCloseCts?.Dispose();
                            _windowCloseCts = null;
                            // Same zero-tab reseed as the initial rollback path:
                            // the sweep above can drain the strip while the
                            // close gate is still up.
                            if (_tabs.Count == 0)
                                AddNewHomeTab(activate: true);
                            EnsureActiveTabSelection();
                        },
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
        }

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(WndProc);

            // Enforce transparent icon at Win32 level
            try
            {
                var iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "app-icon.ico");
                if (File.Exists(iconPath))
                {
                    const int IMAGE_ICON = 1;
                    const int LR_LOADFROMFILE = 0x00000010;
                    const int LR_SHARED = 0x00008000;
                    const int WM_SETICON = 0x0080;
                    const int ICON_SMALL = 0;
                    const int ICON_BIG = 1;

                    // Fetch the absolute maximum icons internally to force extreme clarity and size
                    IntPtr hIconSmall = LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, 64, 64, LR_LOADFROMFILE | LR_SHARED);
                    IntPtr hIconBig = LoadImage(IntPtr.Zero, iconPath, IMAGE_ICON, 256, 256, LR_LOADFROMFILE | LR_SHARED);

                    if (hIconSmall != IntPtr.Zero) SendMessage(handle, WM_SETICON, (IntPtr)ICON_SMALL, hIconSmall);
                    if (hIconBig != IntPtr.Zero) SendMessage(handle, WM_SETICON, (IntPtr)ICON_BIG, hIconBig);
                }
            }
            catch { }

            EnableAcrylicBlur(handle);

            // Allow drag-drop messages through UIPI (fixes blocked drops when running elevated)
            ChangeWindowMessageFilterEx(handle, 0x0233, 1, IntPtr.Zero); // WM_DROPFILES
            ChangeWindowMessageFilterEx(handle, 0x004A, 1, IntPtr.Zero); // WM_COPYDATA
            ChangeWindowMessageFilterEx(handle, 0x0049, 1, IntPtr.Zero); // WM_COPYGLOBALDATA
            DragDrop.AddPreviewDropHandler(this, Window_Drop);
            DragDrop.AddPreviewDragOverHandler(this, Window_DragOver);
            DragDrop.AddPreviewDragEnterHandler(this, Window_DragEnter);
        }



        // 鈹€鈹€鈹€ Header Toolbar Buttons 鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€
        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_GETMINMAXINFO)
            {
                UpdateMaximizedBounds(hwnd, lParam);
                handled = true;
            }

            return IntPtr.Zero;
        }

        private static void UpdateMaximizedBounds(IntPtr hwnd, IntPtr lParam)
        {
            var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero)
                return;

            var monitorInfo = new MONITORINFO
            {
                cbSize = Marshal.SizeOf<MONITORINFO>()
            };

            if (!GetMonitorInfo(monitor, ref monitorInfo))
                return;

            var minMaxInfo = Marshal.PtrToStructure<MINMAXINFO>(lParam);
            var workArea = monitorInfo.rcWork;
            var monitorArea = monitorInfo.rcMonitor;

            minMaxInfo.ptMaxPosition.x = workArea.left - monitorArea.left;
            minMaxInfo.ptMaxPosition.y = workArea.top - monitorArea.top;
            minMaxInfo.ptMaxSize.x = workArea.right - workArea.left;
            minMaxInfo.ptMaxSize.y = workArea.bottom - workArea.top;
            minMaxInfo.ptMaxTrackSize.x = minMaxInfo.ptMaxSize.x;
            minMaxInfo.ptMaxTrackSize.y = minMaxInfo.ptMaxSize.y;

            Marshal.StructureToPtr(minMaxInfo, lParam, false);
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ActiveFrame?.Content is HomePage home)
            {
                home.Filter(SearchBox.Text);
            }
        }

        private void SelectButton_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveFrame?.Content is HomePage home)
            {
                home.ToggleSelectionMode();
                RefreshSelectButtonVisualState();
                ShowToast(home.IsSelectionMode ? LocalizationService.Get("Main.SelectionEnabled") : LocalizationService.Get("Main.SelectionDisabled"), "\uE762");
                return;
            }

            if (ActiveFrame?.Content is EditorPage editor)
            {
                editor.ToggleSelectionMode();
                RefreshSelectButtonVisualState();
                ShowToast(editor.IsSelectionMode ? LocalizationService.Get("Main.SelectionEnabled") : LocalizationService.Get("Main.SelectionDisabled"), "\uE762");
            }
        }

        private void SortButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.ContextMenu != null)
            {
                btn.ContextMenu.PlacementTarget = btn;
                btn.ContextMenu.IsOpen = true;
            }
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.ContextMenu != null)
            {
                btn.ContextMenu.PlacementTarget = btn;
                btn.ContextMenu.IsOpen = true;
            }
        }

        private void SortByName_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveFrame?.Content is HomePage home)
            {
                home.SortByName();
            }
        }

        private void SortByDate_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveFrame?.Content is HomePage home)
            {
                home.SortByDate();
            }
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            OpenSettingsDialog();
        }

        private async void CheckForUpdates_Click(object sender, RoutedEventArgs e)
            => await CheckForUpdatesAsync(interactive: true);

        private async Task CheckForUpdatesAsync(bool interactive)
        {
            if (_isUpdateCheckInProgress || _windowCloseWorkflowActive)
                return;

            _isUpdateCheckInProgress = true;
            CheckForUpdatesMenuItem.IsEnabled = false;
            CheckForUpdatesMenuItem.Header =
                LocalizationService.Get("Main.CheckingForUpdates");
            var requestCts = new CancellationTokenSource();
            _updateCheckCts = requestCts;

            try
            {
                Version installedVersion =
                    Assembly.GetEntryAssembly()?.GetName().Version ??
                    Version.Parse(ProductInfo.Version);
                UpdateCheckResult result = await _updateCheckService.CheckAsync(
                    installedVersion,
                    requestCts.Token);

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
                if (!result.IsUpdateAvailable)
                {
                    await DialogService.ShowInfoAsync(
                        this,
                        LocalizationService.Get("Main.UpToDateTitle"),
                        string.Format(
                            LocalizationService.Get("Main.UpToDateMessage"),
                            installedDisplay));
                    return;
                }

                bool canInstall = result.Installer != null && UpdateCheckService.IsInstalledCopy();
                string updateMessage = LocalizationService.Format("Main.UpdateAvailableMessage",
                    installedDisplay, FormatDisplayVersion(result.LatestVersion));
                if (canInstall)
                    updateMessage += "\n\n" + LocalizationService.Get("Main.UpdateInstallerMessage");
                bool? openRelease = await DialogService.ShowDialogAsync(
                    this,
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
                    OpenTrustedReleasePage(result.ReleaseUri);
                }
            }
            catch (OperationCanceledException) when (requestCts.IsCancellationRequested)
            {
                // The window is closing; do not create another owner-modal dialog.
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
                if (!interactive || requestCts.IsCancellationRequested || _windowCloseWorkflowActive)
                    return;
                await DialogService.ShowErrorAsync(
                    this,
                    LocalizationService.Get("Main.UpdateCheckFailedTitle"),
                    GetUpdateCheckFailureMessage(ex));
            }
            finally
            {
                requestCts.Dispose();
                if (ReferenceEquals(_updateCheckCts, requestCts))
                    _updateCheckCts = null;

                _isUpdateCheckInProgress = false;
                CheckForUpdatesMenuItem.IsEnabled = true;
                CheckForUpdatesMenuItem.Header = _lastNotifiedUpdate == null
                    ? LocalizationService.Get("Main.CheckForUpdates")
                    : LocalizationService.Get("Main.UpdateAvailableTitle");
            }
        }

        private async Task InstallUpdateAsync(UpdateCheckResult result, CancellationToken cancellationToken)
        {
            CheckForUpdatesMenuItem.Header = LocalizationService.Get("Main.DownloadingUpdate");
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
                await DialogService.ShowErrorAsync(this, LocalizationService.Get("Common.Error"),
                    LocalizationService.Get("Main.UpdateInstallFailed"));
            }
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

        private static string FormatDisplayVersion(Version version)
        {
            return version.Revision > 0 ? version.ToString(4) : version.ToString(3);
        }

        private async void About_Click(object sender, RoutedEventArgs e)
        {
            await DialogService.ShowInfoAsync(this, LocalizationService.Get("Main.AboutTitle"), LocalizationService.Get("Main.AboutMessage"));
        }

        // 鈹€鈹€鈹€ Toast 鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€
        private enum ToastIconKind
        {
            Check
        }

        public async void ShowToast(string message, string icon = null, int durationMs = 2500)
        {
            _toastCts?.Cancel();
            _toastCts?.Dispose();
            _toastCts = new CancellationTokenSource();
            CancellationToken toastToken = _toastCts.Token;

            ToastIcon.Kind = string.IsNullOrWhiteSpace(icon) ? nameof(ToastIconKind.Check) : icon;
            ToastText.Text = message;
            ToastBorder.Visibility = Visibility.Visible;

            TimeSpan fadeInDuration = ThemeService.GetAnimationDuration(TimeSpan.FromMilliseconds(220));
            if (fadeInDuration == TimeSpan.Zero)
            {
                ToastBorder.BeginAnimation(OpacityProperty, null);
                ToastBorder.Opacity = 1;
            }
            else
            {
                var fadeIn = new DoubleAnimation(0, 1, fadeInDuration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                ToastBorder.BeginAnimation(OpacityProperty, fadeIn);
            }

            try
            {
                await Task.Delay(durationMs, toastToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            TimeSpan fadeOutDuration = ThemeService.GetAnimationDuration(TimeSpan.FromMilliseconds(350));
            if (fadeOutDuration == TimeSpan.Zero)
            {
                ToastBorder.BeginAnimation(OpacityProperty, null);
                ToastBorder.Opacity = 0;
                ToastBorder.Visibility = Visibility.Collapsed;
            }
            else
            {
                var fadeOut = new DoubleAnimation(1, 0, fadeOutDuration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
                };
                fadeOut.Completed += (s, ev) => ToastBorder.Visibility = Visibility.Collapsed;
                ToastBorder.BeginAnimation(OpacityProperty, fadeOut);
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr LoadImage(IntPtr hInst, string lpszName, int uType, int cxDesired, int cyDesired, int fuLoad);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);

        [DllImport("user32.dll")]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr pChangeFilterStruct);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

        // 鈹€鈹€鈹€ Acrylic Blur (Glassmorphism) 鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€鈹€
        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT ptReserved;
            public POINT ptMaxSize;
            public POINT ptMaxPosition;
            public POINT ptMinTrackSize;
            public POINT ptMaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public int GradientColor;
            public int AnimationId;
        }

        private void EnableAcrylicBlur(IntPtr handle)
        {
            // Keep an opaque client area (no Acrylic/Mica) and round the Win11 frame.
            int backdropType = 1; // DWMSBT_NONE
            DwmSetWindowAttribute(handle, 38, ref backdropType, Marshal.SizeOf(typeof(int)));
            int cornerPreference = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(handle, 33, ref cornerPreference, Marshal.SizeOf(typeof(int)));
        }
    }
}
