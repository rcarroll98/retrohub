# Local AI-designed silhouette covers

## Library shelves and detail artwork

Library uses portrait poster shelves and a wider featured recent-game tile. Detail
pages have a wide artwork header, title, Play button, and actual save-sync,
last-played and playtime values beneath it. Discover stays beside Peers and uses
the same portrait-card treatment. There are no fabricated achievements or social
metrics. Save import/removal remain available in a card's More menu.

New generation produces a 512x768 portrait cover and a separate 1536x512 banner
from the same AI-selected subject, geometry and console palette. The SVG renderer
recomposes that plan for each canvas while preserving object proportions. The
optional image backend receives the corresponding portrait/wide dimensions.
Generated covers live in `covers/generated`; wide artwork lives in
`banners/generated`. Imported art in the corresponding parent folder has priority.
Existing cover art can still be displayed while a separate banner is missing.
Regenerate generated covers to refresh an existing generated pair. Both prior
cover and banner PNGs are backed up before replacing generated artwork.

The portrait/wide format tests verify PNG dimensions, SVG viewboxes and image
workflow dimensions. The same cached real-model geometry was also rendered in
both formats successfully. These are artwork/API tests, not a visual comparison
of the installed app with the supplied reference screenshots.

Options -> Artwork & descriptions offers two local rendering modes:

- **AI-designed SVG silhouette**: a selected Ollama text model chooses an iconic gameplay prop/action from the cached game description and generates its polygon geometry. The generic renderer applies the console foreground/background palette and writes a PNG plus SVG.
- **Local image model**: the same AI-chosen subject is passed to the shared ComfyUI silhouette prompt.

There are no game-name branches, keyword-to-prop dictionaries, predefined object polygons, or built-in subject examples in the production design path. Shared style instructions, canvas size, framing, and console palettes remain fixed to keep the collection consistent. Each generated plan stores the chosen subject, supporting article quote, geometry, and model name beside the cover as `.plan.json`.

Use **Check local text models** to choose an installed designer. This uses the local Ollama address from metadata settings (normally http://127.0.0.1:11434). No models are downloaded automatically. The app validates the model output: supporting evidence, finite bounded coordinates, polygon count/complexity, nonempty geometry, and a visible final silhouette. Invalid output is reported; it never falls back to a preset game design. Small local models can produce rough or invalid shapes. Subject recognition and visual quality remain model-dependent.

The renderer fills model-generated contours, with essential cutouts in the background color. Each shape can request gentle smoothing or crisp corners; smooth SVG contours use quadratic curves and the PNG rasterizer follows the same curves. The designer may use up to 10 shapes and 32 contour points per shape for slightly more recognizable detail. Older plans default to gently smoothed contours. It adds no shading, strokes, texture, typography, or decorative marks. Vector covers use exactly two colors and a 512x320 canvas, normalized to the same centered icon footprint. SVG export is reconstructed from numeric geometry, not executed as arbitrary model-generated markup. This mode needs Ollama, but not ComfyUI.

Existing covers are kept during **Generate missing artwork**. **Regenerate generated covers** refreshes only covers inside the app's generated folder, after successfully generating a replacement, and backs up the previous PNG under `generated/previous`. Official/imported covers always have priority. Closing Options cancels the active generation request. Rendering and local generation are independent of the public metadata rate limit.

Descriptions first come from the local Wikipedia catalog or an existing cached description. A missing description may use the one-request-per-minute public metadata queue. Only the local model sees the description during silhouette design. Artwork and its plans are currently local to this installation, separate from save synchronization.

The optional ComfyUI runtime is under `%LOCALAPPDATA%/RetroHub/LocalArtwork/ComfyUI_windows_portable`. Its launcher binds only 127.0.0.1:8188, disables custom/partner nodes, and uses offline mode. SD 1.5 and the portable runtime were downloaded and verified against published SHA-256 digests in an earlier test. It is an optional image backend, not a requirement for AI-generated SVG geometry.

Verification covers local-only endpoints and model filtering, model capability handling, source-evidence validation, invalid/empty geometry rejection, deterministic generic rendering of supplied geometry, SVG safety, PNG dimensions, and metadata import. A live local-model test independently selected the Poltergust 3000 from the Wikipedia description; small-model geometry was rough and some attempts were rejected. Windows visual automation previously hit a window-binding issue; do not treat data/API checks as visual UI verification.
