# Local AI discovery collections

## Collection hierarchy and compact cards

Collection grids display only portrait artwork, title, and platform. Open a game
from a collection to expand “Why this game?” on its detail page. The source quote,
review explanation, model and estimate are preserved there, including the child
collection used when browsing a broader parent. Optional generated overview
articles are collapsed separately.

The local LLM proposes broad parents from active child definitions, without preset
category names. A separate request reviews each proposed child→parent implication.
Additional restrictions on a child are allowed; a parent cannot add requirements
not established by the child. Only supported relations with an estimate of at
least 0.9 are stored in CollectionParents. New parents require at least two
accepted child links. Unknown IDs, cycles, and a third hierarchy level are rejected.

Parent games/counts roll up distinct, already-reviewed child memberships. No new
game classifications are invented by grouping, and overlapping child memberships
are not counted twice. Source invalidation and supported-platform filters apply
to the rollup. Featured Discover shelves require at least three distinct supported
games and show roots, not every niche leaf. Browse all AI collections also shows
growing parents; small standalone/child themes remain under a disclosure and in
their parent page. Nothing is deleted merely for having one member.

The first accepted live hierarchy contains four reviewed links, under model-named
Racing Games and Vehicular Combat Games. These are run results, not code presets.
The background worker organizes existing groups on startup, every thirty processed
descriptions, and before completion. Deferred grouping candidates can be retried
later. The generation prompt now favors reusable definitions rather than copying
one title, edition, year or unique item into a category definition.

Current worker output: native/build/catalog-enrichment-hierarchy. The diagnostic
hierarchy mode retains bounded local response traces to troubleshoot the small
model's decisions; normal artwork and collection modes do not enable that trace.

## Semantic review and gameplay sources

Collection generation now has a second local-model pass. After literal quote
verification, the reviewer checks each quote, surrounding prose, game identity,
and collection definition. Only `supported` memberships with a reviewer estimate
of at least 0.8 and a nonempty explanation enter GeneratedCollectionMembers.
Unsupported, uncertain, low-confidence, and unreviewed memberships remain in
CollectionReviewAudit and stay out of Discover. Estimates are subjective model
outputs, not calibrated probabilities; the reviewer can still make mistakes.

The proposer and reviewer are separate requests to the selected local text model.
They are not independent human checks or necessarily different model families.
The first rollout preserves legacy memberships as pending audit records, hides
them from public shelves, and revisits their games under a versioned processing
key. A pre-rollout database backup is retained in native/build/local-artwork.

Normalization uses the installed local nomic-embed-text model to retrieve the
eight closest existing collection definitions by cosine similarity. A reviewer
must also confirm equivalent meaning and scope with an estimate of at least 0.9
before an existing collection ID is reused. Similarity alone never merges
collections. Existing definitions are preserved. This reduces synonyms but does
not guarantee that all overlapping collections disappear.

Gameplay sections can be selectively imported from the user's ZIM by
tools/zim-games/import_gameplay.py, using an explicit supported-game target file
exported by CatalogEnrichment. The archive is read in place, not unpacked or
downloaded. WikipediaGameplay retains source URL/archive identity and resumable
per-article import progress. Missing sections remain missing. No synthetic prose
is substituted. The initial supported-catalog import found 1,984 gameplay sections
across 2,810 entries, with no extraction errors.

Model input includes bounded introductory/gameplay excerpts, not entire articles
or the entire archive. Source edits invalidate affected public memberships and
processing checkpoints. Reviews retain exact quotes, source hashes, model names,
verdicts, estimates, and explanations. Both passes constrain returned IDs to the
actual supplied games. No collection-name or game-membership presets are used.

The updated background worker is published under
native/build/catalog-enrichment-reviewed. start.ps1 resumes that worker; artwork
remains at ten-second request spacing and is unaffected by semantic classification.

Validation includes database publication/retention tests, review completeness,
unknown-ID/merge rejection, confidence thresholds, equivalent-definition reuse,
and gameplay extraction. A live qwen3:4b review rejected the racing/music example
and kept it out of public collections.

Discover shelves now read generated collections from SQLite. No preset collection
names, countries, award lists, tone categories, skill mappings, or selected game
titles are supplied to the collection model. The separate all-series browser
continues to use imported Wikipedia series fields.

On Windows, open Options → Tags & global discovery, select an installed local
Ollama text model, and choose Start / resume AI collections. Pause stops the
current request. Closing Options also cancels generation. Completed batches are
saved; resuming skips processed descriptions for that model. Generation uses
already-imported Wikipedia text and makes no public API requests.

Each bounded batch supplies game IDs, titles and description excerpts plus a
bounded list of previously generated collection definitions. The local model
chooses names, definitions, and members. There are no example collection names in
its prompt. A member requires an exact source quotation. Unknown IDs, invented
quotes, oversized responses, and stale source batches are rejected before any
batch changes are saved. The UI labels membership as an AI suggestion: exact
quotes validate provenance, not semantic correctness.

GeneratedCollections stores names/definitions and model/time provenance.
GeneratedCollectionMembers stores game IDs, quotations, model names and source
hashes. CollectionProcessing stores resumable per-game progress. SQLite triggers
invalidate affected memberships and progress if the source description changes or
is deleted. Valid empty suggestions mark a description processed without inventing
a fallback collection. Collection names merge case-insensitively; differently
worded names may still form overlapping collections.

Discover shows the largest saved collections first, with View all and an all
collections browser. Member pages show supporting quotations and source URLs.
Discover, series browsing, and collection membership/counts currently show only
games with at least one platform recognized by RetroLink's emulator routing.
Filtering happens before catalog pagination. The complete catalog and generated
memberships remain stored. Platform support is not a per-game compatibility rating
and does not imply that a ROM or required BIOS has been installed.
Optional collection articles use the existing locally generated, cited overview
flow. Collection generation is configured on Windows; the new tables are local
and are not added to the paired-device sync protocol by this change.

Validation: database tests cover persistence, resume, model changes, source
invalidation, invalid evidence/IDs, stale batches, empty results and merging across
batches. The LocalCollectionsSmoke harness reads three real Wikipedia records
without modifying the source or the user's app database, calls an installed local
model, validates/saves its output to an in-memory database, and checks resume.
