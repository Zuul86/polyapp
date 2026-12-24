# In-Browser 3D Token Generator (PR 5) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Implement the 100% client-side In-Browser 3D Token Generator at `/tools/token-generator` with independent Front/Back curved rim text, SVG & raster artwork embossing/engraving, support-free two-half Z=0 printing with recessed alignment sockets and printable pegs, interactive Two-Tone Three.js preview, binary `.stl` export, Cosmos DB preset CRUD, and automated xUnit + bUnit tests.

**Architecture:** Extend `TokenPresetDto` / `TokenFaceReliefDto` in `Dashboard.Shared` with per-face curved text and a pure `TokenPresetValidator` shared safety contract. Implement the 3D mesh builder (`tokenGeometryBuilder.js`) and Three.js scene/exporter wrapper (`tokenGeneratorInterop.js`) as ES modules using pinned `esm.sh` imports (`three@0.179.0` + `three-bvh-csg@0.0.19?deps=three@0.179.0`) and a vendored bold typeface JSON, bridged to `TokenGenerator.razor` via an injectable `ITokenGeneratorJsInterop` (`IAsyncDisposable`) service and `DashboardApiClient`.

**Tech Stack:** .NET 10.0, Blazor WebAssembly, Three.js (`0.179.0`), `three-bvh-csg` (`0.0.19`), `STLExporter`, `SVGLoader`, xUnit 2.9.3, bUnit 2.15.2.

**Spec:** `docs/superpowers/specs/2026-12-24-3d-token-generator-design.md`

## Global Constraints

- Target framework `net10.0` with `<Nullable>enable</Nullable>` and `<ImplicitUsings>enable</ImplicitUsings>`.
- Zero warnings/errors under `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`, `dotnet test`, and `dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build`.
- Do not modify `<script type="importmap"></script>` in `src/Dashboard.Client/wwwroot/index.html` (owned by Blazor `.NET 10`).
- No Node/npm/Vite frontend build step; everything builds via `dotnet build` / `dotnet publish`.
- `Dashboard.Shared` has zero Blazor/Functions dependencies and uses `System.Text.Json` `[JsonPropertyName]` attributes exclusively.
- Exported binary `.stl` files use Z-up millimeter coordinates with all printable parts resting flat on `Z = 0`.
- Keep `SplitBodyOptionsDto` defaults unchanged (`PinDiameterMm = 3.2`, `PinHeightMm = 1.4`, `ClearanceToleranceMm = 0.2`, `PartSpacingMm = 6.0`).

## Review Focus

