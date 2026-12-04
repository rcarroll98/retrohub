# Slow global catalog and local tags

Windows Options → Tags & global discovery provides an opt-in metadata queue,
global discovery switch, installed Ollama model picker, start/resume and pause.
The queue defaults off. No models are downloaded. Only installed local text
models are accepted; cloud aliases and embedding models are excluded. Discover,
beside Peers in the top navigation, can display data with the worker paused.

Public Wikipedia, Wikidata and Wikimedia article-view requests share a persisted
minimum interval of one minute, including on-demand description lookup. Cached
descriptions need no request. Rate-limit backoff is honored. The worker resumes
saved jobs and the discovery cursor after restart, including Windows background
startup. New work pauses during gameplay; an already running local request may
finish. Model requests are local and do not count toward the public API interval.

Global discovery imports pages of 25 Wikidata video-game entities that link to
English Wikipedia, with available platform and part-of-series claims. It grows
gradually, fetching another discovery page about once per hour while enrichment
continues. It is an incomplete, source-dependent discovery catalog, not a claim
to cover every game ever released. Discovery entries are held separately from
the playable library: no ROMs are downloaded or supplied, and discovery details
have no Play/Download action. The metadata catalog is currently local to each
installation and is not part of peer save synchronization.

Wikipedia descriptions feed a selected local Ollama model. Structured output is
restricted to supported genre/theme/mode tags, and each retained tag needs a
quote found in the source text. Suggestions are labeled AI-generated and can
still be wrong. Hardware-platform wording alone is not evidence for Platformer.
Series claims prefer Wikidata when available; model-extracted series require
an explicit series/franchise quote, otherwise the series remains unknown.
Descriptions, tags, evidence, model, series provenance and queue state are in
SQLite. Wikipedia text retains its source/CC BY-SA credit; Wikidata claims are
linked as CC0 data.

Popularity is specifically Wikipedia article views during a named completed
month, using all-access/user counts. It is not a model prediction, sales, a
review rating, or Steam popularity. Missing data is unknown, distinct from a
reported zero. Sorting prioritizes counts for the most recent completed month;
each card displays its stored period. Old periods are requeued as the month
changes. With the slow request budget, a large catalog can take many days to
populate and refresh.

Library keeps its original continue-playing card and console shelves. Discover
provides tag, scope, title/series search and interest sorting. Scopes are all catalog games, the paired library,
this device and global discovery. Results use SQLite filtering and pagination
instead of rendering the full discovery database. Discovery details show source
links, series provenance, tag evidence and monthly interest data. Controller
triggers cycle Library → Consoles → Peers → Discover in either direction.

Verification includes persistent rate limits/cancellation, discovery isolation,
pagination and filtering, source-evidence validation, local-model restrictions,
queue resumption, and unknown-versus-zero interest. An isolated live smoke test
fetched Luigi's Mansion from Wikipedia, ran installed qwen3:4b locally, retrieved
the October 2026 article-view count and imported 25 global entries while honoring
the one-minute interval. Its temporary database was removed; user data and
preferences were not changed. Model suggestions are heuristics, not verified
genre labels. Windows UI visual verification remains separate from build and
backend tests.

References:
- https://docs.ollama.com/api/generate
- https://www.wikidata.org/wiki/Wikidata:WikiProject_Video_games/Properties
- https://doc.wikimedia.org/generated-data-platform/aqs/analytics-api/documentation/getting-started.html
# Offline Wikipedia snapshot

For a local Wikipedia ZIM, use the resumable extractor and catalog converter in [tools/zim-games/README.md](tools/zim-games/README.md). This avoids public API calls during extraction. The Windows build includes the generated catalog and imports it once into discovery metadata. You can also import a catalog file in Options → Tags & global discovery. Source genre/player tags work immediately without an LLM and have separate labels from AI suggestions. Imports preserve live game installations, saves, BIOS, and pairings. This catalog covers extracted game articles in that snapshot, not every game ever released.

