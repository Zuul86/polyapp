# Mobile Artwork Upload (Browse Files + Media Picker) Design

## Intent & Why
On phones and tablets, `<InputFile accept=".svg,.png,.jpg,.jpeg,.webp" />` in the 3D Token Generator routes Android Chrome directly to the system Photo Picker (Google Photos library), hiding local folders such as **Downloads** and making `.svg` files hard or impossible to pick. Users need direct access to both their **Downloads / Files** app and the **Media Picker** (photo library).

## Goals
- Provide two clear upload buttons on both Front and Back Face tabs: **Browse Files** (no `accept` attribute so mobile opens the system Files/Downloads picker) and **Media Picker** (`accept=".svg,.png,.jpg,.jpeg,.webp"` so mobile keeps direct Google Photos library access).
- Preserve existing client-side file type and size validation (`<= 256 KB` SVG, `<= 2 MB` raster) without overwriting existing artwork on invalid uploads.
- Resolve canonical MIME types from file extensions when mobile Files pickers omit `ContentType` or send `application/octet-stream`, and normalize `"image/jpg"` to `"image/jpeg"`.
- Maintain accessible keyboard focus rings, `<fieldset>`/`<legend>` grouping, `visually-hidden` inputs, and 48 px coarse-pointer tap targets.

## Non-Goals
- Replacing the browser's file picker with a custom directory browser.
- Adding backend storage or server-side upload endpoints (artwork stays client-normalized into `AssetDataUri`).
- Changing supported file formats or size limits.

## Anti-Goals
- Losing direct Photo Picker access on mobile by removing `accept` on a single input.
- Relying on `showOpenFilePicker()` (unsupported on mobile browsers).
- Allowing unsupported files selected via **Browse Files** to overwrite the active emblem or crash the viewport.

## Constraints
- `.NET 10.0`, `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`.
- `src/Dashboard.Shared` remains pure BCL with no Blazor or Azure Functions package dependencies.
- Must pass `dotnet build MiniAppHub.slnx --configuration Release --no-restore -warnaserror`, all unit/component tests, Blazor WASM publish, and Edge auth tests.

## Approaches
1. **Two explicit pickers (`Browse Files` without `accept` + `Media Picker` with `accept=".svg,.png,.jpg,.jpeg,.webp"`) — Chosen.** Directly gives mobile/tablet users both Android's Files/Downloads picker and the Photo Picker while preserving desktop ergonomics and post-selection validation.
2. **Remove `accept` on a single input — Rejected.** Opens Files/Downloads on Android, but drops direct Google Photos media picker access.
3. **Use `showOpenFilePicker()` — Rejected.** Not supported on mobile browsers.

## Design Summary
- **`TokenArtworkUploadValidator` (`Dashboard.Shared`):** Centralizes `MediaPickerAccept` and `ValidateMetadata(fileName, contentType, fileSizeBytes)` returning `TokenArtworkValidationResult(IsValid, Kind, CanonicalMimeType, MaxAllowedBytes, ErrorMessage)`. Handles empty and `application/octet-stream` MIME types by falling back to extension mapping, normalizes `image/jpg` to `image/jpeg`, accepts extensionless MediaStore images when the MIME header is valid, rejects unsupported/empty/oversized files, and keeps exact size limit messages.
- **`TokenGenerator.razor` & `TokenGenerator.razor.css`:** Replaces the single `<InputFile>` with a `<fieldset class="control-group upload-fieldset">` containing `<legend class="upload-group-label">` and two `<label>` triggers wired to Bootstrap `visually-hidden` `<InputFile>` controls keyed with `@key` (`_uploadInputResetKey`) and distinct face IDs (`artwork-files-input-{front|back}`, `artwork-media-input-{front|back}`). Increments `_uploadInputResetKey` on Clear and in `OnArtworkFileSelectedAsync`'s `finally` block so re-selecting the same file always fires `OnChange`. Narrows `.control-group label` to `.control-group > label`, resets Bootstrap `<legend>` floats/sizing, highlights `.upload-picker-control:focus-within .upload-picker-btn`, and enforces `48px` min-height on `@media (pointer: coarse)`.
