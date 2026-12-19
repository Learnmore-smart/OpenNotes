(() => {
  "use strict";

  const root = document.documentElement;
  const appWindow = document.getElementById("appWindow");
  const homeView = document.getElementById("homeView");
  const editorView = document.getElementById("editorView");
  const homeModeButton = document.getElementById("homeModeButton");
  const editorModeButton = document.getElementById("editorModeButton");
  const themeButtons = Array.from(document.querySelectorAll(".theme-choice"));
  const sidebarQaButton = document.getElementById("sidebarQaButton");
  const searchQaButton = document.getElementById("searchQaButton");
  const toastQaButton = document.getElementById("toastQaButton");
  const motionQaButton = document.getElementById("motionQaButton");
  const navHomeButton = document.getElementById("navHomeButton");
  const documentScroll = document.getElementById("documentScroll");
  const pagesStack = document.getElementById("pagesStack");
  const pageNumberInput = document.getElementById("pageNumberInput");
  const pageCountLabel = document.getElementById("pageCountLabel");
  const zoomLabel = document.getElementById("zoomLabel");
  const sidebarCollapseButton = document.getElementById("sidebarCollapseButton");
  const documentSidebar = document.getElementById("documentSidebar");
  const sidebarCollapsibleContent = document.getElementById("sidebarCollapsibleContent");
  const sidebarTitle = document.getElementById("sidebarTitle");
  const searchPanel = document.getElementById("searchPanel");
  const documentSearchInput = document.getElementById("documentSearchInput");
  const searchResults = Array.from(document.querySelectorAll(".search-result"));
  const searchStatus = document.getElementById("searchStatus");
  const toastExample = document.getElementById("toastExample");
  const toastText = document.getElementById("toastText");
  const librarySearchInput = document.getElementById("librarySearchInput");
  const librarySearchStatus = document.getElementById("librarySearchStatus");
  const tileGrid = document.getElementById("tileGrid");
  const tiles = Array.from(document.querySelectorAll(".tile"));
  const homeEmptyState = document.getElementById("homeEmptyState");
  const clearLibrarySearchButton = document.getElementById("clearLibrarySearchButton");
  const selectModeButton = document.getElementById("selectModeButton");
  const selectionBar = document.getElementById("selectionBar");
  const selectionSummary = document.getElementById("selectionSummary");
  const selectAllButton = document.getElementById("selectAllButton");
  const clearSelectionButton = document.getElementById("clearSelectionButton");
  const moveSelectionButton = document.getElementById("moveSelectionButton");
  const doneSelectionButton = document.getElementById("doneSelectionButton");
  const tabStrip = document.querySelector(".tab-strip");
  const tabStripStatus = document.getElementById("tabStripStatus");
  const newTabButton = document.querySelector(".new-tab-button");
  const toolbarScrollers = Array.from(document.querySelectorAll(".toolbar-scroll"));
  const reduceMotionQuery = typeof window.matchMedia === "function"
    ? window.matchMedia("(prefers-reduced-motion: reduce)")
    : { matches: false };

  const state = {
    view: "home",
    theme: "light",
    page: 1,
    pageCount: document.querySelectorAll(".pdf-page").length || 4,
    zoom: 100,
    sidebarCollapsed: false,
    selectionMode: false,
    selectedTiles: new Set(),
    motionReduced: false,
    toastVisible: false,
    toastAutoTimer: 0,
    toastHideTimer: 0,
    toastShowFrame: 0
  };

  const documentTabModel = {
    tabs: [],
    activeId: null,
    closedTabs: [],
    nextTabSerial: 1
  };
  // Matches the native closed-tab history cap; oldest entries are dropped.
  const CLOSED_TAB_HISTORY_LIMIT = 25;
  let pendingDocumentPageRestore = null;

  function isTypingTarget(target) {
    if (!(target instanceof HTMLElement))
      return false;
    return target instanceof HTMLInputElement ||
      target instanceof HTMLTextAreaElement ||
      target instanceof HTMLSelectElement ||
      target.isContentEditable;
  }

  function motionIsReduced() {
    return state.motionReduced || reduceMotionQuery.matches;
  }

  function setPressed(button, pressed) {
    if (!button)
      return;
    button.classList.toggle("is-active", pressed);
    button.setAttribute("aria-pressed", pressed ? "true" : "false");
  }

  function isElementHidden(element) {
    if (!(element instanceof Element))
      return false;
    if (!element.isConnected || element.closest("[hidden]"))
      return true;
    if (typeof element.checkVisibility === "function") {
      try {
        return !element.checkVisibility({ checkVisibilityCSS: true });
      } catch {
        try {
          return !element.checkVisibility();
        } catch {
          // Fall through to the computed-style walk for nonstandard hosts.
        }
      }
    }

    let current = element;
    while (current instanceof Element) {
      const style = window.getComputedStyle(current);
      if (style.display === "none" || style.visibility === "hidden" || style.visibility === "collapse")
        return true;
      current = current.parentElement;
    }
    return false;
  }

  function focusWhenVisible(element) {
    if (!(element instanceof HTMLElement))
      return;
    requestAnimationFrame(() => {
      if (!isElementHidden(element))
        element.focus({ preventScroll: true });
    });
  }

  function focusWhenVisibleUnlessRedirected(element, previouslyFocusedElement) {
    if (!(element instanceof HTMLElement))
      return;
    requestAnimationFrame(() => {
      if (isElementHidden(element))
        return;
      const currentElement = document.activeElement;
      const focusWasRedirected = currentElement instanceof HTMLElement &&
        currentElement !== document.body &&
        currentElement !== previouslyFocusedElement &&
        !isElementHidden(currentElement);
      if (!focusWasRedirected)
        element.focus({ preventScroll: true });
    });
  }

  function viewElement(view) {
    return view === "editor" ? editorView : homeView;
  }

  function setView(view, options = {}) {
    const nextView = view === "editor" ? "editor" : "home";
    if (nextView === "editor" && !activeTabSupportsEditor()) {
      showToast(editorEntryBlockedMessage(), { transient: true });
      return false;
    }

    const activeElement = document.activeElement;
    const activeView = activeElement instanceof Element
      ? activeElement.closest(".view")
      : null;
    const nextViewElement = viewElement(nextView);
    const focusInsideHomeToolbar = nextView === "editor" &&
      activeElement instanceof Element &&
      Boolean(activeElement.closest(".home-toolbar"));
    const focusWouldBeHidden = (activeView instanceof Element && activeView !== nextViewElement) ||
      focusInsideHomeToolbar;
    const previousView = state.view;

    // Collapse editor-scoped search whenever the target surface is not the
    // Editor, regardless of the recorded previous view. Keying off the panel
    // rather than the bookkeeping keeps aria-pressed/expanded from leaking
    // across a Home round trip even if a transition path ever bypasses the
    // previous-view bookkeeping.
    if (nextView !== "editor" && !searchPanel.hidden)
      setSearchVisible(false);
    if (previousView === "home" && nextView !== "home")
      setSelectionMode(false);

    state.view = nextView;
    appWindow.dataset.view = state.view;
    homeView.hidden = state.view !== "home";
    editorView.hidden = state.view !== "editor";
    setPressed(homeModeButton, state.view === "home");
    setPressed(editorModeButton, state.view === "editor");

    if (state.view === "home")
      navHomeButton.setAttribute("aria-current", "page");
    else
      navHomeButton.removeAttribute("aria-current");

    if (state.view === "editor") {
      requestAnimationFrame(() => {
        // A same-frame switch back Home must not consume the deferred page
        // restore or measure editor geometry that is no longer surfacing;
        // the later Home pass schedules its own overflow update.
        if (state.view !== "editor")
          return;
        autoCollapseSidebarForNarrowLayout();
        applyPageWidth();
        if (pendingDocumentPageRestore !== null) {
          const pendingPage = pendingDocumentPageRestore;
          pendingDocumentPageRestore = null;
          goToPage(pendingPage, { preserveSearchActive: true });
        }
        updateOverflowAffordances();
      });
    } else {
      requestAnimationFrame(updateOverflowAffordances);
    }

    if (options.moveFocus === true)
      focusWhenVisible(nextViewElement);
    else if (focusWouldBeHidden)
      focusWhenVisibleUnlessRedirected(nextViewElement, activeElement);
    return true;
  }

  function setTheme(theme) {
    const nextTheme = ["light", "dark", "high-contrast"].includes(theme) ? theme : "light";
    state.theme = nextTheme;
    root.dataset.theme = nextTheme;
    themeButtons.forEach((button) => {
      const active = button.dataset.themeChoice === nextTheme;
      setPressed(button, active);
    });
  }

  function cycleTheme() {
    const order = ["light", "dark", "high-contrast"];
    const index = order.indexOf(state.theme);
    setTheme(order[(index + 1) % order.length]);
  }

  function cancelToastWork() {
    window.clearTimeout(state.toastAutoTimer);
    window.clearTimeout(state.toastHideTimer);
    if (state.toastShowFrame) {
      window.cancelAnimationFrame(state.toastShowFrame);
      state.toastShowFrame = 0;
    }
  }

  function showToast(message, options = {}) {
    const transient = options.transient === true;
    cancelToastWork();
    toastExample.hidden = false;
    // Clear and restore the live-region text in separate frames so repeated
    // identical messages still produce a real text mutation for assistive tech.
    toastText.textContent = "";
    state.toastVisible = true;
    appWindow.classList.add("toast-open");
    setPressed(toastQaButton, true);

    state.toastShowFrame = requestAnimationFrame(() => {
      state.toastShowFrame = 0;
      if (state.toastVisible && !toastExample.hidden) {
        toastText.textContent = message;
        toastExample.classList.add("is-visible");
      }
    });

    if (transient) {
      // Reduced motion shortens animation, never reading time: the transient
      // display duration stays constant regardless of motion preference.
      state.toastAutoTimer = window.setTimeout(() => {
        hideToast();
      }, 2600);
    }
  }

  function hideToast() {
    window.clearTimeout(state.toastAutoTimer);
    if (state.toastShowFrame) {
      window.cancelAnimationFrame(state.toastShowFrame);
      state.toastShowFrame = 0;
    }

    state.toastVisible = false;
    setPressed(toastQaButton, false);
    toastExample.classList.remove("is-visible");

    window.clearTimeout(state.toastHideTimer);
    const delay = motionIsReduced() ? 20 : 180;
    state.toastHideTimer = window.setTimeout(() => {
      if (!state.toastVisible) {
        toastExample.hidden = true;
        appWindow.classList.remove("toast-open");
      }
    }, delay);
  }

  function toggleToast() {
    if (state.toastVisible && !toastExample.hidden) {
      hideToast();
    } else {
      showToast("Changes saved", { transient: false });
    }
  }

  function normalizedDocumentPage(page) {
    return Math.min(state.pageCount, Math.max(1, Number(page) || 1));
  }

  function normalizedDocumentZoom(zoom) {
    const numericZoom = Number(zoom);
    if (!Number.isFinite(numericZoom))
      return 100;
    return Math.min(200, Math.max(50, Math.round(numericZoom / 10) * 10));
  }

  // Browsers report wheel deltas in pixels (deltaMode 0), lines (1), or
  // pages (2). Treating every unit as pixels makes line-mode input crawl
  // and page-mode input jump, so both wheel-driven surfaces normalize the
  // vertical component to approximate pixels before acting on it.
  const WHEEL_LINE_HEIGHT_PIXELS = 16;

  function normalizedWheelDeltaY(event, pageExtentPixels) {
    if (event.deltaMode === 1)
      return event.deltaY * WHEEL_LINE_HEIGHT_PIXELS;
    if (event.deltaMode === 2)
      return event.deltaY * Math.max(1, pageExtentPixels);
    return event.deltaY;
  }

  function activeDocumentTab() {
    return documentTabModel.tabs.find((tab) => tab.id === documentTabModel.activeId) || null;
  }

  function tabSupportsEditor(tab) {
    return Boolean(tab && tab.type === "pdf");
  }

  function activeTabSupportsEditor() {
    return tabSupportsEditor(activeDocumentTab());
  }

  function editorEntryBlockedMessage() {
    if (!activeDocumentTab())
      return "Reopen a PDF tab to inspect the Editor";
    return "Editor inspection requires an active PDF tab";
  }

  function captureActiveDocumentTabState() {
    const tab = activeDocumentTab();
    if (!tabSupportsEditor(tab))
      return;
    tab.mockState.page = normalizedDocumentPage(state.page);
    tab.mockState.zoom = normalizedDocumentZoom(state.zoom);
  }

  function stopDocumentPageMotion() {
    cancelProgrammaticPageScroll();
    documentScroll.scrollTo({
      top: documentScroll.scrollTop,
      behavior: "auto"
    });
  }

  function restoreDocumentTabMockState(tab) {
    if (!tab)
      return;
    const page = normalizedDocumentPage(tab.mockState.page);
    const zoom = normalizedDocumentZoom(tab.mockState.zoom);

    stopDocumentPageMotion();
    setZoom(zoom);

    if (editorView.hidden) {
      state.page = page;
      updatePageUi();
      pendingDocumentPageRestore = page;
      return;
    }

    pendingDocumentPageRestore = null;
    goToPage(page, { preserveSearchActive: true });
  }

  function surfaceDocumentTabContent(tab) {
    if (!tab) {
      pendingDocumentPageRestore = null;
      stopDocumentPageMotion();
      setView("home", { moveFocus: false });
      return;
    }

    if (tabSupportsEditor(tab)) {
      restoreDocumentTabMockState(tab);
      setView("editor", { moveFocus: false });
      return;
    }

    pendingDocumentPageRestore = null;
    stopDocumentPageMotion();
    setView("home", { moveFocus: false });
  }

  function scrollDocumentTabIntoView(tab) {
    if (!(tab?.element instanceof HTMLElement))
      return;
    tab.element.scrollIntoView({
      block: "nearest",
      inline: "nearest"
    });
    requestAnimationFrame(updateOverflowAffordances);
  }

  function activateDocumentTab(tab, options = {}) {
    if (!tab)
      return;
    const wasActive = documentTabModel.activeId === tab.id;
    if (!wasActive) {
      captureActiveDocumentTabState();
      documentTabModel.activeId = tab.id;
      syncDocumentTabStrip();
      surfaceDocumentTabContent(tab);
    } else {
      syncDocumentTabStrip();
      const expectedView = tabSupportsEditor(tab) ? "editor" : "home";
      if (state.view !== expectedView)
        surfaceDocumentTabContent(tab);
    }

    if (options.scrollIntoView === true)
      scrollDocumentTabIntoView(tab);
  }

  function activateDocumentTabById(tabId, options = {}) {
    const tab = documentTabModel.tabs.find((item) => item.id === tabId);
    if (tab)
      activateDocumentTab(tab, options);
  }

  function documentTabAccessibleName(title) {
    const documentName = String(title || "Untitled").replace(/\.pdf$/i, " PDF");
    return /(?:^|\s)tab$/i.test(documentName) ? documentName : `${documentName} tab`;
  }

  function createSvgIcon(className, symbolId) {
    const template = document.createElement("template");
    template.innerHTML = `<svg class="${className}" aria-hidden="true"><use href="${symbolId}"></use></svg>`;
    return template.content.firstElementChild;
  }

  function documentTabTypeIconId(type) {
    // Blank/start tabs surface the Home library rather than a document, so
    // they wear the home glyph; pdf tabs keep the file-text document glyph.
    // Both symbols already exist in the inline sprite — the new-tab plus
    // sign stays exclusive to the strip's create button.
    return type === "blank" ? "#i-home" : "#i-file-text";
  }

  function buildDocumentTabElement(tab) {
    const element = document.createElement("div");
    element.className = "document-tab";
    element.dataset.tab = tab.id;
    element.dataset.tabType = tab.type;
    element.setAttribute("role", "presentation");

    const select = document.createElement("button");
    select.type = "button";
    select.className = "tab-select";
    select.setAttribute("role", "tab");

    const title = document.createElement("span");
    title.className = "tab-title";
    title.textContent = tab.title;

    select.append(
      createSvgIcon("icon tab-icon", documentTabTypeIconId(tab.type)),
      title
    );

    const close = document.createElement("button");
    close.type = "button";
    close.className = "tab-close";
    // Close affordances stay out of the tablist's roving-tabindex sequence:
    // the strip keeps a single Tab stop and the buttons remain clickable or
    // reachable through the owning tab's keyboard behavior.
    close.tabIndex = -1;
    close.append(createSvgIcon("icon", "#i-x"));

    element.append(select, close);
    return element;
  }

  function updateDocumentTabElement(tab, index) {
    const element = tab.element;
    if (!(element instanceof HTMLElement))
      return;

    const active = documentTabModel.activeId === tab.id;
    element.dataset.tab = tab.id;
    element.dataset.tabType = tab.type;
    element.dataset.index = String(index);
    element.setAttribute("role", "presentation");
    element.classList.toggle("document-tab-wide", tab.wide === true);
    element.classList.toggle("is-active", active);

    const select = element.querySelector(".tab-select");
    if (select instanceof HTMLElement) {
      const accessibleName = documentTabAccessibleName(tab.title);
      select.id = `tab-${tab.id}`;
      select.setAttribute("role", "tab");
      select.setAttribute("aria-selected", active ? "true" : "false");
      select.setAttribute("aria-label", accessibleName);
      select.tabIndex = active ? 0 : -1;
      const titleElement = select.querySelector(".tab-title");
      if (titleElement)
        titleElement.textContent = tab.title;
      // Type conversions reuse the live element (a blank start tab becomes
      // the opened document in place), so the glyph must follow the type
      // rather than only being correct at construction time.
      const iconUse = select.querySelector(".tab-icon use");
      if (iconUse)
        iconUse.setAttribute("href", documentTabTypeIconId(tab.type));
    }

    const close = element.querySelector(".tab-close");
    if (close instanceof HTMLElement) {
      close.tabIndex = -1;
      close.setAttribute("aria-label", `Close ${documentTabAccessibleName(tab.title)}`);
    }
  }

  function syncDocumentTabStrip() {
    if (!(tabStrip instanceof HTMLElement))
      return;

    const liveElements = new Set();
    documentTabModel.tabs.forEach((tab, index) => {
      if (!(tab.element instanceof HTMLElement) || tab.element.dataset.tab !== tab.id)
        tab.element = buildDocumentTabElement(tab);
      tab.index = index;
      updateDocumentTabElement(tab, index);
      if (tabStrip.children[index] !== tab.element)
        tabStrip.insertBefore(tab.element, tabStrip.children[index] || null);
      liveElements.add(tab.element);
    });

    Array.from(tabStrip.querySelectorAll(".document-tab")).forEach((element) => {
      if (!liveElements.has(element))
        element.remove();
    });

    // The strip's accessible name swaps on emptiness because assistive
    // technology consumes it directly. The live region is deliberately NOT
    // written here: every tab-model mutation (create, close, reopen, tile
    // open/conversion) ends in exactly one announceTabStripStatus call, and
    // the final close's announcement already carries the zero-tab recovery
    // guidance verbatim — a synchronous guidance write here would be a
    // second non-empty live-region mutation for the same gesture, which
    // screen readers can double-announce. Single writer, single mutation.
    const empty = documentTabModel.tabs.length === 0;
    tabStrip.setAttribute("role", "tablist");
    tabStrip.setAttribute("aria-label", empty ? "Document tabs, no tabs open" : "Document tabs");

    updateOverflowAffordances();
    requestAnimationFrame(updateOverflowAffordances);
  }

  function tabCountLabel(count) {
    return `${count} tab${count === 1 ? "" : "s"}`;
  }

  function announceTabStripStatus(message) {
    if (!(tabStripStatus instanceof HTMLElement))
      return;
    // The rewrite is already a real mutation whenever the new text differs
    // from what the region shows — including the empty state — so the only
    // case that needs a clearing pass is the repeated identical outcome,
    // where an unmodified rewrite would not mutate at all. Clear and
    // restore stay in separate frames so mutation batching cannot collapse
    // them back into a net no-op for assistive technology.
    if (tabStripStatus.textContent === message)
      tabStripStatus.textContent = "";
    requestAnimationFrame(() => {
      tabStripStatus.textContent = message;
    });
  }

  function seedDocumentTabModel() {
    if (!(tabStrip instanceof HTMLElement))
      return;

    const elements = Array.from(tabStrip.querySelectorAll(".document-tab"));
    documentTabModel.tabs = elements.map((element, index) => {
      const title = element.querySelector(".tab-title")?.textContent.trim() || `Tab ${index + 1}`;
      return {
        id: element.dataset.tab || `seeded-tab-${index + 1}`,
        title,
        type: element.dataset.tabType || "pdf",
        originalIndex: index,
        index,
        mockState: {
          page: 1,
          zoom: 100
        },
        wide: element.classList.contains("document-tab-wide"),
        element
      };
    });

    const activeIndex = Math.max(0, elements.findIndex((element) => element.classList.contains("is-active")));
    documentTabModel.activeId = documentTabModel.tabs[activeIndex]?.id || null;
    syncDocumentTabStrip();
  }

  function closeDocumentTab(tabId) {
    const index = documentTabModel.tabs.findIndex((tab) => tab.id === tabId);
    if (index < 0)
      return false;

    const tab = documentTabModel.tabs[index];
    const wasActive = documentTabModel.activeId === tab.id;
    const focusWasInsideTab = tab.element instanceof HTMLElement &&
      document.activeElement instanceof Element &&
      tab.element.contains(document.activeElement);

    if (wasActive)
      captureActiveDocumentTabState();

    documentTabModel.closedTabs.push({
      id: tab.id,
      title: tab.title,
      type: tab.type,
      originalIndex: tab.originalIndex,
      indexAtClose: index,
      mockState: {
        page: normalizedDocumentPage(tab.mockState.page),
        zoom: normalizedDocumentZoom(tab.mockState.zoom)
      },
      wide: tab.wide === true
    });

    while (documentTabModel.closedTabs.length > CLOSED_TAB_HISTORY_LIMIT)
      documentTabModel.closedTabs.shift();

    documentTabModel.tabs.splice(index, 1);

    let replacement = null;
    if (wasActive) {
      if (documentTabModel.tabs.length > 0) {
        replacement = documentTabModel.tabs[Math.min(index, documentTabModel.tabs.length - 1)];
        documentTabModel.activeId = replacement.id;
      } else {
        documentTabModel.activeId = null;
      }
    }

    syncDocumentTabStrip();

    if (wasActive) {
      // A real browser window would close with its final tab. The surfacing
      // helper instead exposes the documented empty shell; for nonempty
      // replacements it chooses Editor or Home according to the new tab type.
      surfaceDocumentTabContent(replacement);
      // Keyboard or pointer closure can leave the replacement clipped behind
      // the overflow edge; the newly active tab must be revealed even when
      // focus did not need repair.
      if (replacement)
        scrollDocumentTabIntoView(replacement);
    }

    if (focusWasInsideTab) {
      // Prefer the neighbor that shifted into the closed slot so keyboard
      // users keep their strip position; the active tab is the fallback.
      const neighbor = documentTabModel.tabs[Math.min(index, documentTabModel.tabs.length - 1)] || null;
      const focusTab = replacement || neighbor || activeDocumentTab();
      const focusTarget = focusTab?.element?.querySelector(".tab-select") || newTabButton || homeView;
      if (focusTarget instanceof HTMLElement)
        focusTarget.focus({ preventScroll: true });
      if (focusTab)
        scrollDocumentTabIntoView(focusTab);
    }

    if (documentTabModel.tabs.length === 0)
      announceTabStripStatus(`Closed ${tab.title}. No document tabs are open. Use Ctrl+T for a start tab, or Ctrl+Shift+T to reopen a closed tab.`);
    else
      announceTabStripStatus(`Closed ${tab.title}, ${tabCountLabel(documentTabModel.tabs.length)}`);

    return true;
  }

  function closeActiveDocumentTab() {
    const tab = activeDocumentTab();
    return tab ? closeDocumentTab(tab.id) : false;
  }

  function createNewDocumentTab() {
    const serial = documentTabModel.nextTabSerial;
    documentTabModel.nextTabSerial += 1;
    const index = documentTabModel.tabs.length;
    const tab = {
      id: `new-tab-${serial}`,
      title: "New tab",
      type: "blank",
      originalIndex: index,
      index,
      mockState: {
        page: 1,
        zoom: 100
      },
      wide: false,
      element: null
    };
    documentTabModel.tabs.push(tab);
    activateDocumentTab(tab, { scrollIntoView: true });
    announceTabStripStatus(`New tab opened, ${tabCountLabel(documentTabModel.tabs.length)}`);
    return tab;
  }

  function reopenClosedDocumentTab() {
    const closed = documentTabModel.closedTabs.pop();
    if (!closed)
      return null;

    const preferredIndex = Number.isFinite(closed.indexAtClose)
      ? closed.indexAtClose
      : closed.originalIndex;
    const insertionIndex = Math.min(
      documentTabModel.tabs.length,
      Math.max(0, Number.isFinite(preferredIndex) ? preferredIndex : documentTabModel.tabs.length)
    );
    const tab = {
      id: closed.id,
      title: closed.title,
      type: closed.type,
      originalIndex: closed.originalIndex,
      index: insertionIndex,
      mockState: {
        page: normalizedDocumentPage(closed.mockState.page),
        zoom: normalizedDocumentZoom(closed.mockState.zoom)
      },
      wide: closed.wide === true,
      element: null
    };

    documentTabModel.tabs.splice(insertionIndex, 0, tab);
    activateDocumentTab(tab, { scrollIntoView: true });
    announceTabStripStatus(`Reopened ${tab.title}, ${tabCountLabel(documentTabModel.tabs.length)}`);
    return tab;
  }

  function focusDocumentTabButtonAt(index) {
    const buttons = Array.from(tabStrip.querySelectorAll(".tab-select"));
    const button = buttons[index];
    if (button instanceof HTMLElement)
      button.focus();
  }

  function moveDocumentTabFocus(currentButton, direction) {
    const buttons = Array.from(tabStrip.querySelectorAll(".tab-select"));
    const index = buttons.indexOf(currentButton);
    if (index < 0 || buttons.length === 0)
      return;
    focusDocumentTabButtonAt((index + direction + buttons.length) % buttons.length);
  }

  function focusLastDocumentTabButton() {
    focusDocumentTabButtonAt(Array.from(tabStrip.querySelectorAll(".tab-select")).length - 1);
  }

  function handleDocumentTabNavigationKey(select, key) {
    if (key === "ArrowRight")
      moveDocumentTabFocus(select, 1);
    else if (key === "ArrowLeft")
      moveDocumentTabFocus(select, -1);
    else if (key === "Home")
      focusDocumentTabButtonAt(0);
    else if (key === "End")
      focusLastDocumentTabButton();
    else
      return false;
    return true;
  }

  seedDocumentTabModel();

  if (tabStrip instanceof HTMLElement) {
    tabStrip.addEventListener("click", (event) => {
      if (!(event.target instanceof Element))
        return;

      const close = event.target.closest(".tab-close");
      if (close && tabStrip.contains(close)) {
        event.preventDefault();
        event.stopPropagation();
        const tabElement = close.closest(".document-tab");
        closeDocumentTab(tabElement instanceof HTMLElement ? tabElement.dataset.tab : "");
        return;
      }

      const select = event.target.closest(".tab-select");
      if (select && tabStrip.contains(select)) {
        const tabElement = select.closest(".document-tab");
        // Clicking a clipped tab must reveal it, not leave the active tab
        // half-hidden behind the overflow fade.
        activateDocumentTabById(tabElement instanceof HTMLElement ? tabElement.dataset.tab : "", { scrollIntoView: true });
      }
    });

    tabStrip.addEventListener("auxclick", (event) => {
      if (event.button !== 1 || !(event.target instanceof Element))
        return;
      const tabElement = event.target.closest(".document-tab");
      if (!(tabElement instanceof HTMLElement) || !tabStrip.contains(tabElement))
        return;
      // Browser and product parity: middle-click anywhere on a tab closes it.
      event.preventDefault();
      closeDocumentTab(tabElement.dataset.tab);
    });

    tabStrip.addEventListener("mousedown", (event) => {
      // Keep middle-click from starting the host browser's auto-scroll mode
      // so the gesture stays a pure close command on the strip.
      if (event.button === 1)
        event.preventDefault();
    });

    tabStrip.addEventListener("keydown", (event) => {
      if (!(event.target instanceof Element))
        return;

      const close = event.target.closest(".tab-close");
      if (close instanceof HTMLElement && tabStrip.contains(close)) {
        // Pointer use can leave focus on a close button even though it is no
        // longer a Tab stop, so keys must not be dead there. Delete and
        // Backspace close the OWNING tab — the same ownership semantics as
        // Delete on the tab selector, never the active tab — and navigation
        // keys borrow the owning tab's position in the roving order.
        if (event.key === "Delete" || event.key === "Backspace") {
          event.preventDefault();
          const tabElement = close.closest(".document-tab");
          closeDocumentTab(tabElement instanceof HTMLElement ? tabElement.dataset.tab : "");
          return;
        }
        const ownerSelect = close.closest(".document-tab")?.querySelector(".tab-select");
        if (ownerSelect instanceof HTMLElement && handleDocumentTabNavigationKey(ownerSelect, event.key))
          event.preventDefault();
        return;
      }

      const select = event.target.closest(".tab-select");
      if (!(select instanceof HTMLElement) || !tabStrip.contains(select))
        return;

      if (handleDocumentTabNavigationKey(select, event.key)) {
        event.preventDefault();
      } else if (event.key === "Delete" || event.key === "Backspace") {
        // APG deletable-tablist behavior: Delete closes the focused tab,
        // which is not necessarily the active one while roving focus.
        // Backspace follows the same ownership semantics for close-key parity.
        event.preventDefault();
        const tabElement = select.closest(".document-tab");
        closeDocumentTab(tabElement instanceof HTMLElement ? tabElement.dataset.tab : "");
      }
    });
  }

  if (newTabButton) {
    newTabButton.addEventListener("click", () => {
      createNewDocumentTab();
    });
  }

  function setSidebarCollapsed(collapsed, instant = false) {
    const nextCollapsed = Boolean(collapsed);
    const wasCollapsed = state.sidebarCollapsed;
    const activeElement = document.activeElement;
    const focusInsideCollapsibleContent = activeElement instanceof Element &&
      sidebarCollapsibleContent.contains(activeElement);

    if (nextCollapsed && focusInsideCollapsibleContent)
      sidebarCollapseButton.focus({ preventScroll: true });

    if (instant)
      editorView.classList.add("sidebar-layout-instant");

    state.sidebarCollapsed = nextCollapsed;
    editorView.classList.toggle("sidebar-collapsed", state.sidebarCollapsed);
    sidebarCollapsibleContent.hidden = state.sidebarCollapsed;
    sidebarCollapseButton.setAttribute("aria-expanded", state.sidebarCollapsed ? "false" : "true");
    sidebarCollapseButton.setAttribute("aria-label", state.sidebarCollapsed ? "Expand sidebar" : "Collapse sidebar");
    setPressed(sidebarQaButton, !state.sidebarCollapsed);
    sidebarQaButton.setAttribute("aria-expanded", state.sidebarCollapsed ? "false" : "true");
    sidebarQaButton.setAttribute(
      "aria-label",
      state.sidebarCollapsed
        ? "Expand document sidebar, shortcut Alt+S"
        : "Collapse document sidebar, shortcut Alt+S"
    );

    if (wasCollapsed && !nextCollapsed) {
      // Expanding reduces the usable canvas immediately; resize before the
      // padding transition so the page never creates horizontal overflow.
      applyPageWidth();
    } else if (!wasCollapsed && nextCollapsed) {
      // Collapsing increases the usable canvas. Keep the previous smaller page
      // width while the padding animates away, then use the reclaimed space.
      window.setTimeout(applyPageWidth, instant || motionIsReduced() ? 30 : 300);
    }

    if (instant) {
      requestAnimationFrame(() => {
        requestAnimationFrame(() => editorView.classList.remove("sidebar-layout-instant"));
      });
    }
  }

  function autoCollapseSidebarForNarrowLayout() {
    if (state.view === "editor" &&
        documentScroll.clientWidth > 0 &&
        documentScroll.clientWidth <= 640 &&
        !state.sidebarCollapsed) {
      setSidebarCollapsed(true, true);
    }
  }

  function toggleSidebar() {
    if (state.view !== "editor" && !setView("editor", { moveFocus: true }))
      return;
    setSidebarCollapsed(!state.sidebarCollapsed);
  }

  sidebarCollapseButton.addEventListener("click", () => setSidebarCollapsed(!state.sidebarCollapsed));

  function setSearchVisible(visible, focusInput = false) {
    const activeElement = document.activeElement;
    const focusInsideSearch = activeElement instanceof Element && searchPanel.contains(activeElement);

    searchPanel.hidden = !visible;
    setPressed(searchQaButton, visible);
    searchQaButton.setAttribute("aria-expanded", visible ? "true" : "false");

    if (visible && focusInput) {
      documentSearchInput.focus();
      documentSearchInput.select();
    } else if (!visible && focusInsideSearch) {
      focusWhenVisible(documentScroll);
    }
  }

  function toggleSearch() {
    if (state.view !== "editor" && !setView("editor", { moveFocus: false }))
      return;
    setSearchVisible(searchPanel.hidden, true);
  }

  document.getElementById("closeSearchButton").addEventListener("click", () => setSearchVisible(false));

  function clearActiveSearchResult() {
    searchResults.forEach((result) => {
      result.classList.remove("is-active");
      result.removeAttribute("aria-current");
    });
  }

  function setActiveSearchResult(activeResult) {
    searchResults.forEach((result) => {
      const active = result === activeResult;
      result.classList.toggle("is-active", active);
      if (active)
        result.setAttribute("aria-current", "location");
      else
        result.removeAttribute("aria-current");
    });
  }

  function filterDocumentSearch() {
    const query = documentSearchInput.value.trim().toLocaleLowerCase();
    const activeElement = document.activeElement;
    const focusedResult = activeElement instanceof Element && activeElement.classList.contains("search-result")
      ? activeElement
      : null;
    let visible = 0;
    searchResults.forEach((result) => {
      const haystack = `${result.dataset.searchText || ""} ${result.textContent}`.toLocaleLowerCase();
      const match = query.length === 0 || haystack.includes(query);
      result.hidden = !match;
      if (match)
        visible += 1;
    });

    const activeResult = searchResults.find((result) => result.classList.contains("is-active"));
    if (query.length === 0 || (activeResult && activeResult.hidden))
      clearActiveSearchResult();

    if (focusedResult instanceof HTMLElement && focusedResult.hidden)
      documentSearchInput.focus({ preventScroll: true });

    searchStatus.textContent = query.length === 0
      ? "Type to search this document"
      : visible === 0
        ? "No results"
        : `${visible} result${visible === 1 ? "" : "s"} in ${state.pageCount} pages`;
  }

  documentSearchInput.addEventListener("input", filterDocumentSearch);

  documentSearchInput.addEventListener("keydown", (event) => {
    if (event.key !== "Enter")
      return;
    const visibleResults = searchResults.filter((result) => !result.hidden);
    if (visibleResults.length === 0)
      return;
    event.preventDefault();
    // Activate the current result when one is marked, otherwise the first
    // visible match; focus follows so keyboard users land on the result.
    const activeResult = visibleResults.find((result) => result.classList.contains("is-active"));
    const target = activeResult || visibleResults[0];
    target.click();
    target.focus({ preventScroll: true });
  });

  function updatePageUi() {
    pageNumberInput.value = String(state.page);
    pageCountLabel.textContent = `/ ${state.pageCount}`;
    document.querySelectorAll("[data-page-target]").forEach((control) => {
      const active = Number(control.dataset.pageTarget) === state.page;
      if (control.classList.contains("thumbnail-card")) {
        control.classList.toggle("is-active", active);
        if (active)
          control.setAttribute("aria-current", "page");
        else
          control.removeAttribute("aria-current");
      }
    });
  }

  let programmaticPageScrollTarget = 0;
  let programmaticPageScrollTimer = 0;

  function markProgrammaticPageScroll(page) {
    programmaticPageScrollTarget = page;
    window.clearTimeout(programmaticPageScrollTimer);
    programmaticPageScrollTimer = window.setTimeout(() => {
      programmaticPageScrollTarget = 0;
    }, motionIsReduced() ? 100 : 750);
  }

  function cancelProgrammaticPageScroll() {
    programmaticPageScrollTarget = 0;
    window.clearTimeout(programmaticPageScrollTimer);
  }

  function goToPage(page, options = {}) {
    if (!options.preserveSearchActive)
      clearActiveSearchResult();

    const nextPage = Math.min(state.pageCount, Math.max(1, Number(page) || 1));
    state.page = nextPage;
    updatePageUi();
    const pageElement = document.getElementById(`page-${nextPage}`);
    if (pageElement) {
      const containerRect = documentScroll.getBoundingClientRect();
      const pageRect = pageElement.getBoundingClientRect();
      const targetTop = Math.max(0, documentScroll.scrollTop + pageRect.top - containerRect.top - 76);
      markProgrammaticPageScroll(nextPage);
      documentScroll.scrollTo({
        top: targetTop,
        behavior: motionIsReduced() ? "auto" : "smooth"
      });
    }
  }

  let pageScrollTicking = false;
  function syncPageFromScroll() {
    if (editorView.hidden)
      return;
    const containerRect = documentScroll.getBoundingClientRect();
    const probeY = containerRect.top + Math.min(150, containerRect.height * 0.28);
    let nearestPage = state.page;
    let nearestDistance = Number.POSITIVE_INFINITY;
    document.querySelectorAll(".pdf-page").forEach((pageElement) => {
      const rect = pageElement.getBoundingClientRect();
      const distance = Math.abs(rect.top - probeY);
      if (distance < nearestDistance) {
        nearestDistance = distance;
        nearestPage = Number(pageElement.dataset.page) || state.page;
      }
    });
    if (nearestPage !== state.page) {
      if (programmaticPageScrollTarget === 0)
        clearActiveSearchResult();
      state.page = nearestPage;
      updatePageUi();
      if (nearestPage === programmaticPageScrollTarget) {
        programmaticPageScrollTarget = 0;
        window.clearTimeout(programmaticPageScrollTimer);
      }
    }
  }

  documentScroll.addEventListener("scroll", () => {
    if (pageScrollTicking)
      return;
    pageScrollTicking = true;
    requestAnimationFrame(() => {
      pageScrollTicking = false;
      syncPageFromScroll();
    });
  }, { passive: true });

  documentScroll.addEventListener("wheel", (event) => {
    if (!event.ctrlKey) {
      if (programmaticPageScrollTarget !== 0)
        cancelProgrammaticPageScroll();
      return;
    }
    // Only the direction matters for stepped zooming, but the normalized
    // delta keeps that decision correct for line/page-mode wheel input too.
    const deltaY = normalizedWheelDeltaY(event, documentScroll.clientHeight);
    if (deltaY === 0)
      return;
    event.preventDefault();
    setZoom(state.zoom + (deltaY < 0 ? 10 : -10));
  }, { passive: false });

  documentScroll.addEventListener("keydown", (event) => {
    if (["ArrowDown", "ArrowUp", "PageDown", "PageUp", "Home", "End", " "].includes(event.key) &&
        programmaticPageScrollTarget !== 0)
      cancelProgrammaticPageScroll();
  });

  document.getElementById("previousPageButton").addEventListener("click", () => goToPage(state.page - 1));
  document.getElementById("nextPageButton").addEventListener("click", () => goToPage(state.page + 1));

  pageNumberInput.addEventListener("keydown", (event) => {
    if (event.key === "Enter") {
      event.preventDefault();
      goToPage(pageNumberInput.value);
      pageNumberInput.select();
    }
  });

  pageNumberInput.addEventListener("change", () => {
    const requestedPage = normalizedDocumentPage(pageNumberInput.value);
    if (requestedPage === state.page) {
      updatePageUi();
      return;
    }
    goToPage(requestedPage);
  });
  pageNumberInput.addEventListener("blur", () => {
    pageNumberInput.value = String(state.page);
  });

  document.querySelectorAll("[data-page-target]").forEach((control) => {
    control.addEventListener("click", () => {
      const isSearchResult = control.classList.contains("search-result");
      goToPage(control.dataset.pageTarget, { preserveSearchActive: isSearchResult });
      if (isSearchResult)
        setActiveSearchResult(control);
    });
  });

  const bookmarkToggle = document.querySelector(".bookmark-toggle");
  if (bookmarkToggle) {
    bookmarkToggle.addEventListener("click", () => {
      const pressed = bookmarkToggle.getAttribute("aria-pressed") === "true";
      bookmarkToggle.setAttribute("aria-pressed", pressed ? "false" : "true");
      showToast(pressed ? "Bookmark removed" : "Bookmark added", { transient: true });
    });
  }

  function expandedSidebarWidth() {
    if (!(documentSidebar instanceof HTMLElement) || editorView.clientWidth <= 0)
      return 0;
    return Math.min(184, Math.max(0, editorView.clientWidth - 120));
  }

  function basePageWidth() {
    if (documentScroll.clientWidth > 0) {
      const reservedRailWidth = state.sidebarCollapsed ? 38 : expandedSidebarWidth();
      const sidebarPadding = reservedRailWidth + 12;
      const available = documentScroll.clientWidth - sidebarPadding - 32;
      return Math.max(96, Math.min(680, available));
    }
    return 680;
  }

  function applyPageWidth() {
    const width = Math.round(basePageWidth() * state.zoom / 100);
    pagesStack.style.setProperty("--page-width", `${width}px`);
  }

  function setZoom(zoom) {
    state.zoom = Math.min(200, Math.max(50, Math.round(zoom / 10) * 10));
    zoomLabel.textContent = `${state.zoom}%`;
    zoomLabel.setAttribute("aria-label", `Zoom ${state.zoom} percent. Activate to reset to 100 percent.`);
    applyPageWidth();
  }

  document.getElementById("zoomOutButton").addEventListener("click", () => setZoom(state.zoom - 10));
  document.getElementById("zoomInButton").addEventListener("click", () => setZoom(state.zoom + 10));
  zoomLabel.addEventListener("click", () => {
    setZoom(100);
    showToast("Zoom reset to 100%", { transient: true });
  });

  const independentToggles = new Set(["Ruler", "Pen-only input"]);
  const toolToggles = Array.from(document.querySelectorAll(".floating-toolbar .tool-toggle"));
  toolToggles.forEach((button) => {
    button.addEventListener("click", () => {
      const label = button.getAttribute("aria-label") || "";
      const willCheck = button.getAttribute("aria-pressed") !== "true";
      button.setAttribute("aria-pressed", willCheck ? "true" : "false");
      button.classList.toggle("is-checked", willCheck);
      if (willCheck && !independentToggles.has(label)) {
        toolToggles.forEach((other) => {
          if (other === button || independentToggles.has(other.getAttribute("aria-label") || ""))
            return;
          other.setAttribute("aria-pressed", "false");
          other.classList.remove("is-checked");
        });
      }
    });
  });

  document.getElementById("saveMockButton").addEventListener("click", () => {
    showToast("Changes saved", { transient: true });
  });

  document.querySelectorAll("[data-toast]").forEach((control) => {
    control.addEventListener("click", () => {
      showToast(control.dataset.toast || "This action is visual-only", { transient: true });
    });
  });

  function setSidebarTab(tabName) {
    const titles = {
      pages: "Pages",
      outline: "Outline",
      bookmarks: "Bookmarks"
    };
    const activeElement = document.activeElement;
    let focusWasInHiddenPanel = false;
    let activeButton = null;

    sidebarTitle.textContent = titles[tabName] || titles.pages;
    document.querySelectorAll(".sidebar-nav-button").forEach((button) => {
      const active = button.dataset.sidebarTab === tabName;
      button.classList.toggle("is-active", active);
      button.setAttribute("aria-selected", active ? "true" : "false");
      button.tabIndex = active ? 0 : -1;
      if (active)
        activeButton = button;
    });

    document.querySelectorAll("[data-sidebar-panel]").forEach((panel) => {
      const active = panel.dataset.sidebarPanel === tabName;
      if (!active && activeElement instanceof Element && panel.contains(activeElement))
        focusWasInHiddenPanel = true;
      panel.hidden = !active;
      panel.classList.toggle("is-active", active);
    });

    if (focusWasInHiddenPanel && activeButton)
      activeButton.focus({ preventScroll: true });
  }

  const sidebarNavButtons = Array.from(document.querySelectorAll(".sidebar-nav-button"));
  sidebarNavButtons.forEach((button, index, buttons) => {
    button.addEventListener("click", () => {
      setSidebarTab(button.dataset.sidebarTab);
      button.focus({ preventScroll: true });
    });
    button.addEventListener("keydown", (event) => {
      let nextIndex = -1;
      if (event.key === "ArrowRight" || event.key === "ArrowDown")
        nextIndex = (index + 1) % buttons.length;
      else if (event.key === "ArrowLeft" || event.key === "ArrowUp")
        nextIndex = (index - 1 + buttons.length) % buttons.length;
      else if (event.key === "Home")
        nextIndex = 0;
      else if (event.key === "End")
        nextIndex = buttons.length - 1;

      if (nextIndex < 0)
        return;
      event.preventDefault();
      const next = buttons[nextIndex];
      next.focus();
      setSidebarTab(next.dataset.sidebarTab);
    });
  });

  function filterLibrary() {
    const query = librarySearchInput.value.trim().toLocaleLowerCase();
    const activeElement = document.activeElement;
    const focusedTile = activeElement instanceof Element && activeElement.classList.contains("tile")
      ? activeElement
      : null;
    let visibleCount = 0;
    tiles.forEach((tile) => {
      const haystack = `${tile.dataset.name || ""} ${tile.textContent}`.toLocaleLowerCase();
      const match = query.length === 0 || haystack.includes(query);
      tile.hidden = !match;
      if (match)
        visibleCount += 1;
    });
    tileGrid.hidden = visibleCount === 0;
    homeEmptyState.hidden = visibleCount !== 0;

    if (focusedTile instanceof HTMLElement && focusedTile.hidden)
      librarySearchInput.focus({ preventScroll: true });

    if (librarySearchStatus) {
      librarySearchStatus.textContent = query.length === 0
        ? ""
        : `${visibleCount} of ${tiles.length} library items shown`;
    }
  }

  librarySearchInput.addEventListener("input", filterLibrary);
  clearLibrarySearchButton.addEventListener("click", () => {
    librarySearchInput.value = "";
    filterLibrary();
    librarySearchInput.focus();
  });

  function tileKey(tile) {
    return tile.dataset.tileKey || tile.getAttribute("aria-label") || "tile";
  }

  function defaultTileLabel(tile) {
    if (!tile.dataset.defaultLabel)
      tile.dataset.defaultLabel = tile.getAttribute("aria-label") || tile.querySelector(".tile-title")?.textContent.trim() || "Library item";
    return tile.dataset.defaultLabel;
  }

  function updateSelectionUi() {
    const count = state.selectedTiles.size;
    selectionSummary.textContent = count === 1 ? "1 selected" : `${count} selected`;
    tiles.forEach((tile) => {
      const selected = state.selectedTiles.has(tileKey(tile));
      const defaultLabel = defaultTileLabel(tile);
      const isAddTile = tile.classList.contains("add-tile");
      tile.classList.toggle("is-selected", selected);
      if (state.selectionMode && !isAddTile) {
        const subject = defaultLabel.replace(/^Open\s+/i, "");
        tile.setAttribute("aria-label", `${selected ? "Deselect" : "Select"} ${subject}`);
        tile.setAttribute("aria-pressed", selected ? "true" : "false");
      } else {
        tile.setAttribute("aria-label", defaultLabel);
        tile.removeAttribute("aria-pressed");
      }
    });
    const hasSelection = count > 0;
    // Capture focus before disabling anything: a button that becomes
    // disabled while focused drops focus to the document, and some hosts
    // clear it synchronously, so the pre-mutation element is the only
    // reliable signal.
    const focusedButtonInBar = document.activeElement instanceof HTMLButtonElement &&
      selectionBar.contains(document.activeElement)
      ? document.activeElement
      : null;
    clearSelectionButton.disabled = !hasSelection;
    moveSelectionButton.disabled = !hasSelection;
    document.querySelectorAll(".selection-actions .danger-button").forEach((button) => {
      button.disabled = !hasSelection;
    });
    if (focusedButtonInBar && focusedButtonInBar.disabled) {
      const fallbackButton = selectAllButton.disabled ? selectModeButton : selectAllButton;
      fallbackButton.focus({ preventScroll: true });
    }
  }

  function setSelectionMode(enabled) {
    const nextEnabled = Boolean(enabled);
    const focusInsideSelectionBar = document.activeElement instanceof Element &&
      selectionBar.contains(document.activeElement);

    if (!nextEnabled && focusInsideSelectionBar)
      selectModeButton.focus({ preventScroll: true });

    state.selectionMode = nextEnabled;
    homeView.classList.toggle("selection-mode", state.selectionMode);
    setPressed(selectModeButton, state.selectionMode);
    selectModeButton.setAttribute("aria-expanded", state.selectionMode ? "true" : "false");
    const label = selectModeButton.querySelector("span");
    if (label)
      label.textContent = state.selectionMode ? "Done" : "Select";
    selectionBar.hidden = !state.selectionMode;
    if (!state.selectionMode) {
      state.selectedTiles.clear();
    }
    updateSelectionUi();
  }

  function toggleTileSelection(tile) {
    if (tile.classList.contains("add-tile"))
      return;
    const key = tileKey(tile);
    if (state.selectedTiles.has(key))
      state.selectedTiles.delete(key);
    else
      state.selectedTiles.add(key);
    updateSelectionUi();
  }

  selectModeButton.addEventListener("click", () => setSelectionMode(!state.selectionMode));
  doneSelectionButton.addEventListener("click", () => setSelectionMode(false));
  selectAllButton.addEventListener("click", () => {
    tiles.forEach((tile) => {
      if (!tile.hidden && !tile.classList.contains("add-tile"))
        state.selectedTiles.add(tileKey(tile));
    });
    updateSelectionUi();
  });
  clearSelectionButton.addEventListener("click", () => {
    state.selectedTiles.clear();
    updateSelectionUi();
  });

  function tileDocumentTitle(tile) {
    const title = tile.querySelector(".tile-title")?.textContent.trim();
    return title || "Untitled.pdf";
  }

  function openFileTileInEditor(tile) {
    const activeTab = activeDocumentTab();
    if (activeTab && activeTab.type === "blank") {
      // Product semantics: opening a file converts the current start tab
      // into the document rather than refusing the entry or spawning a
      // second tab. The conversion resets the per-tab mock state because
      // the start tab never had document content of its own.
      activeTab.title = tileDocumentTitle(tile);
      activeTab.type = "pdf";
      activeTab.mockState = {
        page: 1,
        zoom: 100
      };
      syncDocumentTabStrip();
      restoreDocumentTabMockState(activeTab);
      announceTabStripStatus(`Opened ${activeTab.title}, ${tabCountLabel(documentTabModel.tabs.length)}`);
      setView("editor", { moveFocus: true });
      return;
    }

    // Product-closest mock semantics for every other tile click (a pdf tab
    // is active, or no tab is open at all): the clicked document opens in a
    // NEW pdf tab titled per the tile. The mock has a single shared
    // document surface, so re-surfacing the editor without a new tab would
    // silently keep showing the previous document while implying the
    // clicked one — a fresh tab instead models one-tab-per-document
    // ownership, carries its own per-tab mock page/zoom state, and makes
    // the activation visible in the strip. The native product's
    // duplicate-path dedup cannot apply here because the mock has no file
    // identity to compare; tile clicks always model a fresh open.
    const serial = documentTabModel.nextTabSerial;
    documentTabModel.nextTabSerial += 1;
    const tab = {
      id: `file-tab-${serial}`,
      title: tileDocumentTitle(tile),
      type: "pdf",
      originalIndex: documentTabModel.tabs.length,
      index: documentTabModel.tabs.length,
      mockState: {
        page: 1,
        zoom: 100
      },
      wide: false,
      element: null
    };
    documentTabModel.tabs.push(tab);
    // Activation surfaces the Editor for a pdf tab and restores its fresh
    // mock state; the explicit editor entry below only adds focus movement.
    activateDocumentTab(tab, { scrollIntoView: true });
    announceTabStripStatus(`Opened ${tab.title}, ${tabCountLabel(documentTabModel.tabs.length)}`);
    setView("editor", { moveFocus: true });
  }

  tiles.forEach((tile) => {
    tile.addEventListener("click", () => {
      if (state.selectionMode) {
        toggleTileSelection(tile);
        return;
      }
      if (tile.dataset.openEditor === "true") {
        openFileTileInEditor(tile);
      } else if (tile.classList.contains("add-tile")) {
        showToast("Open or create is visual-only in this prototype", { transient: true });
      } else {
        showToast("Folder navigation is visual-only in this prototype", { transient: true });
      }
    });
  });

  function toggleReducedMotion() {
    state.motionReduced = !state.motionReduced;
    root.dataset.motion = state.motionReduced ? "reduced" : "system";
    setPressed(motionQaButton, state.motionReduced);
  }

  function dismissTopmostTransientUi() {
    if (state.toastVisible && !toastExample.hidden) {
      hideToast();
      return true;
    }
    if (state.view === "editor" && !searchPanel.hidden) {
      setSearchVisible(false);
      return true;
    }
    if (state.view === "home" && state.selectionMode) {
      setSelectionMode(false);
      return true;
    }
    return false;
  }

  function updateOverflowAffordance(scroller) {
    if (!(scroller instanceof HTMLElement))
      return;
    const overflowDistance = scroller.scrollWidth - scroller.clientWidth;
    const hasOverflow = overflowDistance > 1;
    scroller.classList.toggle("has-overflow-start", hasOverflow && scroller.scrollLeft > 1);
    scroller.classList.toggle("has-overflow-end", hasOverflow && scroller.scrollLeft < overflowDistance - 1);
  }

  function updateOverflowAffordances() {
    if (tabStrip instanceof HTMLElement)
      updateOverflowAffordance(tabStrip);
    toolbarScrollers.forEach(updateOverflowAffordance);
  }

  if (tabStrip instanceof HTMLElement) {
    tabStrip.addEventListener("scroll", () => updateOverflowAffordance(tabStrip), { passive: true });
    tabStrip.addEventListener("wheel", (event) => {
      // Map vertical wheel motion onto the horizontal strip. Ctrl+wheel is
      // the host browser's zoom gesture and is never claimed here.
      if (event.ctrlKey || event.deltaY === 0)
        return;
      const overflowDistance = tabStrip.scrollWidth - tabStrip.clientWidth;
      if (overflowDistance <= 1)
        return;
      // Normalize line/page-mode deltas into pixels along the horizontal
      // scroll axis: a page unit covers the strip's visible width.
      const deltaY = normalizedWheelDeltaY(event, tabStrip.clientWidth);
      const canScroll = deltaY > 0
        ? tabStrip.scrollLeft < overflowDistance - 1
        : tabStrip.scrollLeft > 1;
      // Only claim the gesture when the strip can actually move in that
      // direction; at either end the page keeps its own wheel behavior.
      if (!canScroll)
        return;
      event.preventDefault();
      tabStrip.scrollTo({
        left: tabStrip.scrollLeft + deltaY,
        behavior: motionIsReduced() ? "auto" : "smooth"
      });
    }, { passive: false });
  }
  toolbarScrollers.forEach((scroller) => {
    scroller.addEventListener("scroll", () => updateOverflowAffordance(scroller), { passive: true });
  });

  homeModeButton.addEventListener("click", () => setView("home", { moveFocus: true }));
  editorModeButton.addEventListener("click", () => setView("editor", { moveFocus: true }));
  navHomeButton.addEventListener("click", () => setView("home", { moveFocus: true }));
  themeButtons.forEach((button) => {
    button.addEventListener("click", () => setTheme(button.dataset.themeChoice));
  });
  sidebarQaButton.addEventListener("click", toggleSidebar);
  searchQaButton.addEventListener("click", toggleSearch);
  toastQaButton.addEventListener("click", toggleToast);
  motionQaButton.addEventListener("click", toggleReducedMotion);

  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && dismissTopmostTransientUi()) {
      event.preventDefault();
      return;
    }

    const key = event.key.toLocaleLowerCase();
    const primaryChord = (event.ctrlKey || event.metaKey) && !event.altKey;

    if (primaryChord && event.shiftKey && key === "t") {
      // An empty reopen stack is a pure no-op: the chord is not claimed, so
      // the host browser keeps its own default behavior for the keystroke.
      if (documentTabModel.closedTabs.length > 0) {
        event.preventDefault();
        reopenClosedDocumentTab();
      }
      return;
    }

    if (primaryChord && !event.shiftKey && key === "t") {
      event.preventDefault();
      createNewDocumentTab();
      return;
    }

    if (primaryChord && !event.shiftKey && key === "w") {
      // With zero tabs the close command cannot perform; leave the keystroke
      // unclaimed instead of swallowing it for nothing.
      if (documentTabModel.tabs.length > 0) {
        event.preventDefault();
        closeActiveDocumentTab();
      }
      return;
    }

    if (primaryChord && !event.shiftKey && key === "f") {
      // Every outcome here is intentional: either search opens, or the
      // editor-entry guard explains itself with a toast. The feedback is the
      // action, so the chord stays claimed in both cases.
      event.preventDefault();
      if (state.view !== "editor" && !setView("editor", { moveFocus: false }))
        return;
      setSearchVisible(true, true);
      return;
    }

    if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && key === "s" && state.view === "editor") {
      event.preventDefault();
      showToast("Changes saved", { transient: true });
      return;
    }

    if (!event.altKey || event.ctrlKey || event.metaKey || event.shiftKey)
      return;

    if (isTypingTarget(event.target) && !["Digit1", "Digit2", "Digit3"].includes(event.code))
      return;

    switch (event.code) {
      case "Digit1":
        event.preventDefault();
        setView("home", { moveFocus: true });
        break;
      case "Digit2":
        event.preventDefault();
        setView("editor", { moveFocus: true });
        break;
      case "Digit3":
        event.preventDefault();
        cycleTheme();
        break;
      case "KeyS":
        event.preventDefault();
        toggleSidebar();
        break;
      case "KeyF":
        event.preventDefault();
        toggleSearch();
        break;
      case "KeyT":
        event.preventDefault();
        toggleToast();
        break;
      case "KeyR":
        event.preventDefault();
        toggleReducedMotion();
        break;
      default:
        break;
    }
  });

  window.addEventListener("resize", () => {
    autoCollapseSidebarForNarrowLayout();
    applyPageWidth();
    updateOverflowAffordances();
  });

  setView("home", { moveFocus: false });
  setTheme("light");
  setSidebarCollapsed(false);
  setSearchVisible(false);
  setSidebarTab("pages");
  updatePageUi();
  setZoom(100);
  filterLibrary();
  filterDocumentSearch();
  updateSelectionUi();
  requestAnimationFrame(updateOverflowAffordances);
})();