1. **Oversized or malformed artwork uploads:** SVGs `> 256 KB`, rasters `> 2 MB`, or invalid files must be rejected with an inline banner without crashing or overwriting the active preset; valid rasters must be downscaled client-side to max `256×256` PNG so saved presets stay well under Cosmos DB's 2 MB document limit. Pinned in Task 5 & Task 6.
2. **Engraving colliding with underside alignment sockets:** Negative `TextDepthMm`/`DepthMm` on thin tokens must never punch through into underside sockets or leave printable pegs taller than clamped sockets (`effectiveSocketDepth`, `effectivePegHeight`, omit pins below `0.4 mm` with a UI warning). Pinned in Task 1 & Task 6.
3. **Rapid slider/text edits & navigation disposal:** Debounced rebuilds (~200 ms) must cancel superseded updates, dispose prior Three.js geometries/materials on every rebuild, and swallow `JSDisconnectedException` / `ObjectDisposedException` cleanly on page unload. Pinned in Task 3, Task 4 & Task 6.
4. **Offline or `401 Unauthorized` backend resilience:** `TokenGenerator.razor` must fall back to a local default preset when `Dashboard.Api` is down, keep 3D preview and `.stl` export working offline, and show a non-crashing inline error on failed Save/Delete. Pinned in Task 2 & Task 6.
5. **Back-face socket mirroring & Z-up STL flatness:** Front Half sockets at `(x, y)` must mirror to `(-x, y)` on Back Half so flipping bottom-to-bottom aligns pins; exported `.stl` meshes must stay Z-up on `Z = 0` (independent of the preview viewport's `-Math.PI / 2` X display rotation). Pinned in Task 3.

---

### Task 1: Update `TokenPresetDto` Contracts, Add `TokenPresetValidator`, and Update Seed Data

**Files:**
- Modify: `src/Dashboard.Shared/Models/TokenPresetDto.cs`
- Create: `src/Dashboard.Shared/Models/TokenPresetValidator.cs`
- Modify: `src/Dashboard.Api/Services/InMemoryUserItemsRepository.cs`
- Modify: `tests/Dashboard.Tests/Shared/SharedModelsTests.cs`
- Create: `tests/Dashboard.Tests/Shared/TokenPresetValidatorTests.cs`

**Interfaces:**
- Consumes: `CosmosDocument`, `PartitionKeys.Tokens`.
- Produces:
  - Updated `TokenFaceReliefDto`: `TopRimText`, `BottomRimText`, `TextSizeMm` (`2.8`), `TextDepthMm` (`0.8`), `Enabled`, `DepthMm` (`0.8`), `Scale` (`0.55`), `UseHeightmap` (`false`), `InvertHeightmap` (`false`), `BuiltInIcon` (`string?`), `AssetDataUri` (`string?`), `AssetFileName` (`string?`).
  - Updated `TokenPresetDto`: `Name`, `DiameterMm` (`40.0`), `ThicknessMm` (`4.0`), `RimWidthMm` (`2.6`), `RimReliefMm` (`0.8`), `BaseColorHex` (`"#1d70d6"`), `AccentColorHex` (`"#facc15"`), `FrontFace`, `BackFace`, `SplitBody`.
  - `TokenPresetSafetyReport` record (`HalfBaseHeightMm`, `MaxSafeSocketDepthMm`, `EffectiveSocketDepthMm`, `EffectivePegHeightMm`, `HasUsablePins`, `IsClamped`, `WarningMessage`).
  - `TokenPresetValidator.Normalize(TokenPresetDto preset) -> TokenPresetDto` and `TokenPresetValidator.Evaluate(TokenPresetDto preset) -> TokenPresetSafetyReport`, plus constants `MaxSvgBytes = 256 * 1024`, `MaxRasterUploadBytes = 2 * 1024 * 1024`, `MaxRasterDimensionPx = 256`.

- [ ] **Step 1: Write failing tests in `tests/Dashboard.Tests/Shared/TokenPresetValidatorTests.cs` and update `SharedModelsTests.cs`**

Cover:
- `SharedModelsTests.TokenPresetDto_JsonRoundTrip_PreservesIndependentFacesAndColors`: round-trips `TokenPresetDto` asserting per-face `topRimText`, `bottomRimText`, `textSizeMm`, `textDepthMm`, `useHeightmap`, `builtInIcon`, `baseColorHex`, `accentColorHex`, and `SplitBody` defaults (`3.2`, `1.4`, `0.2`).
- `Evaluate_DefaultPreset_ProducesSafeUnclampedSocketsAndPegs`: asserts `HalfBaseHeightMm == 2.0`, `EffectiveSocketDepthMm == 0.9`, `EffectivePegHeightMm == 1.4`, `HasUsablePins == true`, `IsClamped == false`, `WarningMessage == null`.
- `Evaluate_DeepEngraving_ClampsSocketDepthAndShrinksPegHeight`: with `ThicknessMm = 3.6` (`halfBase = 1.8`), `FrontFace.TextDepthMm = -0.8`, `PinHeightMm = 1.4`, `Clearance = 0.2`, asserts `MaxSafeSocketDepthMm == 0.4`, `EffectiveSocketDepthMm == 0.4`, `EffectivePegHeightMm == 0.4`, `HasUsablePins == true`, `IsClamped == true`, non-null `WarningMessage`.
- `Evaluate_ThroughHoleRisk_OmitsPinsWhenUsablePegHeightBelowMinimum`: with `ThicknessMm = 2.4` (`halfBase = 1.2`), `FrontFace.DepthMm = -0.6` (`Enabled = true`), asserts `MaxSafeSocketDepthMm == 0.0`, `HasUsablePins == false`, `EffectivePegHeightMm == 0.0`, non-null `WarningMessage`.
- `Normalize_HeightmapMode_ClampsNegativeDepthToZero`: with `UseHeightmap = true` and `DepthMm = -0.8`, asserts `Normalize` clamps `DepthMm` to `0.0` (while keeping negative `DepthMm` when `UseHeightmap = false`).
- `Normalize_ClampsOutOfRangeDimensionsAndPinCounts`: clamps `DiameterMm` (`20..100`), `ThicknessMm` (`2.4..12`), `RimWidthMm` (`1..8`), `RimReliefMm` (`0.2..2.5`), `PinCount` (`0..4`).

- [ ] **Step 2: Update `src/Dashboard.Shared/Models/TokenPresetDto.cs`, create `src/Dashboard.Shared/Models/TokenPresetValidator.cs`, and update `InMemoryUserItemsRepository.SeedDefaults()`**

Implement exact JSON property names and clamping/safety formulas from the spec Section 5.1. Update `InMemoryUserItemsRepository.SeedDefaults()` to construct `preset-default-commemorative` using `FrontFace` (`"MINI APP HUB"` / `"DOTNET 10 EDITION"`, `BuiltInIcon = "star"`, `Enabled = true`) and `BackFace` (`"POLYAPP"` / `"2026"`).

- [ ] **Step 3: Build Release (`-warnaserror`) and run shared tests**

Run: `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror` (and `dotnet test --filter "FullyQualifiedName~Shared"`).
Expected: `0 Warning(s)`, `0 Error(s)`, all shared & validator tests pass.

- [ ] **Step 4: Commit**

```powershell
git add src/Dashboard.Shared/Models src/Dashboard.Api/Services/InMemoryUserItemsRepository.cs tests/Dashboard.Tests/Shared
git commit -m "feat(shared): add per-face token text contracts and TokenPresetValidator"
```

---

### Task 2: Add Typed Token Preset Methods to `DashboardApiClient`

**Files:**
- Modify: `src/Dashboard.Client/Services/DashboardApiClient.cs`
- Modify: `tests/Dashboard.Tests/Client/DashboardApiClientTests.cs`

**Interfaces:**
- Consumes: `TokenPresetDto`, `PartitionKeys.Tokens`, `DashboardApiClient`.
- Produces:
  - `DashboardApiClient.CreateDefaultTokenPreset() -> TokenPresetDto` (static factory for local default preset)
  - `DashboardApiClient.GetTokenPresetsAsync(CancellationToken = default) -> Task<IReadOnlyList<TokenPresetDto>>` (offline/500/invalid-JSON resilient fallback returning `[CreateDefaultTokenPreset()]`)
  - `DashboardApiClient.SaveTokenPresetAsync(TokenPresetDto preset, CancellationToken = default) -> Task<TokenPresetDto?>`
  - `DashboardApiClient.DeleteTokenPresetAsync(string id, CancellationToken = default) -> Task<bool>`

- [ ] **Step 1: Add unit tests to `tests/Dashboard.Tests/Client/DashboardApiClientTests.cs`**

Cover:
- `GetTokenPresetsAsync_ReturnsApiPresets_WhenOnline`
- `GetTokenPresetsAsync_ReturnsDefaultFallback_WhenOffline500OrInvalidJson`
- `SaveTokenPresetAsync_PostsToTokensPartition_AndReturnsSavedPreset`
- `DeleteTokenPresetAsync_SendsDeleteWithEscapedId`

- [ ] **Step 2: Implement `CreateDefaultTokenPreset`, `GetTokenPresetsAsync`, `SaveTokenPresetAsync`, and `DeleteTokenPresetAsync` in `DashboardApiClient.cs`**

Follow the exact resilient `try/catch` pattern used by `GetWidgetsAsync` and `GetPrintMonitorFeedAsync`.

- [ ] **Step 3: Build Release (`-warnaserror`) and run client tests**

Run: `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`
Expected: `0 Warning(s)`, `0 Error(s)`.

- [ ] **Step 4: Commit**

```powershell
git add src/Dashboard.Client/Services/DashboardApiClient.cs tests/Dashboard.Tests/Client/DashboardApiClientTests.cs
git commit -m "feat(client): add resilient token preset API methods to DashboardApiClient"
```

---

### Task 3: Vendor Bold Typeface Font and Implement Three.js + CSG + STL Geometry Modules

**Files:**
- Create: `src/Dashboard.Client/wwwroot/fonts/helvetiker_bold.typeface.json`
- Create: `src/Dashboard.Client/wwwroot/js/tokenGeometryBuilder.js`
- Create: `src/Dashboard.Client/wwwroot/js/tokenGeneratorInterop.js`

**Interfaces:**
- Consumes: Pinned ESM modules from `esm.sh` (`three@0.179.0`, `OrbitControls`, `STLExporter`, `FontLoader`, `SVGLoader`, `TextGeometry`, `BufferGeometryUtils`, `three-bvh-csg@0.0.19?deps=three@0.179.0`), `./fonts/helvetiker_bold.typeface.json` (with `esm.sh` fallback), and serialized `TokenPresetDto` JSON.
- Produces ES module exports from `./js/tokenGeneratorInterop.js`:
  - `initScene(containerEl, preset, viewMode) -> Promise<TokenMeshStats>`
  - `updateToken(preset, viewMode) -> Promise<TokenMeshStats>`
  - `setCameraView(presetView)` (`"front" | "back" | "iso"`)
  - `exportStl(exportTarget, fileName)` (`"plate" | "front" | "back" | "pegs" | "combined"`)
  - `normalizeRasterImage(dataUri, maxSize) -> Promise<string>`
  - `dispose()`

- [ ] **Step 1: Vendor `helvetiker_bold.typeface.json` into `src/Dashboard.Client/wwwroot/fonts/helvetiker_bold.typeface.json`**

Download Three.js `0.179.0` `helvetiker_bold.typeface.json` into `wwwroot/fonts/` and verify valid JSON (`glyphs` key present).

- [ ] **Step 2: Create `src/Dashboard.Client/wwwroot/js/tokenGeometryBuilder.js`**

Implement pure Z-up millimeter geometry builders:
- `evaluateSafety(preset)` mirroring `TokenPresetValidator.Evaluate` exactly (`halfBaseHeight`, `maxSafeSocketDepth`, `effectiveSocketDepth`, `effectivePegHeight`, `hasUsablePins`, `warningMessage`).
- `BUILT_IN_SVG_ICONS` (`star`, `shield`, `gear`) as clean closed SVG paths.
- `buildFaceHalf(preset, face, font, isBackHalf, safety)`:
  - Base disc cylinder (`Z = 0` to `Z = halfBaseHeight`, 96 radial segments, Z-up).
  - Outer rim annulus (`outerRadius = R`, `innerRadius = R - rimWidthMm`, extruded from `Z = halfBaseHeight - 0.05` to `Z = halfBaseHeight + rimReliefMm`).
  - Curved top & bottom rim text via `TextGeometry` using proportional glyph advances mapped to arc radians around `textRadius = R - rimWidthMm - textSizeMm * 0.72` (top clockwise around `+Y`, bottom counter-clockwise upright around `-Y`, auto-clamping angular spread if text exceeds `150°`). Positive `textDepthMm` adds to accent mesh group (`Z = halfBaseHeight - 0.05` up); negative `textDepthMm` collects into subtraction brush list.
  - Center face artwork:
    - SVG (`assetDataUri` starting with `data:image/svg+xml` or `builtInIcon`): `SVGLoader` -> `SVGLoader.createShapes` -> `ExtrudeGeometry`, centered & scaled to `(2 * (R - rimWidthMm)) * scale` (flipping SVG Y-down to Z-up +Y). Positive `depthMm` -> accent group; negative `depthMm` -> subtraction list.
    - Raster (`data:image/png|jpeg|webp`): offscreen canvas `112×112` circular-masked luminance sampling with `invertHeightmap`:
      - `useHeightmap == false` (Crisp Silhouette): thresholded binary mask turned into crisp flat-top extruded relief (`depthMm > 0` emboss, `depthMm < 0` subtract).
      - `useHeightmap == true` (Grayscale Heightmap): watertight manifold displaced top grid with closed vertical skirt and bottom cap (`depthMm >= 0` emboss-only).
  - Underside alignment sockets (`splitBody.enabled && pinCount > 0 && safety.hasUsablePins`): `pinCount` cylinders cut via `three-bvh-csg` `SUBTRACTION` from `Z = -0.05` to `Z = effectiveSocketDepth` at radius `pinRingRadius = Math.max(pinDiameterMm * 1.4, (R - rimWidthMm) * 0.45)`. Mirror X (`-x, y`) when `isBackHalf == true` so flipping bottom-to-bottom aligns every socket.
  - Return `{ baseGeometry, accentGeometry, mergedExportGeometry, triangleCount }` (making sure all non-indexed geometries have normalized attributes before merging).
- `buildAlignmentPegs(preset, safety)`: `pinCount` chamfered solid cylinders of radius `pinDiameterMm / 2` and height `safety.effectivePegHeight`, resting flat on `Z = 0`, laid out in a neat row.
- `buildSceneParts(preset, font)`: builds `{ frontHalf, backHalf, pegs, combinedToken, safety, totalTriangles }`.

- [ ] **Step 3: Create `src/Dashboard.Client/wwwroot/js/tokenGeneratorInterop.js`**

Implement:
- Scene setup (`WebGLRenderer` with antialias + pixelRatio cap 2, studio dark background `#0b1120`, hemisphere + directional + fill lights, `GridHelper` styled like a 256×256 mm Bambu A1 build plate, `OrbitControls`, `ResizeObserver`).
- Display root group rotated `-Math.PI / 2` around X for Y-up viewing, while keeping raw Z-up export meshes stored separately for `STLExporter` (`{ binary: true }`).
- `viewMode === "plate"`: Front Half at `(-offsetX, 0, 0)`, Back Half at `(+offsetX, 0, 0)`, and Pegs beside/below at `Z = 0` spaced by `partSpacingMm`.
- `viewMode === "assembled"`: Front Half at `Z = 0` facing `+Z`, Back Half rotated `Math.PI` around Y at `Z = 0` facing `-Z` (so the complete glued coin orbits in 360° with two-tone materials `baseColorHex` and `accentColorHex`).
- `setCameraView("front" | "back" | "iso")`: smoothly repositions camera & `OrbitControls.target`.
- `exportStl(exportTarget, fileName)`: clones the requested raw Z-up geometry/group (`plate`, `front`, `back`, `pegs`, `combined`), exports binary STL via `STLExporter`, triggers anchor Blob download (`application/octet-stream`), and revokes the ObjectURL.
- `normalizeRasterImage(dataUri, maxSize)`: draws Data URI onto offscreen canvas capped at `maxSize × maxSize` preserving aspect ratio, returns PNG Data URI.
- Complete GPU resource disposal (`geometry.dispose()`, `material.dispose()`) on every `updateToken` and on `dispose()`.

- [ ] **Step 4: Verify Blazor WASM Release build & publish includes `wwwroot/fonts/` and `wwwroot/js/`**

Run: `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`
Expected: `0 Warning(s)`, `0 Error(s)`.

- [ ] **Step 5: Commit**

```powershell
git add src/Dashboard.Client/wwwroot/fonts src/Dashboard.Client/wwwroot/js
git commit -m "feat(client): add Three.js, CSG, and binary STL token generator engine"
```

---

### Task 4: Add `ITokenGeneratorJsInterop` Service, Register in DI, and Unit Test

**Files:**
- Create: `src/Dashboard.Client/Services/ITokenGeneratorJsInterop.cs`
- Create: `src/Dashboard.Client/Services/TokenGeneratorJsInterop.cs`
- Modify: `src/Dashboard.Client/Program.cs`
- Create: `tests/Dashboard.Tests/Client/TokenGeneratorJsInteropTests.cs`

**Interfaces:**
- Consumes: `IJSRuntime`, `ElementReference`, `TokenPresetDto`, `./js/tokenGeneratorInterop.js`.
- Produces:
  - `TokenMeshStats` record (`TriangleCount`, `RebuildDurationMs`, `HalfThicknessMm`, `EffectiveSocketDepthMm`, `EffectivePegHeightMm`, `HasUsablePins`, `WarningMessage`).
  - `ITokenGeneratorJsInterop : IAsyncDisposable` registered as `Scoped` in `Program.cs`.

- [ ] **Step 1: Write `tests/Dashboard.Tests/Client/TokenGeneratorJsInteropTests.cs` (using bUnit `BunitContext` + `JSInterop`)**

Cover:
- `InitializeAsync_ImportsModuleAndInvokesInitScene`
- `UpdateTokenAsync_InvokesUpdateTokenOnImportedModule`
- `SetCameraViewAsync_AndExportStlAsync_ForwardArguments`
- `NormalizeRasterDataUriAsync_InvokesNormalizeRasterImage`
- `DisposeAsync_SwallowsJSDisconnectedException`

- [ ] **Step 2: Create `ITokenGeneratorJsInterop.cs`, `TokenGeneratorJsInterop.cs`, and register in `Program.cs`**

Lazily import `./js/tokenGeneratorInterop.js` via `Lazy<Task<IJSObjectReference>>`. In `DisposeAsync`, only invoke `dispose` and dispose module if `IsValueCreated`, catching `JSDisconnectedException` and `TaskCanceledException`.

- [ ] **Step 3: Build Release (`-warnaserror`)**

Run: `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`
Expected: `0 Warning(s)`, `0 Error(s)`.

- [ ] **Step 4: Commit**

```powershell
git add src/Dashboard.Client/Services/ITokenGeneratorJsInterop.cs src/Dashboard.Client/Services/TokenGeneratorJsInterop.cs src/Dashboard.Client/Program.cs tests/Dashboard.Tests/Client/TokenGeneratorJsInteropTests.cs
git commit -m "feat(client): add ITokenGeneratorJsInterop service and JSInterop tests"
```

---

### Task 5: Build `TokenGenerator.razor` Workspace UI & Scoped Styling

**Files:**
- Modify: `src/Dashboard.Client/Pages/TokenGenerator.razor`
- Create: `src/Dashboard.Client/Pages/TokenGenerator.razor.css`

**Interfaces:**
- Consumes: `DashboardApiClient`, `ITokenGeneratorJsInterop`, `TokenPresetDto`, `TokenFaceReliefDto`, `SplitBodyOptionsDto`, `TokenPresetValidator`, `TokenMeshStats`.
- Produces: Full interactive `/tools/token-generator` Blazor page (`@implements IAsyncDisposable`).

- [ ] **Step 1: Implement `src/Dashboard.Client/Pages/TokenGenerator.razor`**

Include:
- **Preset toolbar:** Preset selector dropdown (populated from `ApiClient.GetTokenPresetsAsync()` in `OnInitializedAsync`), Preset Name input, `Save Preset`, `New`, `Delete` buttons, and inline status/error banner (catches `HttpRequestException` / HTTP errors cleanly).
- **Left parametric control panel (4 tabs):**
  1. `Dimensions & Colors`: Diameter (`20..100`), Total Thickness (`2.4..12`), Rim Width (`1..8`), Rim Relief (`0.2..2.5`), Base Color (`<input type="color">`), Accent Color (`<input type="color">`).
  2. `Front Face`: Top Rim Text, Bottom Rim Text, Text Size, Text Depth (`-2.0..2.5`), `Match Rim Height` button, Artwork Built-in selector (`None`, `Star`, `Shield`, `Gear`) + `<InputFile accept=".svg,.png,.jpg,.jpeg,.webp">` upload + Clear button, Artwork Scale (`0.2..0.95`), Artwork Depth (clamped `>= 0` with hint when `UseHeightmap == true`), Raster Style (`Crisp Silhouette` vs `Grayscale Heightmap`), Invert checkbox.
  3. `Back Face`: Same independent controls + `Copy Front to Back` button + `Match Rim Height` button.
  4. `Split & Pins`: `Split-Body Print Mode (Flat Z=0 Halves)` checkbox, Pin Count (`0..4`), Pin Diameter (`2.0..6.0`), Pin Height (`0.6..4.0`), Clearance Tolerance (`0.05..0.5`), Build-Plate Spacing (`2..20`), and live `TokenPresetValidator.Evaluate` safety readout/warning banner.
- **Upload Guard:** On `<InputFile>` change, reject SVGs `> 256 KB` and rasters `> 2 MB` with an inline error banner before reading; for rasters, call `JsInterop.NormalizeRasterDataUriAsync(rawDataUri, TokenPresetValidator.MaxRasterDimensionPx)` before storing in `AssetDataUri`.
- **Right Viewport Panel:**
  - Toolbar: View Mode toggle (`Build Plate` | `Assembled Coin`), Camera quick-views (`Front`, `Back`, `Iso`), stats badge (`triangles`, `ms`, `half thickness`).
  - Canvas host `<div class="token-viewport-canvas" @ref="_viewportHost"></div>`.
  - Export bar: when `SplitBody.Enabled`: `Download Build Plate (.stl)`, `Front Half (.stl)`, `Back Half (.stl)`, `Alignment Pegs (.stl)` (disabled when `!safety.HasUsablePins || PinCount == 0`); when `!SplitBody.Enabled`: `Download Combined Token (.stl)`.
- **Debounced live updates & clean disposal:** Debounce (~200 ms) `UpdateTokenAsync` via `CancellationTokenSource` so rapid input cancels prior pending updates; initialize JS viewport in `OnAfterRenderAsync(firstRender: true)`; dispose CTS and JS interop in `DisposeAsync()`.

- [ ] **Step 2: Create `src/Dashboard.Client/Pages/TokenGenerator.razor.css`**

Responsive two-column workspace matching MiniAppHub's dark slate palette (`#0f172a` / `#1e293b` / `#334155` / `#38bdf8`), compact form inputs, active tab styling, viewport overlay/toolbar, and mobile single-column stack.

- [ ] **Step 3: Build Release (`-warnaserror`)**

Run: `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`
Expected: `0 Warning(s)`, `0 Error(s)`.

- [ ] **Step 4: Commit**

```powershell
git add src/Dashboard.Client/Pages/TokenGenerator.razor src/Dashboard.Client/Pages/TokenGenerator.razor.css
git commit -m "feat(client): build interactive 3D Token Generator workspace UI"
```

---

### Task 6: Add bUnit Tests for `TokenGenerator.razor` & Run Full Pre-Push Verification

**Files:**
- Create: `tests/Dashboard.Tests/Client/Pages/TokenGeneratorTests.cs`

**Interfaces:**
- Consumes: `BunitContext`, `StubHttpMessageHandler`, `DashboardApiClient`, `ITokenGeneratorJsInterop`, `TokenGenerator`.
- Produces: Comprehensive bUnit component tests for `TokenGenerator.razor`.

- [ ] **Step 1: Write `tests/Dashboard.Tests/Client/Pages/TokenGeneratorTests.cs`**

Create a lightweight `FakeTokenGeneratorJsInterop : ITokenGeneratorJsInterop` recording calls (`InitializeCalls`, `UpdateCalls`, `CameraViews`, `ExportCalls`, `NormalizedImages`) and cover:
- `InitialRender_LoadsPresetsFromApiAndInitializesViewport`: verifies preset dropdown populates and `InitializeAsync` is called with `"plate"`.
- `InitialRender_FallsBackToDefaultPreset_WhenApiOffline`: throws `HttpRequestException`, verifies default preset renders and viewport still initializes.
- `IndependentFrontAndBackText_AndCopyFrontToBack_UpdatesBackFaceOnlyWhenRequested`: switches to Front tab, edits top/bottom text, switches to Back tab, confirms Back text stayed independent, clicks `Copy Front to Back`, confirms Back text now matches Front.
- `MatchRimHeightButton_SyncsTextAndArtworkDepthToRimRelief`: changes Rim Relief to `1.2`, switches to Front tab, clicks `Match Rim Height`, verifies `TextDepthMm` and `DepthMm` sync to `1.2`.
- `SocketSafetyWarning_DisplaysWhenEngravingCollidesWithPins`: sets thin thickness + negative engraving depth and verifies `.token-safety-warning` renders with safety text.
- `SplitBodyToggle_SwitchesExportBarBetweenPlateAndCombinedToken`: unchecks Split-Body toggle, verifies `Download Combined Token (.stl)` renders and clicking it invokes `ExportStlAsync("combined", ...)`.
- `ViewModeAndCameraButtons_InvokeJsInterop`: switches to `Assembled Coin` and clicks `Front` / `Back` / `Iso`, verifying `UpdateTokenAsync(..., "assembled")` and `SetCameraViewAsync(...)`.
- `SavePreset_ShowsInlineError_WhenApiReturns401`: returns `401 Unauthorized` on POST, clicks `Save Preset`, verifies inline `.token-status-banner.error` renders without throwing.

- [ ] **Step 2: Run full pre-push gated verification**

Run:
```powershell
dotnet restore MiniAppHub.slnx
dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror
dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build --output "$env:TEMP\polyapp-release-check"
```
(Plus `dotnet test` locally if Windows WDAC allows loading DLLs, and via GitHub Actions `ubuntu-latest` on PR push.)
Expected: `0 Warning(s)`, `0 Error(s)`, Blazor WASM publish succeeds cleanly.

- [ ] **Step 3: Commit**

```powershell
git add tests/Dashboard.Tests/Client/Pages/TokenGeneratorTests.cs docs/superpowers
git commit -m "test(client): add bUnit component tests for TokenGenerator workspace"
```
