# MiniAppHub Dashboard Theme System — Design Spec

## Intent & Why
Provide a flexible, easy-to-evolve styling foundation for the MiniAppHub dashboard with **4 visually distinct themes** that can be switched at runtime, while keeping standalone mini-apps completely insulated and delivering a first-class mobile experience.

## Goals
- **Flexible token-based styling:** Adding, tweaking, or swapping a dashboard theme requires only editing or adding a self-contained CSS token file and registering one metadata entry.
- **4 radically different themes:** Distinct palettes, light/dark `color-scheme` support, typography, corner radii, borders, shadows, surface patterns, and button treatments:
  1. **Midnight Slate** *(Dark, default)* — refined technical cockpit (deep navy, frosted top bar, cyan accents, soft rounded cards, geometric sans).
  2. **Warm Paper** *(Light)* — editorial daylight studio (warm alabaster canvas, ivory cards, editorial serif headings, hairline rules, terracotta & sage accents).
  3. **Phosphor Terminal** *(Dark)* — retro CRT ops console (obsidian canvas with subtle scanline texture, monospace typography, razor-sharp `2px` corners, luminous emerald phosphor).
  4. **Neo-Brutalist Pop** *(Light)* — bold graphic poster (cool chalk dot-grid canvas, sunshine-yellow sidebar, thick `2px` black ink outlines, hard offset shadows, cobalt & black accents).
- **Mini-app isolation & new-tab launching:**
  - Dashboard links to mini-apps (sidebar, Quick Launcher tiles, Public/Private header actions) open in a new tab (`target="_blank" rel="noopener noreferrer"`).
  - Mini-apps (including `/tools/token-generator`) render in an isolated standalone layout (`MiniAppLayout`) completely unaffected by dashboard theme tokens or overrides.
- **First-class mobile responsiveness across all 4 themes:**
  - Slide-over navigation drawer with backdrop and keyboard/Escape dismissal on `< 768px` viewports (replacing the tall stacked sidebar).
  - Compact, non-overflowing top bar and touch-friendly controls (`>= 44px` tap targets on mobile) down to `360px` width.
  - Responsive widget grids (e.g., 4-column AMS filament grid adapts to 2×2 on phones; forms and header actions stack cleanly).

## Non-Goals & Anti-Goals
- **Non-goal:** Server-side theme persistence in Azure Table Storage (local `localStorage` persistence with cross-tab sync is sufficient for now).
- **Non-goal:** Re-theming or modifying the 3D Token Generator mini-app's internal controls, Three.js viewport, or geometry logic.
- **Anti-goal:** Introducing a Node/npm build pipeline to GitHub Actions CI or Netlify (`ci-build.yml` and `netlify.toml` remain pure `.NET 10`).
- **Anti-goal:** Theme CSS bleeding into mini-apps or breaking existing Bootstrap utility classes used by mini-apps or existing bUnit test selectors.

## Constraints
- Target `.NET 10` Blazor WebAssembly (`Dashboard.Client`), zero warnings under `dotnet build MiniAppHub.slnx --configuration Release -warnaserror`.
- Preserve `bootstrap.min.css` intact for mini-app compatibility and existing bUnit button selectors (`btn-primary`, `btn-outline-info`, etc.).
- Maintain WCAG AA contrast (`>= 4.5:1` text, `>= 3:1` UI boundaries) and `@media (forced-colors: active)` resilience across all 4 themes.
- Prevent flash of unstyled/wrong theme (FOUC) on reload via a minimal synchronous inline `<script>` in `wwwroot/index.html`.

## Approaches Considered
1. **Pure CSS Design Tokens + `@layer` (keeping Bootstrap intact for mini-apps) — *Selected***
   - Semantic CSS custom properties + one CSS file per theme under `wwwroot/css/themes/` scoped via `[data-dashboard-theme="..."]` on the dashboard shell (`MainLayout`), while `MiniAppLayout` does not attach `data-dashboard-theme`.
   - *Trade-off:* Owns dashboard token & component rules directly, in exchange for zero build-pipeline changes, complete aesthetic freedom across dramatically different themes, and effortless theme additions later.
2. **Tailwind CSS v4 (+ optional DaisyUI)**
   - *Rejected:* Adds a CSS build step to local dev, `.github/workflows/ci-build.yml`, and `netlify.toml`, and requires rewriting most Razor component markup.
3. **Bootstrap 5 `--bs-*` variable overrides only**
   - *Rejected:* Forces maintaining two token vocabularies and makes non-Bootstrap aesthetics (Terminal, Neo-Brutalist) fight Bootstrap defaults while risking leakage into mini-apps.

## Key Decisions (Confirmed)
- **Theme switcher & persistence:** Compact theme selector in `TopBar` (and accessible on mobile), backed by `IThemeService` + a small ES module JS interop (`wwwroot/js/themeInterop.js`) storing the theme key in `localStorage` (`miniapp-dashboard-theme`), updating `document.documentElement` / `data-dashboard-theme` + `<meta name="color-scheme">`, and listening for cross-tab `storage` events.
- **Mini-app launch & isolation:**
  - `NavMenu`, `Home`, `PrivateDashboard`, and `QuickLauncherWidget` open mini-app links (`/tools/*` and external tiles) in a new tab (`target="_blank" rel="noopener noreferrer"`).
  - Add a minimal `MiniAppLayout.razor` (preserving the existing dark-slate canvas and Bootstrap baseline without dashboard theme overrides) and apply `@layout MiniAppLayout` to `TokenGenerator.razor` so mini-apps remain visually isolated when launched in a new tab.
- **Mobile navigation:** `MainLayout` tracks desktop collapsed state separately from mobile drawer open state, with backdrop click and route-change auto-close.

## Left to Implementation
- Exact semantic token naming (`--dash-*`), `@layer` order (`base`, `theme`, `components`), and per-theme CSS files (`midnight.css`, `paper.css`, `terminal.css`, `brutalist.css`).
- Exact responsive breakpoints and fluid spacing refinements across widgets.
- Unit and bUnit test coverage for `ThemeService`, `TopBar` theme selector, `MainLayout` mobile drawer, and `QuickLauncherWidget` new-tab links.
