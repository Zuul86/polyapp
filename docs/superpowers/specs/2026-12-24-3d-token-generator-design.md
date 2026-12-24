# In-Browser 3D Token Generator Design (PR 5)

**Date:** 2026-12-24
**Branch:** `pr-5-token-generator` (branched from `origin/main` after PR #9)
**Scope:** Project (Mini-App 1 at `/tools/token-generator`)

---

## 1. Intent & Why

Provide a 100% client-side, parametric 3D token designer inside MiniAppHub (`src/Dashboard.Client`) tailored for support-free two-color FDM printing on a Bambu Lab A1. The user designs custom two-sided tokens/coins (e.g., club or tabletop tokens with a flat coin base, raised outer rim, curved top/bottom rim text, and a crisp center emblem/artwork on each face) where the model exports as **two flat-bottomed halves that print face-up on `Z = 0` without supports and glue together cleanly** with optional alignment pins. Zero backend compute is used for 3D generation or `.stl` export; the existing Azure Functions `/api/items/tokens` endpoint is used only for saving and loading named JSON presets.

---

## 2. Goals, Non-Goals & Anti-Goals

### Goals
- **Parametric Two-Half Geometry (Support-Free Printing):**
  - Generate **Front Half** and **Back Half** directly face-up starting at `Z = 0` (build plate), each with base height `thicknessMm / 2` (enforced minimum `1.2 mm` per half).
  - Uniform-height raised outer rim (`rimWidthMm`, `rimReliefMm`) so rim, text, and emblem share a clean top Z height for single-swap AMS filament color changes.
  - **Independent Front and Back Curved Text:** Each face independently configures `TopRimText`, `BottomRimText`, `TextSizeMm`, and `TextDepthMm` (positive = emboss, negative = engrave). Top text arcs clockwise centered at 12 o'clock; bottom text arcs counter-clockwise centered at 6 o'clock so it reads left-to-right right-side-up.
  - **Independent Front and Back Center Artwork:** Each face accepts uploaded **SVG** (`image/svg+xml`, capped at **256 KB**) or **raster images** (`image/png`, `image/jpeg`, `image/webp`, accepted up to 2 MB at upload and automatically downscaled/re-encoded client-side to max `256×256` PNG before storing in `AssetDataUri`), plus a small set of built-in starter SVG emblems (Star, Shield, Gear, None) for instant testing. Raster images support both **Crisp Silhouette** (default thresholded flat-top extrusion for clean two-color FDM prints, supporting both emboss and engrave) and **Grayscale Heightmap** (continuous displacement relief with solid base skirt, emboss-only in v1 to keep rebuilds fast and manifold), plus `InvertHeightmap` and `Scale`.
  - **Support-Free Alignment Sockets & Printable Pegs:** When `SplitBody.Enabled == true` and `PinCount > 0` (0–4), cut cylindrical recessed sockets into the **flat underside (`Z = 0`)** of both halves (using `three-bvh-csg` subtraction, with X-mirrored coordinates on the Back Half so sockets align precisely when flipped bottom-to-bottom to glue) and generate `PinCount` matching chamfered solid alignment pegs placed flat on `Z = 0` beside the halves on the build plate. Socket depth accounts for both half thickness and any negative top-face engraving depth so at least `0.6 mm` of solid wall always remains, and printable peg height automatically shrinks to match the clamped socket depth (omitting sockets/pegs with a clear UI warning if usable peg height drops below `0.4 mm`). Setting `PinCount = 0` produces plain flat glue backs.
  - **Single-Piece Mode (`SplitBody.Enabled == false`):** Combines Front and Back halves back-to-back into one solid coin for inspection or non-split export.
- **Interactive 3D Viewport & Two-Tone Filament Preview:**
  - `Three.js` WebGL canvas with `OrbitControls`, responsive resize handling (`ResizeObserver`), soft studio lighting, build-plate grid, and configurable **Base** and **Accent/Relief** preview filament colors (default blue `#1d70d6` + yellow `#facc15`).
  - Toggle between **Build Plate** view (both halves flat face-up at `Z = 0` + alignment pegs beside them) and **Assembled Coin** view (back-to-back glued preview for 360° inspection), plus quick camera presets (**Front**, **Back**, **Isometric**).
  - Debounced live mesh rebuild (~200 ms) with mesh stats readout (triangle count, rebuild time, per-half thickness, socket wall safety).
- **Direct Browser Binary `.stl` Export:**
  - Export Z-up binary `.stl` files directly via `STLExporter` and Blob download:
    1. **Combined Build Plate (`.stl`)** — Front Half + Back Half + Alignment Pegs laid out on `Z = 0` spaced by `PartSpacingMm` (ready to drag into Bambu Studio).
    2. **Front Half (`.stl`)**
    3. **Back Half (`.stl`)**
    4. **Alignment Pegs (`.stl`)** (enabled when `SplitBody.Enabled && PinCount > 0`)
    5. When `SplitBody.Enabled == false`, export **Combined Token (`.stl`)**.
- **Preset Persistence (`/api/items/tokens`):**
  - Load saved `TokenPresetDto` presets from `DashboardApiClient.GetItemsAsync<TokenPresetDto>(PartitionKeys.Tokens)` with graceful offline fallback to the local default preset.
  - Save (upsert), create new, and delete presets via `DashboardApiClient.UpsertItemAsync` / `DeleteItemAsync`, surfacing non-crashing inline error/status banners when the API is offline or unauthorized.
- **Automated Testing:**
  - Unit tests for updated `TokenPresetDto` / `TokenFaceReliefDto` serialization and validation/clamping helpers.
  - bUnit component tests for `TokenGenerator.razor` verifying preset loading/saving/deleting, independent front/back text & artwork controls, "Copy Front to Back", split-body pin safety warning, and JS interop calls via bUnit's `JSInterop` mock.

### Non-Goals
- Server-side 3D rendering, CAD file conversion, or `.3mf` multi-material slicer project generation (standard binary `.stl` with uniform relief Z height is used directly in Bambu Studio).
- Custom uploaded `.ttf`/`.otf` font parsing in v1 (uses a single clean bold geometric typeface bundled/loaded for Three.js `TextGeometry`).
- Adding a Node/npm/Vite frontend build pipeline (must build and publish via `dotnet build` / `dotnet publish` alone for GitHub Actions and Netlify).

### Anti-Goals
- Protruding alignment pins on the bottom face of a half that would prevent flat, support-free build-plate adhesion.
- Breaking Blazor `.NET 10`'s `<script type="importmap"></script>` asset fingerprinting in `wwwroot/index.html`.
- Crashing `TokenGenerator.razor` when `Dashboard.Api` is stopped or when a user uploads a malformed/oversized file.

---

## 3. Constraints

- Target framework `.NET 10.0` (`<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`).
- Zero warnings/errors under `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`, `dotnet test MiniAppHub.slnx --configuration Release --no-build`, and `dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build`.
- `Dashboard.Shared` stays free of Blazor and Azure Functions dependencies, using `System.Text.Json` `[JsonPropertyName]` attributes only.
- `Dashboard.Client` communicates with `Dashboard.Api` exclusively through `DashboardApiClient` with offline resilience.
- All 3D generation and STL export execute client-side via `IJSObjectReference` ES module interop (`src/Dashboard.Client/wwwroot/js/tokenGeneratorInterop.js` + `src/Dashboard.Client/Services/TokenGeneratorJsInterop.cs` implementing `IAsyncDisposable`).

---

## 4. Approaches Considered

1. **Approach 1 — Direct 2-Half Constructive Pipeline (`Three.js` + selective `three-bvh-csg` + `STLExporter`) *(Chosen)***
   - Builds Front Half and Back Half directly face-up from `Z = 0` using solid primitives (base cylinder, extruded rim annulus, extruded curved glyphs, extruded SVG shapes or raster silhouette/heightmap geometry).
   - Uses `three-bvh-csg` selectively for boolean subtractions (underside alignment-pin sockets and negative/engraved text or artwork), while overlapping embossed solids slightly (`0.05 mm`) into the base and merging/exporting watertight solid meshes.
   - *Trade-off:* Fast interactive rebuilds (~100–300 ms) with crisp vector edges matching two-color FDM prints, avoiding slow/fragile CSG slicing across dense text/SVG triangles.
2. **Approach 2 — Single Solid Coin + CSG Half-Plane Slice (`Z = 0`)**
   - Builds one double-sided coin and slices it via `three-bvh-csg` box intersections.
   - *Trade-off:* Noticeably slower (1–4 s per edit) and far more prone to coplanar/non-manifold artifacts in Bambu Studio.
3. **Approach 3 — Pure 2D Canvas Heightmap Displacement**
   - Renders rim, text, and artwork to a 2D canvas and displaces a high-resolution vertex grid.
   - *Trade-off:* Produces stair-stepped/soft edges on curved text and vector logos rather than crisp vertical walls, and awkward socket geometry.

---

## 5. Architecture & Contracts

### 5.1 Shared Contract Updates (`src/Dashboard.Shared/Models/TokenPresetDto.cs`)

Move per-face curved text fields onto `TokenFaceReliefDto` so Front and Back faces are fully independent, and add preview filament color fields to `TokenPresetDto`:

- **`TokenFaceReliefDto`:**
  - `topRimText` (`string`, default `""`)
  - `bottomRimText` (`string`, default `""`)
  - `textSizeMm` (`double`, default `2.8`)
  - `textDepthMm` (`double`, default `0.8`, positive = emboss, negative = engrave)
  - `enabled` (`bool`, default `false` — controls center artwork)
  - `depthMm` (`double`, default `0.8`, positive = emboss, negative = engrave)
  - `scale` (`double`, default `0.55`)
  - `useHeightmap` (`bool`, default `false` — `false` = crisp thresholded silhouette for raster images, `true` = continuous grayscale heightmap; SVGs always extrude as crisp vectors)
  - `invertHeightmap` (`bool`, default `false`)
  - `builtInIcon` (`string?`, default `null` — `"star" | "shield" | "gear" | null`; used when `assetDataUri` is empty)
  - `assetDataUri` (`string?`)
  - `assetFileName` (`string?`)
- **`TokenPresetDto` (inherits `CosmosDocument`, `PartitionKey = PartitionKeys.Tokens`):**
  - `name` (`required string`)
  - `diameterMm` (`double`, default `40.0`)
  - `thicknessMm` (`double`, default `4.0`)
  - `rimWidthMm` (`double`, default `2.6`)
  - `rimReliefMm` (`double`, default `0.8`)
  - `baseColorHex` (`string`, default `"#1d70d6"`)
  - `accentColorHex` (`string`, default `"#facc15"`)
  - `frontFace` (`TokenFaceReliefDto`, default initialized with `"MINI APP HUB"` / `"3D TOKEN"` and `"star"` built-in icon enabled so the first load looks immediately like a finished token)
  - `backFace` (`TokenFaceReliefDto`, default initialized with `"POLYAPP"` / `"2026"` and `Enabled = false`)
  - `splitBody` (`SplitBodyOptionsDto` — keeps existing coded defaults: `enabled = true`, `pinCount = 2`, `pinDiameterMm = 3.2`, `pinHeightMm = 1.4`, `clearanceToleranceMm = 0.2`, `partSpacingMm = 6.0`)
- **Schema Migration Note *(Builder Call)*:** Because live Cosmos DB infrastructure (`infra/main.bicep`) is not yet deployed and only local `InMemoryUserItemsRepository` seeds a starter preset, moving `topRimText`/`bottomRimText`/`textSizeMm`/`textDepthMm` onto `TokenFaceReliefDto` is a clean schema update (updating `InMemoryUserItemsRepository.SeedDefaults()` and `SharedModelsTests.cs` in PR 5 without a legacy flat-field migration converter).
- **Relief Height Coupling *(Builder Call)*:** `rimReliefMm`, `textDepthMm`, and artwork `depthMm` all default to `0.8 mm` for single-swap two-color prints out of the box, while remaining independently editable (with a one-click **"Match Rim Height"** button in each face tab so users can re-sync heights anytime).
- **Shared Validation & Socket/Peg Safety (`TokenPresetValidator` in `Dashboard.Shared`) *(Builder Call)*:**
  - Pure static helper shared by both C# UI validation/warnings and mirrored in JS mesh generation:
  - `halfBaseHeight = Math.Max(1.2, thicknessMm / 2.0)`
  - Per-face max engraving depth: `engraveDepth(face) = Math.Max(Math.Max(0, -face.TextDepthMm), face.Enabled && !face.UseHeightmap ? Math.Max(0, -face.DepthMm) : 0)`
  - `maxSafeSocketDepth = Math.Max(0, halfBaseHeight - Math.Max(engraveDepth(front), engraveDepth(back)) - 0.6)`
  - `requestedSocketDepth = pinHeightMm / 2.0 + clearanceToleranceMm`
  - `effectiveSocketDepth = Math.Clamp(requestedSocketDepth, 0, maxSafeSocketDepth)`
  - `effectivePegHeight = Math.Max(0, 2.0 * (effectiveSocketDepth - clearanceToleranceMm))`
  - If `effectivePegHeight < 0.4`, sockets and pegs are omitted (`HasUsablePins = false`) and a clear UI warning is shown explaining whether thickness is too thin or engraving is too deep.
  - When `face.UseHeightmap == true`, `face.DepthMm` is clamped to `>= 0` (emboss-only in v1) so heightmaps never require slow/fragile CSG subtraction against 30k-triangle meshes.
- **Asset Size Guard for Cosmos DB 2 MB Limit *(Builder Call)*:**
  - Uploaded SVGs (`image/svg+xml`) are rejected client-side if larger than `256 KB`.
  - Uploaded raster images (`image/png`, `image/jpeg`, `image/webp`, up to 2 MB input) are downscaled on an offscreen canvas to max `256×256` PNG Data URI (~10–40 KB) before assigning `AssetDataUri`, guaranteeing saved `TokenPresetDto` documents stay well under Cosmos DB's 2 MB document limit with zero external blob storage required.

### 5.2 Client API Methods (`src/Dashboard.Client/Services/DashboardApiClient.cs`)

Matches the existing `QuickLauncherWidget` auth/persistence pattern (globally shared presets in Cosmos DB `UserItems` partition `"tokens"`, deferring Auth0 Bearer token attachment and per-user scoping to the later production Auth0/infra PR *(Builder Call)*):

Add typed token-preset convenience wrappers (with offline fallback on read, matching `GetWidgetsAsync`):
- `GetTokenPresetsAsync(CancellationToken)` — calls `GET api/items/tokens`; falls back to a built-in starter preset list if offline or malformed JSON.
- `SaveTokenPresetAsync(TokenPresetDto, CancellationToken)` — calls `POST api/items/tokens`.
- `DeleteTokenPresetAsync(string id, CancellationToken)` — calls `DELETE api/items/tokens/{escapedId}`.

### 5.3 JavaScript 3D Engine & Blazor Interop

- **Module loading (zero importmap conflict):**
  - `src/Dashboard.Client/wwwroot/js/tokenGeneratorInterop.js` imports pinned ESM modules directly from `esm.sh`:
    - `three@0.179.0`
    - `three@0.179.0/examples/jsm/controls/OrbitControls.js`
    - `three@0.179.0/examples/jsm/exporters/STLExporter.js`
    - `three@0.179.0/examples/jsm/loaders/FontLoader.js`
    - `three@0.179.0/examples/jsm/loaders/SVGLoader.js`
    - `three@0.179.0/examples/jsm/geometries/TextGeometry.js`
    - `three@0.179.0/examples/jsm/utils/BufferGeometryUtils.js`
    - `three-bvh-csg@0.0.19?deps=three@0.179.0`
  - Vendor `helvetiker_bold.typeface.json` locally under `src/Dashboard.Client/wwwroot/fonts/helvetiker_bold.typeface.json` (or load from relative `./fonts/helvetiker_bold.typeface.json` with fallback to `esm.sh` font URL) so font loading is fast and reliable.
- **Coordinate System & Mesh Construction:**
  - All parts are constructed in **Z-up millimeter coordinates** (`Z = 0` = flat bottom on build plate).
  - The preview container rotates the scene root by `-Math.PI / 2` on X for Three.js Y-up `OrbitControls`, while `STLExporter` exports the unrotated Z-up meshes so `.stl` files drop flat onto the Bambu Studio build plate.
  - **Socket Mirroring Rule:** For `i = 0 .. pinCount - 1`, Front Half sockets sit at `(r * cos(theta_i), r * sin(theta_i))`; Back Half sockets sit at `(-r * cos(theta_i), r * sin(theta_i))` so flipping Back Half 180° around Y aligns every socket bottom-to-bottom.
  - **Two-Tone Material Separation:** Base disc uses `baseColorHex` material; raised rim, embossed text, and embossed artwork use `accentColorHex` material (for visual preview only; `.stl` exports pure geometry).
  - **Memory Hygiene:** Every rebuild disposes all previous `BufferGeometry` and `Material` instances before replacing meshes; `dispose()` disconnects `ResizeObserver`, cancels `requestAnimationFrame`, disposes `OrbitControls`, scene resources, and `WebGLRenderer`.
- **Interop Service (`src/Dashboard.Client/Services/TokenGeneratorJsInterop.cs`):**
  - Implements `ITokenGeneratorJsInterop` + `IAsyncDisposable` (registered `Scoped` in `Program.cs`).
  - Methods:
    - `InitializeAsync(ElementReference canvasContainer, TokenPresetDto initialPreset, string viewMode)` → returns `TokenMeshStats` (`TriangleCount`, `RebuildDurationMs`, `HalfThicknessMm`, `EffectiveSocketDepthMm`, `WarningMessage?`).
    - `UpdateTokenAsync(TokenPresetDto preset, string viewMode)` → returns `TokenMeshStats`.
    - `SetCameraViewAsync(string presetView)` (`"front" | "back" | "iso"`).
    - `ExportStlAsync(string exportTarget, string fileName)` (`"plate" | "front" | "back" | "pegs" | "combined"`).
    - `DisposeAsync()` — catches `JSDisconnectedException` cleanly.

### 5.4 Blazor Workspace UI (`src/Dashboard.Client/Pages/TokenGenerator.razor`)

- **Preset Toolbar:** Select saved preset, edit Preset Name, `Save Preset`, `New`, `Delete`, inline status/error message.
- **Left Control Panel (Tabbed):**
  1. `Dimensions & Colors` — Diameter, Total Thickness, Rim Width, Rim Relief, Base Color, Accent Color.
  2. `Front Face` — Top Rim Text, Bottom Rim Text, Text Size, Text Depth, Artwork source (Built-in icon selector + `<InputFile>` SVG/PNG/JPG upload + Clear), Artwork Scale, Relief Depth, Raster Style (`Crisp Silhouette` vs `Grayscale Heightmap`), Invert.
  3. `Back Face` — Same independent controls + `Copy Front to Back` button.
  4. `Split & Pins` — Split-Body toggle, Pin Count (0–4), Pin Diameter, Pin Height, Clearance Tolerance, Build-Plate Spacing, plus live socket-wall safety badge/warning.
- **Right Viewport Panel:**
  - Top bar: View Mode toggle (`Build Plate` | `Assembled Coin`), Camera buttons (`Front`, `Back`, `Iso`), live stats pill (`triangles`, `ms`, `half thickness`).
  - WebGL canvas container (responsive min-height ~520px, dark studio background matching MiniAppHub theme).
  - Bottom export bar: `Download Build Plate (.stl)`, `Front Half (.stl)`, `Back Half (.stl)`, `Alignment Pegs (.stl)` (or `Download Combined Token (.stl)` when split-body is disabled).

---

## 6. What's Left to the Builder

- Exact CSS class names and dark-theme styling matching `src/Dashboard.Client/wwwroot/css/app.css`.
- Exact debounce interval tuning (target ~200 ms) and canvas raster sampling resolution (target 96–128 px grid for crisp silhouettes/heightmaps without UI lag).
- Exact angular spacing algorithm for curved rim text (proportional glyph advance widths mapped to arc radians around `textRadius` with gentle auto-fit clamping if a long string exceeds ~150° of arc).
- Exact built-in starter SVG path definitions (e.g., Star, Shield, Gear).
- Splitting the JS engine into clean ES modules under `wwwroot/js/` (e.g., `tokenGeneratorInterop.js` + `tokenGeometryBuilder.js`) if that improves readability.
