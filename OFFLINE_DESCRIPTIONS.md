# Offline-first Wikipedia descriptions

Game descriptions are resolved from the downloaded/imported Wikipedia catalog in
RetroLink's local SQLite database. No API key, local LLM, online request or rate-limit
wait is needed for a local match. This uses the extracted catalog, not a live scan
of the entire ZIM on every game click. Imported gameplay sections remain separate
inputs to collection classification.

Lookup normalizes punctuation, accents, filename/region tags, ampersands and title
prefix variants while retaining sequel numbers. It requires an exact platform
token match. Normalized catalog titles are indexed persistently. If no exact title
matches, an alternate name needs explicit alias wording in the article's opening
sentence, such as “known as” or “released as”; a reference to another game is not an
alias. Short generic aliases and ambiguous same-platform matches are refused.
Explicit parenthesized years help distinguish same-title releases.

Unrelated cached source titles are invalidated rather than displayed permanently.
Matching library descriptions are cached under the library game's own ID with the
Wikipedia article name and source URL. ROMs, saves and paired-device records are
not changed. The first lookup builds the local title index; subsequent lookups
reuse it. Name/body updates invalidate affected index rows.

Artwork & descriptions now has an opt-in “Allow online Wikipedia fallback when a
downloaded description is missing” setting (onlineDescriptionFallback, off by
default). Missing local descriptions no longer automatically enter an online
lookup queue. The independently opted-in metadata enrichment queue retains its
own behavior and rate limit.

The descriptions mode of CatalogEnrichment prewarms the existing library using
only the local database. The checked library currently has 42 matches out of 54
games; twelve remain unmatched rather than being guessed. This includes the
source-confirmed alternate subtitle in Conflict: Desert Storm II – Back to Baghdad.
No per-game mapping was added to the implementation.

Regression tests include zero-HTTP matching, source-confirmed alternate titles,
incidental mentions, incorrect cached articles, punctuation/accents, region and
filename tags, wrong platforms, ambiguous titles, and distinct sequel numbers.
