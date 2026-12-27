# Dashboard Theme System & Mobile Shell Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a flexible CSS design-token theming system with 4 visually distinct dashboard themes, a mobile-first navigation drawer and responsive widget layouts, and new-tab mini-app launching with complete visual isolation for mini-apps.

**Architecture:** Dashboard styling is driven by semantic CSS custom properties (`--dash-*`) organized into `@layer base, theme, components` with one CSS file per theme (`midnight`, `paper`, `terminal`, `brutalist`) scoped under `.dashboard-themed[data-dashboard-theme="..."]`. `IThemeService` + `themeInterop.js` handle `localStorage` persistence, `<meta name="color-scheme">` updates, and cross-tab sync, while a tiny synchronous `<head>` script prevents FOUC. Mini-apps open in new tabs and render inside a minimal `MiniAppLayout` that omits `.dashboard-themed` so Bootstrap and mini-app styles stay untouched.

**Tech Stack:** .NET 10 Blazor WebAssembly, CSS Custom Properties + `@layer`, ES Module JS Interop (`IJSObjectReference`), xUnit + bUnit 2.15.

**Spec:** `docs/superpowers/specs/2026-12-26-dashboard-themes-design.md`

## Global Constraints

- Target `.NET 10` (`net10.0`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`) across `MiniAppHub.slnx`.
- Zero compiler warnings under `dotnet build MiniAppHub.slnx --configuration Release -warnaserror`.
- Do NOT introduce Node/npm build steps or modify `.github/workflows/ci-build.yml` or `netlify.toml`.
- Keep `wwwroot/lib/bootstrap/dist/css/bootstrap.min.css` intact and preserve existing Bootstrap button classes (`btn-primary`, `btn-outline-info`, `btn-outline-secondary`, etc.) so mini-apps and existing bUnit selectors keep working.
- Do NOT modify `TokenGenerator.razor.css`, `TokenGeneratorJsInterop`, or `tokenGeneratorInterop.js` (only add `@layout MiniAppLayout` to `TokenGenerator.razor`).
- Maintain WCAG AA contrast (`>= 4.5:1` text, `>= 3:1` UI boundaries) and `@media (forced-colors: active)` resilience across all 4 themes.
- Mobile-first responsiveness down to `360px` width with zero horizontal overflow and `>= 44px` touch targets on narrow viewports.

## Review Focus

1. **Unknown or corrupted theme ID in `localStorage`** — Both the inline `<head>` script and `ThemeService` fall back to `"midnight"` without throwing or leaving the UI unstyled. (Pinned in Task 1)
2. **`localStorage` blocked / throwing `JSException`** — `ThemeService` and `themeInterop.js` gracefully catch storage errors and still switch the active theme in memory and DOM. (Pinned in Task 1)
3. **Cross-tab `storage` sync with valid and invalid values** — `ThemeService.OnExternalThemeChanged` updates `CurrentTheme` and raises `ThemeChanged` for valid theme IDs, and ignores unknown IDs. (Pinned in Task 1)
4. **Mobile drawer dismissal paths & subscription cleanup** — `MainLayout` closes the mobile drawer on backdrop click, close button, Escape key, and `NavigationManager.LocationChanged`, and unsubscribes on `Dispose`. (Pinned in Task 3)
5. **Mini-app isolation from dashboard themes** — `TokenGenerator` declares `@layout MiniAppLayout`, and `MiniAppLayout` renders without `.dashboard-themed` or `data-dashboard-theme`, while dashboard links to `/tools/*` open with `target="_blank" rel="noopener noreferrer"`. (Pinned in Task 4)

---

### Task 1: Theme Registry, `IThemeService`, and JS Interop (`themeInterop.js`)

**Files:**
- Create: `src/Dashboard.Client/Services/DashboardThemeDefinition.cs`
- Create: `src/Dashboard.Client/Services/IThemeService.cs`
- Create: `src/Dashboard.Client/Services/ThemeService.cs`
- Create: `src/Dashboard.Client/wwwroot/js/themeInterop.js`
- Modify: `src/Dashboard.Client/Program.cs:18-22`
- Test: `tests/Dashboard.Tests/Client/ThemeServiceTests.cs`

**Interfaces:**
- Produces:
  - `DashboardThemeDefinition(string Id, string DisplayName, string ColorScheme, string Description, string[] PreviewSwatches)`
  - `IThemeService : IAsyncDisposable`
    - `IReadOnlyList<DashboardThemeDefinition> Themes { get; }`
    - `DashboardThemeDefinition CurrentTheme { get; }`
    - `event Action? ThemeChanged;`
    - `ValueTask InitializeAsync(CancellationToken cancellationToken = default);`
    - `ValueTask SetThemeAsync(string themeId, CancellationToken cancellationToken = default);`
  - `ThemeService` constants: `StorageKey = "miniapp-dashboard-theme"`, `DefaultThemeId = "midnight"`, valid theme IDs: `"midnight"`, `"paper"`, `"terminal"`, `"brutalist"`.
  - JS module `./js/themeInterop.js` exports: `initTheme(dotNetRef, storageKey, validThemeIds, defaultThemeId) -> string`, `applyTheme(themeId, colorScheme, storageKey) -> void`, `dispose() -> void`.

- [ ] **Step 1: Write the failing unit tests for `ThemeService`**

Create `tests/Dashboard.Tests/Client/ThemeServiceTests.cs` with bUnit `JSInterop.SetupModule("./js/themeInterop.js")` covering:
1. `Themes_ContainsFourDistinctThemes_WithMidnightAsDefault`: asserts `Themes.Count == 4`, IDs `["midnight", "paper", "terminal", "brutalist"]`, color schemes `dark`/`light`/`dark`/`light`, and initial `CurrentTheme.Id == "midnight"`.
2. `InitializeAsync_AppliesStoredTheme_AndRaisesThemeChanged`: module `initTheme` returns `"paper"` → `CurrentTheme.Id == "paper"`, `ThemeChanged` fires once, `applyTheme("paper", "light", "miniapp-dashboard-theme")` invoked.
3. `InitializeAsync_FallsBackToMidnight_WhenStoredThemeIsUnknown`: module `initTheme` returns `"corrupted-value"` → `CurrentTheme.Id == "midnight"`, `applyTheme("midnight", "dark", "miniapp-dashboard-theme")` invoked.
4. `SetThemeAsync_UpdatesCurrentTheme_InvokesJs_AndFiresEvent`: calling `SetThemeAsync("brutalist")` updates `CurrentTheme.Id == "brutalist"`, invokes `applyTheme("brutalist", "light", "miniapp-dashboard-theme")`, fires `ThemeChanged`; unknown ID is ignored without throwing.
5. `SetThemeAsync_StillUpdatesInMemoryState_WhenJsThrows`: if `applyTheme` throws `JSException`, `CurrentTheme.Id` still updates to `"terminal"` and `ThemeChanged` fires without rethrowing.
6. `OnExternalThemeChanged_UpdatesThemeForValidId_AndIgnoresUnknownId`: invokes `[JSInvokable]` `OnExternalThemeChanged("terminal")` → updates `CurrentTheme` and fires `ThemeChanged`; invoking `OnExternalThemeChanged("nope")` leaves `CurrentTheme` unchanged and does not fire `ThemeChanged`.
7. `DisposeAsync_SwallowsJSDisconnectedException`: verifies clean disposal matching `TokenGeneratorJsInteropTests`.

- [ ] **Step 2: Run the new test file to verify it fails**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~ThemeServiceTests"`
Expected: FAIL (compile error — `IThemeService` and `ThemeService` do not exist yet).

- [ ] **Step 3: Implement `DashboardThemeDefinition`, `IThemeService`, `ThemeService`, `themeInterop.js`, and DI registration**

1. Create `src/Dashboard.Client/Services/DashboardThemeDefinition.cs` with sealed record `DashboardThemeDefinition`.
2. Create `src/Dashboard.Client/Services/IThemeService.cs` with the interface above.
3. Create `src/Dashboard.Client/Services/ThemeService.cs`:
   - Defines the 4 themes (`midnight` / Midnight Slate / `dark`, `paper` / Warm Paper / `light`, `terminal` / Phosphor Terminal / `dark`, `brutalist` / Neo-Brutalist Pop / `light`).
   - Lazily imports `./js/themeInterop.js` via `IJSRuntime.InvokeAsync<IJSObjectReference>("import", "./js/themeInterop.js")`.
   - `InitializeAsync` is idempotent, creates `DotNetObjectReference.Create(this)`, invokes `initTheme`, normalizes unknown IDs to `"midnight"`, applies the resolved theme, and swallows `JSException` if JS is unavailable.
   - `SetThemeAsync` resolves case-insensitively against `Themes`, ignores unknown IDs, updates `CurrentTheme` and raises `ThemeChanged` even if JS persistence fails, and calls `applyTheme` inside `try/catch (JSException)` / `JSDisconnectedException`.
   - `[JSInvokable] public void OnExternalThemeChanged(string? themeId)` handles cross-tab updates cleanly.
   - `DisposeAsync` disposes the module (calling `dispose`) and `DotNetObjectReference`, swallowing `JSDisconnectedException` and faulted import `JSException`.
4. Create `src/Dashboard.Client/wwwroot/js/themeInterop.js`:
   - Helper `safeGet(key)` / `safeSet(key, value)` wrapped in `try/catch`.
   - Helper `applyToDocument(themeId, colorScheme)` sets `document.documentElement.dataset.dashboardTheme = themeId` and updates `<meta name="color-scheme">` content to `colorScheme`.
   - `initTheme` resolves stored theme against `validThemeIds` (fallback `defaultThemeId`), attaches a single `window.addEventListener('storage', ...)` listener that forwards valid changes to `dotNetRef.invokeMethodAsync('OnExternalThemeChanged', newValue)`, and returns the resolved theme ID.
   - `applyTheme` updates DOM + `<meta name="color-scheme">` and persists via `safeSet`.
   - `dispose` removes the `storage` event listener and clears references.
5. Register `builder.Services.AddScoped<IThemeService, ThemeService>();` in `src/Dashboard.Client/Program.cs`.

- [ ] **Step 4: Run `ThemeServiceTests` and full test suite to verify pass**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~ThemeServiceTests"`
Expected: PASS (all 7 tests green).

- [ ] **Step 5: Commit**

```bash
git add src/Dashboard.Client/Services/DashboardThemeDefinition.cs \
        src/Dashboard.Client/Services/IThemeService.cs \
        src/Dashboard.Client/Services/ThemeService.cs \
        src/Dashboard.Client/wwwroot/js/themeInterop.js \
        src/Dashboard.Client/Program.cs \
        tests/Dashboard.Tests/Client/ThemeServiceTests.cs
git commit -m "feat(client): add dashboard theme registry, service, and JS interop"
```

---

### Task 2: Semantic CSS Design Tokens, 4 Theme Stylesheets, FOUC Bootstrap, and Mobile-First Dashboard CSS

**Files:**
- Create: `src/Dashboard.Client/wwwroot/css/themes/tokens.css`
- Create: `src/Dashboard.Client/wwwroot/css/themes/midnight.css`
- Create: `src/Dashboard.Client/wwwroot/css/themes/paper.css`
- Create: `src/Dashboard.Client/wwwroot/css/themes/terminal.css`
- Create: `src/Dashboard.Client/wwwroot/css/themes/brutalist.css`
- Modify: `src/Dashboard.Client/wwwroot/index.html`
- Modify: `src/Dashboard.Client/wwwroot/css/app.css`
- Modify: `src/Dashboard.Client/Layout/MainLayout.razor.css`
- Modify: `src/Dashboard.Client/Layout/NavMenu.razor.css`

**Interfaces:**
- Consumes: Theme IDs `"midnight"`, `"paper"`, `"terminal"`, `"brutalist"`, storage key `"miniapp-dashboard-theme"` from Task 1.
- Produces:
  - `.dashboard-themed[data-dashboard-theme="<id>"]` CSS token scopes across all 4 theme files.
  - Complete `--dash-*` token vocabulary (typography, radii, border widths, canvas/pattern/sidebar/topbar/card/inset backgrounds, heading/body/muted/subtle text, border colors, primary accent & foreground, semantic success/warning/danger/private colors, shadows, hover transforms, heading transform/tracking, progress bar fill, button tokens).
  - Responsive layout classes for mobile drawer (`.dashboard-shell.mobile-drawer-open`, `.sidebar-backdrop`, `.mobile-drawer-close`).

- [ ] **Step 1: Add `<meta name="color-scheme">`, synchronous FOUC script, and theme stylesheet links in `wwwroot/index.html`**

Update `src/Dashboard.Client/wwwroot/index.html`:
- Add `<meta name="color-scheme" content="dark light" />` in `<head>`.
- Add a minimal synchronous inline `<script>` immediately after `<meta name="color-scheme">` that reads `localStorage.getItem('miniapp-dashboard-theme')` inside `try/catch`, validates against `['midnight', 'paper', 'terminal', 'brutalist']` (fallback `'midnight'`), sets `document.documentElement.dataset.dashboardTheme`, and sets the `<meta name="color-scheme">` content (`'light'` for `paper`/`brutalist`, `'dark'` for `midnight`/`terminal`).
- Link stylesheets in deterministic order after `bootstrap.min.css`:
  1. `css/themes/tokens.css`
  2. `css/themes/midnight.css`
  3. `css/themes/paper.css`
  4. `css/themes/terminal.css`
  5. `css/themes/brutalist.css`
  6. `css/app.css`

- [ ] **Step 2: Create `tokens.css` and the 4 theme files under `wwwroot/css/themes/`**

1. `tokens.css`:
   - Declare `@layer base, theme, components;` at top.
   - Define `:root` `color-scheme: dark light` plus `:has(> head > meta[name="color-scheme"][content="dark"])` / `[content="light"]` mapping (per Modern Web Guidance).
   - Define baseline `--dash-*` defaults inside `@layer base` on `.dashboard-themed` (Midnight Slate defaults so unattributed fallbacks never break).
   - Define `@media (forced-colors: active)` token fallbacks using CSS system colors (`Canvas`, `CanvasText`, `Highlight`, `ButtonFace`, `ButtonText`, `GrayText`) and explicit `1px solid CanvasText` boundaries.
2. `midnight.css` (`@layer theme`): `.dashboard-themed[data-dashboard-theme="midnight"]` — dark cockpit (deep navy `#0f172a`, `#1e293b` cards, frosted topbar, sky cyan `#38bdf8`, soft `0.85rem` card radius, geometric sans).
3. `paper.css` (`@layer theme`): `.dashboard-themed[data-dashboard-theme="paper"]` — editorial daylight studio (warm alabaster `#f5efe6`, subtle warm paper dot pattern, ivory `#fffdf9` cards, warm charcoal ink `#1c1917`, editorial serif headings `'Iowan Old Style', 'Palatino Linotype', Georgia, serif`, burnt-terracotta `#b45309` accent, sage `#15803d` success, refined hairline borders `#dfd4c3`, soft warm shadows).
4. `terminal.css` (`@layer theme`): `.dashboard-themed[data-dashboard-theme="terminal"]` — retro CRT ops console (obsidian `#050a07`, subtle horizontal scanlines, `#0a1610` panels, monospace font stack throughout, uppercase tracked headings, razor-sharp `2px` corners, luminous phosphor emerald `#22ff88` + amber `#fbbf24` warnings, subtle phosphor glow shadows, segmented progress bar).
5. `brutalist.css` (`@layer theme`): `.dashboard-themed[data-dashboard-theme="brutalist"]` — bold graphic poster (cool chalk `#f3f1e7` with dot-grid pattern, sunshine yellow `#fde047` sidebar, crisp white `#ffffff` cards, thick `2px` jet-black `#111111` borders, hard `4px 4px 0 #111111` offset shadows, electric cobalt `#2563eb` primary accent, punchy uppercase heavy headings, tactile `translate(-2px, -2px)` hover).

- [ ] **Step 3: Refactor `app.css`, `MainLayout.razor.css`, and `NavMenu.razor.css` to consume `--dash-*` tokens and add mobile-first responsive rules**

1. In `src/Dashboard.Client/wwwroot/css/app.css`:
   - Keep `html, body`, `#blazor-error-ui`, and `.loading-progress*` working cleanly for both dashboard and standalone mini-apps (using Midnight defaults at root, while `.dashboard-themed` applies the active theme background/font/color to the entire dashboard shell).
   - Wrap dashboard component rules inside `@layer components` and replace hardcoded colors/radii/borders/shadows/fonts with `var(--dash-*)` tokens.
   - Scope dashboard button overrides (`.dashboard-themed .btn-primary`, `.dashboard-themed .btn-outline-secondary`, `.dashboard-themed .btn-outline-info`, `.dashboard-themed .btn-outline-light`, `.dashboard-themed .text-muted`, `.dashboard-themed .text-danger`) so Bootstrap buttons look 100% native to all 4 themes on the dashboard while staying completely untouched inside `MiniAppLayout`!
   - Add styling for `.theme-switcher`, `.theme-select`, `.theme-swatch-dot`, `.new-tab-indicator`, and accessible `:focus-visible` outlines (`outline: 2px solid var(--dash-accent); outline-offset: 2px`).
   - Add mobile-first responsive rules (`@media (max-width: 768px)` and `@media (max-width: 480px)`):
     - Compact `.dashboard-topbar` (auto min-height, graceful wrapping, hide redundant secondary labels like `.topbar-tag` and `.user-email` on narrow phones so the header stays single-row/clean without horizontal overflow).
     - `min-height: 44px` touch targets for topbar buttons, theme selector, and nav links on mobile.
     - `.launcher-grid` → `1fr` on `< 480px`; `.ams-slots-grid` → `repeat(2, 1fr)` on `< 640px`; `.bambu-temps-row` & `.health-metrics-grid` adapt cleanly; `.page-header-actions` and `.widget-actions` wrap cleanly with full-width search on narrow phones.
2. In `src/Dashboard.Client/Layout/MainLayout.razor.css`:
   - Replace hardcoded colors/borders with `var(--dash-*)` tokens.
   - Replace the stacked `< 768px` sidebar with a true slide-over off-canvas drawer (`position: fixed; inset: 0 auto 0 0; width: min(280px, 85vw); transform: translateX(-100%); z-index: 40;`) that slides to `translateX(0)` when `.mobile-drawer-open` is active, paired with `.sidebar-backdrop` (`position: fixed; inset: 0; background: rgba(0,0,0,0.5); z-index: 35`).
3. In `src/Dashboard.Client/Layout/NavMenu.razor.css`:
   - Replace all hardcoded colors/borders/radii with `var(--dash-*)` tokens.
   - Style `.mobile-drawer-close` (hidden on desktop `> 768px`, `44x44px` button on mobile) and `.nav-external-icon` (`↗`).

- [ ] **Step 4: Build solution with `-warnaserror` to verify clean CSS/scoped CSS compilation**

Run: `dotnet build MiniAppHub.slnx --configuration Release -warnaserror`
Expected: `0 Warning(s)`, `0 Error(s)`.

- [ ] **Step 5: Commit**

```bash
git add src/Dashboard.Client/wwwroot/index.html \
        src/Dashboard.Client/wwwroot/css/themes \
        src/Dashboard.Client/wwwroot/css/app.css \
        src/Dashboard.Client/Layout/MainLayout.razor.css \
        src/Dashboard.Client/Layout/NavMenu.razor.css
git commit -m "feat(client): add CSS design token system, 4 distinct themes, and mobile-first styles"
```

---

### Task 3: Dashboard Shell Integration (`MainLayout`, `TopBar` Theme Switcher, `NavMenu` Mobile Drawer)

**Files:**
- Modify: `src/Dashboard.Client/Layout/MainLayout.razor`
- Modify: `src/Dashboard.Client/Layout/TopBar.razor`
- Modify: `src/Dashboard.Client/Layout/NavMenu.razor`
- Test: `tests/Dashboard.Tests/Client/Layout/ThemeAndLayoutTests.cs`

**Interfaces:**
- Consumes: `IThemeService` (Task 1), `.dashboard-themed`, `data-dashboard-theme`, `.mobile-drawer-open`, `.sidebar-backdrop`, `.theme-select` (Task 2).
- Produces:
  - `MainLayout` renders `<div class="dashboard-shell dashboard-themed ..." data-dashboard-theme="@ThemeService.CurrentTheme.Id">`, subscribes to `ThemeService.ThemeChanged` and `Navigation.LocationChanged`, handles `Escape` keydown to close mobile drawer, and implements `IDisposable`.
  - `TopBar` exposes `IsMobileDrawerOpen` parameter and renders `<select id="dashboard-theme-select" class="theme-select" aria-label="Dashboard theme">` listing all `ThemeService.Themes`.
  - `NavMenu` exposes `OnCloseMobileDrawer` callback and renders mini-app links with `target="_blank" rel="noopener noreferrer"`.

- [ ] **Step 1: Write failing bUnit component tests for `TopBar`, `NavMenu`, and `MainLayout`**

Create `tests/Dashboard.Tests/Client/Layout/ThemeAndLayoutTests.cs` with a `FakeThemeService : IThemeService` covering:
1. `TopBar_RendersFourThemeOptions_AndCallsSetThemeAsyncOnChange`: verifies `<select id="dashboard-theme-select">` has 4 options (`midnight`, `paper`, `terminal`, `brutalist`) and changing it to `"brutalist"` invokes `SetThemeAsync("brutalist")`.
2. `MainLayout_AppliesCurrentThemeAttribute_AndUpdatesWhenThemeChanges`: verifies root `.dashboard-shell.dashboard-themed` has `data-dashboard-theme="midnight"`, and when `FakeThemeService` switches to `"paper"` and raises `ThemeChanged`, attribute updates to `"paper"`.
3. `MainLayout_MobileDrawer_OpensOnToggle_AndClosesOnBackdropClickAndEscapeAndNavigation`: clicks `.sidebar-toggle-btn` → `.mobile-drawer-open` added and `.sidebar-backdrop` visible; clicking `.sidebar-backdrop` removes `.mobile-drawer-open`; opening again and pressing `Escape` closes it; opening again and calling `NavigationManager.NavigateTo("/private")` closes it.
4. `NavMenu_MiniAppLink_OpensInNewTab`: verifies the `3D Token Generator` link (`href="tools/token-generator"`) has `target="_blank"` and `rel="noopener noreferrer"`.

- [ ] **Step 2: Run the new layout tests to verify they fail**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~ThemeAndLayoutTests"`
Expected: FAIL (missing theme select, missing `data-dashboard-theme`, missing mobile drawer/new-tab attributes).

- [ ] **Step 3: Implement `MainLayout.razor`, `TopBar.razor`, and `NavMenu.razor`**

1. Update `src/Dashboard.Client/Layout/MainLayout.razor`:
   - `@inject IThemeService ThemeService`, `@inject NavigationManager Navigation`, `@implements IDisposable`.
   - Subscribe to `ThemeService.ThemeChanged` and `Navigation.LocationChanged` in `OnInitialized`; unsubscribe in `Dispose`.
   - Call `await ThemeService.InitializeAsync()` in `OnAfterRenderAsync(bool firstRender)` when `firstRender`.
   - Track `_sidebarCollapsed` (desktop) and `_mobileDrawerOpen` (mobile) cleanly:
     - `ToggleSidebar()` toggles `_mobileDrawerOpen` (for mobile drawer) and `_sidebarCollapsed` on desktop — wait: even cleaner, keep desktop collapse button and mobile drawer trigger synced or separate so desktop users can still collapse AND mobile users can open/close the drawer! Specifically: `ToggleNavigation()` toggles `_mobileDrawerOpen` and `_sidebarCollapsed`? No — if a user clicks the button on desktop, `_mobileDrawerOpen` becoming true wouldn't affect desktop (since backdrop/drawer are `@media (max-width: 768px)`), AND on mobile `_sidebarCollapsed` is ignored so `.mobile-drawer-open` slides the full drawer in! Let's keep explicit `ToggleSidebar` (desktop) + mobile drawer toggle OR single toggle button that toggles `_sidebarCollapsed` on desktop and `_mobileDrawerOpen` on mobile cleanly:
       - If we have a single `.sidebar-toggle-btn` in `TopBar`: clicking it toggles `_mobileDrawerOpen` AND on desktop we have a separate desktop collapse toggle or the same button toggles `_sidebarCollapsed` on `> 768px` (note: in CSS, `.sidebar-collapsed` only affects `grid-template-columns` above `768px`, and `.mobile-drawer-open` + `.sidebar-backdrop` only activate at `@media (max-width: 768px)`!). Even better: closing the drawer sets `_mobileDrawerOpen = false` (and resets `_sidebarCollapsed = false`? No, leave `_sidebarCollapsed` untouched when backdrop/Escape/nav closes the mobile drawer!). That way both desktop collapse and mobile drawer work seamlessly with a single `☰` button AND zero JS resize listener overhead!
   - Handle `@onkeydown="HandleKeyDown"` on `.dashboard-shell` (`if (_mobileDrawerOpen && e.Key == "Escape") CloseMobileDrawer();`).
   - Render `.sidebar-backdrop` when `_mobileDrawerOpen` (clicking calls `CloseMobileDrawer`), hidden on desktop via CSS.
2. Update `src/Dashboard.Client/Layout/TopBar.razor`:
   - `@inject IThemeService ThemeService`, `@implements IDisposable`.
   - Subscribe to `ThemeService.ThemeChanged` in `OnInitialized`, unsubscribe in `Dispose`.
   - Render accessible theme switcher `<div class="theme-switcher">` with swatch indicator + `<select id="dashboard-theme-select" class="theme-select" aria-label="Dashboard theme" value="@ThemeService.CurrentTheme.Id" @onchange="OnThemeChangedAsync">`.
   - Add `aria-expanded="@IsMobileDrawerOpen"` and `aria-controls="dashboard-sidebar"` to `.sidebar-toggle-btn`.
3. Update `src/Dashboard.Client/Layout/NavMenu.razor`:
   - Add `[Parameter] public EventCallback OnCloseMobileDrawer { get; set; }` and render a mobile-only close button (`×`, `aria-label="Close navigation menu"`) in `.sidebar-header`.
   - Call `OnCloseMobileDrawer` when internal dashboard nav links (`Public View`, `Private View`) are clicked.
   - Change the `3D Token Generator` mini-app link to an `<a class="sidebar-link" href="tools/token-generator" target="_blank" rel="noopener noreferrer" title="Open 3D Token Generator in a new tab">` with a subtle `↗` indicator.

- [ ] **Step 4: Run `ThemeAndLayoutTests` and verify pass**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~ThemeAndLayoutTests"`
Expected: PASS (all 4 tests green).

- [ ] **Step 5: Commit**

```bash
git add src/Dashboard.Client/Layout/MainLayout.razor \
        src/Dashboard.Client/Layout/TopBar.razor \
        src/Dashboard.Client/Layout/NavMenu.razor \
        tests/Dashboard.Tests/Client/Layout/ThemeAndLayoutTests.cs
git commit -m "feat(client): wire theme switcher, mobile drawer, and new-tab mini-app nav"
```

---

### Task 4: Standalone `MiniAppLayout` Isolation & New-Tab Mini-App Launching Across Dashboard Pages

**Files:**
- Create: `src/Dashboard.Client/Layout/MiniAppLayout.razor`
- Create: `src/Dashboard.Client/Layout/MiniAppLayout.razor.css`
- Modify: `src/Dashboard.Client/Pages/TokenGenerator.razor:1-5`
- Modify: `src/Dashboard.Client/Pages/Home.razor:13-16`
- Modify: `src/Dashboard.Client/Pages/PrivateDashboard.razor:14-16`
- Modify: `src/Dashboard.Client/Components/Widgets/QuickLauncherWidget.razor:67-95`
- Modify: `tests/Dashboard.Tests/Client/Widgets/QuickLauncherWidgetTests.cs`
- Modify: `tests/Dashboard.Tests/Client/Layout/ThemeAndLayoutTests.cs`

**Interfaces:**
- Consumes: `MiniAppLayout` does NOT consume `IThemeService` and does NOT attach `.dashboard-themed` or `data-dashboard-theme`.
- Produces:
  - `MiniAppLayout.razor` — minimal standalone wrapper for `/tools/*` mini-apps with a compact top strip linking back to the dashboard (`href=""`) and `<main class="miniapp-content">@Body</main>`.
  - `TokenGenerator.razor` uses `@layout MiniAppLayout`.
  - All dashboard launch links to mini-apps (`Home.razor`, `PrivateDashboard.razor`, `QuickLauncherWidget.razor`) open with `target="_blank" rel="noopener noreferrer"`.

- [ ] **Step 1: Write failing tests for mini-app isolation and new-tab launch links**

1. Add to `tests/Dashboard.Tests/Client/Widgets/QuickLauncherWidgetTests.cs`:
   - `LauncherTiles_OpenInternalMiniAppsAndExternalLinksInNewTab`: verifies BOTH the `/tools/token-generator` tile (`IsInternal == true`) and external tiles render `target="_blank"` and `rel="noopener noreferrer"`.
2. Add to `tests/Dashboard.Tests/Client/Layout/ThemeAndLayoutTests.cs`:
   - `MiniAppLayout_DoesNotApplyDashboardThemeClassesOrAttributes`: renders `MiniAppLayout` and asserts it has `.miniapp-shell`, has NO `.dashboard-themed` class, and has NO `data-dashboard-theme` attribute.
   - `TokenGenerator_UsesMiniAppLayout`: inspects `typeof(TokenGenerator)` for `[LayoutAttribute]` and asserts `LayoutType == typeof(MiniAppLayout)`.
   - `HomeAndPrivateDashboard_MiniAppLinks_OpenInNewTab`: renders `Home` (with stubbed `DashboardApiClient`) and verifies the `tools/token-generator` link has `target="_blank"` and `rel="noopener noreferrer"`.

- [ ] **Step 2: Run the new tests to verify they fail**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~QuickLauncherWidgetTests|FullyQualifiedName~ThemeAndLayoutTests"`
Expected: FAIL (internal tiles still use `_self`, `MiniAppLayout` does not exist, `TokenGenerator` does not declare `@layout MiniAppLayout`).

- [ ] **Step 3: Implement `MiniAppLayout` and update mini-app launch links**

1. Create `src/Dashboard.Client/Layout/MiniAppLayout.razor` and `MiniAppLayout.razor.css`:
   - Minimal standalone layout with `<div class="miniapp-shell">`, a slim unobtrusive header bar (`MiniAppHub` brand + `← Dashboard` link), and `<main class="miniapp-content">@Body</main>`.
   - Styled with fixed neutral dark-slate colors inside `MiniAppLayout.razor.css` — completely independent of `--dash-*` variables and `.dashboard-themed`, so switching dashboard themes never affects any mini-app!
2. Add `@layout MiniAppLayout` at line 2 of `src/Dashboard.Client/Pages/TokenGenerator.razor` (leaving the rest of `TokenGenerator.razor` and `TokenGenerator.razor.css` 100% untouched).
3. Update `src/Dashboard.Client/Pages/Home.razor` and `src/Dashboard.Client/Pages/PrivateDashboard.razor`:
   - Add `target="_blank" rel="noopener noreferrer"` and `↗` to the `tools/token-generator` anchor buttons.
4. Update `src/Dashboard.Client/Components/Widgets/QuickLauncherWidget.razor`:
   - Change tile link `target="_blank"` and `rel="noopener noreferrer"` for all tiles (both `IsInternal` mini-apps and external links), and show `↗` in `.tile-arrow` + badge label `Mini-App ↗` (keeping `.tile-internal-badge` class intact).

- [ ] **Step 4: Run tests to verify pass**

Run: `dotnet test tests/Dashboard.Tests/Dashboard.Tests.csproj --filter "FullyQualifiedName~QuickLauncherWidgetTests|FullyQualifiedName~ThemeAndLayoutTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/Dashboard.Client/Layout/MiniAppLayout.razor \
        src/Dashboard.Client/Layout/MiniAppLayout.razor.css \
        src/Dashboard.Client/Pages/TokenGenerator.razor \
        src/Dashboard.Client/Pages/Home.razor \
        src/Dashboard.Client/Pages/PrivateDashboard.razor \
        src/Dashboard.Client/Components/Widgets/QuickLauncherWidget.razor \
        tests/Dashboard.Tests/Client/Widgets/QuickLauncherWidgetTests.cs \
        tests/Dashboard.Tests/Client/Layout/ThemeAndLayoutTests.cs
git commit -m "feat(client): isolate mini-apps in MiniAppLayout and launch in new tabs"
```

---

### Task 5: Architecture Docs Update & Full End-to-End Verification

**Files:**
- Modify: `docs/architecture.md` (document dashboard theme token architecture, adding new themes, and `MiniAppLayout` isolation)

**Interfaces:**
- Consumes: All files from Tasks 1–4.

- [ ] **Step 1: Document the dashboard theme system and mini-app isolation in `docs/architecture.md`**

Add a concise section in `docs/architecture.md` describing:
- Where theme token files live (`src/Dashboard.Client/wwwroot/css/themes/`), the `@layer base, theme, components` order, and how to add a new theme (1 CSS file + 1 entry in `ThemeService.Themes` + `index.html` link/FOUC list).
- Why `MiniAppLayout` is used by `/tools/*` mini-apps so they launch cleanly in new tabs with independent styling.

- [ ] **Step 2: Run full Release build (`-warnaserror`), full test suite, and Netlify publish verification**

Run:
```bash
dotnet restore MiniAppHub.slnx
dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror
dotnet test MiniAppHub.slnx --configuration Release --no-build --verbosity normal
dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build --output /tmp/polyapp-publish
```
Expected: `0 Warning(s)`, `0 Error(s)`, all unit & bUnit tests pass, publish succeeds cleanly.

- [ ] **Step 3: Live browser verification (Desktop + Mobile 390px, all 4 themes + `/tools/token-generator` isolation)**

Start `Dashboard.Client` locally (dev server) and verify via browser inspection:
- All 4 themes (`Midnight Slate`, `Warm Paper`, `Phosphor Terminal`, `Neo-Brutalist Pop`) render cleanly with distinct palettes, typography, card geometry, and contrast.
- Reload persists the selected theme without flash.
- Mobile viewport (`390px`) has zero horizontal overflow, clean topbar, working slide-over drawer + backdrop, and 2×2 AMS slots.
- Opening `/tools/token-generator` while the dashboard is set to a light theme (`Warm Paper` or `Neo-Brutalist Pop`) renders inside `MiniAppLayout` with its original dark-slate styling completely unaffected.

- [ ] **Step 4: Commit docs update**

```bash
git add docs/architecture.md
git commit -m "docs: document dashboard theme token system and MiniAppLayout isolation"
```
