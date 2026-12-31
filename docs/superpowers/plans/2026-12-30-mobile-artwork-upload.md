# Mobile Artwork Upload (Browse Files + Media Picker) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Enable mobile and tablet users to upload 3D Token Generator artwork from their Downloads/Files app as well as the Media Picker while keeping strict validation and accessible ergonomics.

**Architecture:** Extract metadata and MIME fallback validation into `TokenArtworkUploadValidator` in `Dashboard.Shared`, then update `TokenGenerator.razor` and `TokenGenerator.razor.css` to expose two accessible button-styled `<label>` triggers backed by `visually-hidden` `<InputFile>` controls (one without `accept` for Files/Downloads, one with `accept=".svg,.png,.jpg,.jpeg,.webp"` for Media Picker).

**Tech Stack:** .NET 10.0, Blazor WebAssembly, Bootstrap 5 utilities, xUnit, bUnit 2.15.2.

**Spec:** `docs/superpowers/specs/2026-12-30-mobile-artwork-upload-design.md`

## Global Constraints
- Target framework: `net10.0`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`.
- `src/Dashboard.Shared` stays free of Blazor or Azure Functions packages.
- Do not modify `.github/workflows/ci-build.yml` or weaken `-warnaserror`.
- Verify `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`, `dotnet test`, `dotnet publish` (to `/tmp/polyapp-release-check`), and `node --test tests/edge/google-auth-core.test.ts`.

## Review Focus
1. Android Files/Downloads picker omits `ContentType` or sends `application/octet-stream` for `.svg`/`.jpg`/`.png`/`.webp` -> pinned in `TokenArtworkUploadValidatorTests` and `TokenGeneratorUploadTests`.
2. Extensionless MediaStore image filenames with `image/jpeg` or non-standard `image/jpg` -> pinned in `TokenArtworkUploadValidatorTests`.
3. Unsupported file chosen through unconstrained **Browse Files** input (e.g., `.pdf`) -> must show error banner without overwriting existing artwork or calling JS raster normalization; pinned in `TokenGeneratorUploadTests`.
4. Clearing artwork and re-uploading the same filename -> `@key` rotation must allow `OnChange` to fire cleanly; pinned in `TokenGeneratorUploadTests`.
5. Switching between Front Face and Back Face tabs -> distinct input IDs and no leaked `.upload-caption`; pinned in `TokenGeneratorUploadTests`.

---

### Task 1: `TokenArtworkUploadValidator` in `Dashboard.Shared`
- [ ] Write failing unit tests in `tests/Dashboard.Tests/Shared/TokenArtworkUploadValidatorTests.cs`.
- [ ] Confirm tests fail before implementation.
- [ ] Implement `src/Dashboard.Shared/Models/TokenArtworkUploadValidator.cs`.
- [ ] Re-run `TokenArtworkUploadValidatorTests` and confirm green.
- [ ] Commit validator and tests.

### Task 2: Dual-Picker Upload UI in `TokenGenerator.razor` & `TokenGenerator.razor.css`
- [ ] Write failing bUnit component tests in `tests/Dashboard.Tests/Client/TokenGeneratorUploadTests.cs`.
- [ ] Confirm tests fail before implementation.
- [ ] Update `src/Dashboard.Client/Pages/TokenGenerator.razor` and `src/Dashboard.Client/Pages/TokenGenerator.razor.css`.
- [ ] Re-run `TokenGeneratorUploadTests` and confirm green.
- [ ] Commit UI changes and tests.

### Task 3: Full Gated CI Verification
- [ ] Run `dotnet restore MiniAppHub.slnx`
- [ ] Run `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`
- [ ] Run `dotnet test MiniAppHub.slnx --configuration Release --no-build --verbosity normal`
- [ ] Run `dotnet publish src/Dashboard.Client/Dashboard.Client.csproj --configuration Release --no-build --output /tmp/polyapp-release-check` and clean up temp dir
- [ ] Run `node --test tests/edge/google-auth-core.test.ts`
