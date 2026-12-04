# Series browsing

All Series uses compact controller-focusable artwork tiles rather than full-width
buttons. Tiles include the series name, supported catalog entry count and platform
badges. A representative game with cached artwork is preferred; source artwork
continues through the existing cache and rate-limited Wikipedia downloader.

Series details use a representative game's artwork in a header with the series
name and an explicit artwork-from caption. Wikipedia image credits remain
accessible. Counts show supported entries and all-platform catalog entries, with a
coverage note: Wikipedia infobox membership and current emulator filters do not
establish franchise completeness.

Sorting offers earliest recorded release year (default), newest year and title.
Unknown years sort last in both date directions, with title as a stable tie-break.
Each card shows its recorded year. Earliest regional/platform release is used;
this is not an exact port-specific release-date timeline.

When an article matches a supported entry in the user's library through its cached
Wikipedia identity and matching platform, selecting it opens that library entry's
existing game-details page. Local copies are labeled Installed; paired copies are
labeled accordingly. Opening details does not automatically launch or download a
game. Other entries retain their metadata-only discovery detail page.

Optional local AI overview input now includes release years, up to twelve source
descriptions and available gameplay excerpts. Its instructions require citations,
explicit evidence for mainline/sequel/remake/spin-off relationships, and source
support for beginner recommendations. Unknown relationships/accessibility must
remain unknown; no mainline/spin-off tree is invented from names or dates. Articles
remain labeled AI-generated and behind the existing spoiler warning. The new
article cache version avoids silently reusing the previous prompt's output.

Tests cover supported series coverage, merged case variants, platform badges,
earliest-year ordering, unknown-year placement and stable tie-breaking.

## Wikipedia relationship guide

Series cards are grouped into Main games, Spin-offs, Remakes and editions, and
Unclassified relationship. On Windows, Check Wikipedia relationships uses the
configured installed local text model to extract exact supporting quotes from
the imported description/gameplay text. Explicit first-paragraph declarations
can supply relationship candidates; a separate model review must still approve
them. Relationship and beginner-feature reviews are independent. Literal quote
checks and conservative relationship/feature checks run before storage.

SeriesGameGuides stores each game/series result, source hash, model and evidence.
Unchanged results resume without another model call; changed sources invalidate
old results. Missing or ambiguous evidence stays unclassified. There are no
manually maintained game-to-role lists. Catalog filtering and release sorting
continue within groups.

Where to start uses reviewed tutorial, accessibility or adjustable-difficulty
evidence. Without it, a clearly labeled release-order option uses recorded years,
preferring documented main entries. Neither option claims to rank difficulty or
story order. Default text is a fixed, spoiler-safe explanation; exact Wikipedia
quotes are available only in the collapsed Wikipedia evidence · spoilers panel.

The CatalogEnrichment series-guide mode provides the same resumable analysis for
an explicitly named catalog series. Tests cover exact evidence, unsupported
sequel/negative tutorial claims, independent reviews, scoped literal extraction,
starting-point fallback and stale-source invalidation.

The `series-guides` background mode checks every supported catalog series,
resumes per-game reviewed results after interruption, and revisits the catalog
every 30 minutes for new or changed sources. Failures are logged and deferred
for 12 hours; an unavailable local model is retried after one minute. In addition
to relationship/evidence rows, `seriesStartingPoint-<normalized series>` metadata
stores the chosen game, reviewed-feature/release-order/unknown basis and timestamp.
The page recomputes from current evidence to avoid displaying a stale suggestion.
`start.ps1` starts the hidden worker alongside artwork and collections; `stop.ps1`
pauses all three. These scripts do not register a Windows startup task.
