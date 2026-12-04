# Wikipedia article artwork

Artwork & descriptions has a “Use Wikipedia article artwork when available”
setting, enabled by default. Visible library/discovery covers request an image
from the exact Wikipedia article already matched to the game. No image search or
title-only guess is used. Unmatched games keep their current artwork.

Resolution order is user-imported artwork, cached Wikipedia artwork, locally
generated artwork, then the existing placeholder. The setting can be switched off
to use the earlier artwork behavior. Generated wide banners are retained; article
images are fitted without stretching when used as the detail-header fallback.

The client uses MediaWiki PageImages to select the article's lead image, then
ImageInfo for a 400px thumbnail, file-page URL, artist, and image-specific usage
terms. The image can be a cover, screenshot, or another representative article
image; it is not guaranteed to be box art. Image terms are separate from Wikipedia
text licensing. Details pages show attribution and link to the file's source and
license page. HTML metadata is converted to plain text.

Only HTTPS Wikimedia upload URLs are downloaded. Requests do not follow arbitrary
redirects, responses are bounded, and cached thumbnails must have matching PNG or
JPEG signatures/content types. An unavailable/unsupported image leaves the prior
artwork in place. Successful files are saved atomically under covers/wikipedia;
source metadata and lookup dates are stored in the local WikipediaArtwork table.
Missing-image results are cached for seven days. User-added and generated files
are never overwritten.

All three artwork requests (article lookup, file metadata, thumbnail) use a separate
persisted ten-second gate. Description/catalog enrichment retains its one-minute
gate. Server-requested pauses are shared and take priority. Artwork loads gradually;
a new image normally needs at least two request intervals plus network time. The
whole catalog is not downloaded at startup by the app; the separately started
background job can preload supported games. Leaving a cover view cancels its
pending request. Cached images remain usable offline.

References:
- https://www.mediawiki.org/wiki/Extension:PageImages#API
- https://www.mediawiki.org/wiki/API:Imageinfo

Tests cover lead-image lookup, attribution persistence, missing images, unexpected
image hosts, invalid image payloads, and request-gate usage. The
native/tests/WikipediaArtworkSmoke harness verifies a live article and thumbnail
without modifying the installed app database.

Picture downloads now have a persisted minimum 30-second interval shared by the app and background worker. Image-lookup requests retain their 10-second interval; server-requested backoff overrides both. The current worker output is native/build/catalog-enrichment-pictures30.
