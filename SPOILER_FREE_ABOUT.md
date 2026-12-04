# Spoiler-free About

Library and discovery details use reviewed local-AI About text when available.
The shared requirements are `GameAboutPolicy.Requirements` in
`dotnet/RetroHub.Sync/GameAbout.cs`: genre/perspective, player actions, distinctive
mechanics and player modes, always in that order. Each optional topic gets at most
one short sentence. Missing source facts are omitted, without filler or guesses.
No plot progression, twists, deaths, endings, unlocks, difficulty or quality claims.

Generation uses the downloaded Wikipedia description and gameplay section. Every
sentence requires an exact supporting quote and a separate model review of support,
spoilers and writing requirements. A real quote alone does not prove a claim.
Model review is fallible; this is not a guarantee of perfect spoiler filtering.

`GameAbout` stores accepted sentences, evidence, model, prompt/source hash and time
separately from the unmodified source. Empty reviewed results are cached too. Changed
source text or prompt versions invalidate old results. Without accepted current text,
About shows structured genre/player tags, platform and year; it never truncates raw
narrative as a fallback. Generated descriptions participate in paired catalog sync.

The resumable `CatalogEnrichment about` worker prioritizes owned games, then supported
discovery entries, and rechecks changed sources every 30 minutes. Existing start/stop
scripts control it alongside the other jobs. Artwork retains its 30-second interval.

The complete cached Wikipedia description is preserved unchanged in the database
and remains available to local collection processing. Users can explicitly open
“Full Wikipedia text · spoilers” to read it. Library detail pages recreate this
section collapsed on appearance and hide the previous content before asynchronous
lookup begins, preventing an expanded plot view from flashing on return.

Collection evidence and AI-tag source quotes on discovery details are collapsed
and labeled as possible spoilers. Optional collection overview articles also have
a spoiler warning. This does not claim to sanitize arbitrary collection names,
external Wikipedia pages or every other image/text in the app.

Tests confirm that narrative spoilers in the first sentence never enter About,
that the full source description remains unchanged, and that missing metadata
does not trigger a fallback to narrative text.
