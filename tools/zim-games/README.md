# Offline Wikipedia game catalog

This reads the user's own ZIM in place, without unpacking its images or changing it. No public API requests or local LLM are required for extraction. It creates a SQLite database of individual video-game articles with the `ib-video-game` infobox. It does not claim to enumerate every released game or every article in Wikipedia. Articles absent from this snapshot, absent from the search index, or without the expected infobox may be omitted.

## Run on Windows

From the repository root (Python 3.10 x64 and .NET 10):

```powershell
python -m pip install --target native/build/zim-python -r tools/zim-games/requirements.txt
dotnet build tools/zim-games/RetroHub.WikipediaImport.csproj
powershell -NoProfile -File tools/zim-games/Build-Catalog.ps1 -Zim E:\wikipedia_en_all_maxi_2026-08.zim
```

Rerun the same command after interruption to resume. Keep E: connected and the PC awake during a full scan. Search estimates are not reliable totals, and there is no hard-coded result cutoff. The four searches run separately because libzim's search parser does not enable Boolean OR. Namespaces such as Category/File/Template are excluded. Only individual game infoboxes are accepted; a mention of a game in an unrelated article is insufficient.

Outputs:

- `native/build/wikipedia-games.sqlite`: incremental source database, committed every 100 candidates. `Articles.Json` contains title, description, platforms, series, developers, publishers, release text, genres, modes, all infobox facts, and Wikipedia source URL. `State` has archive identity and resumable query/index progress; `Failures` records rejected reads. `complete=yes` means the configured searches finished, not universal game coverage.
- `native/build/wikipedia-games.jsonl`: portable export, refreshed when a run finishes or reaches its limit.
- `dist/RetroHub-Wikipedia-Games.db`: RetroHub-format discovery database, refreshed after the full scan. Includes `DiscoveryGames`, `GameDescriptions`, `WikipediaFacts` and queued enrichment jobs. No playable installations, saves, BIOS, or user pairing credentials.

Do **not** replace your existing `retrohub.db` with this artifact: that would discard your library and pairing records. The Windows app bundles the catalog and merges it on its first launch with that snapshot version. Options → Tags & global discovery also provides bundled and selected-file imports. Imports preserve existing matching article IDs and online discovery progress, and never replace playable games, saves, BIOS or paired-device records. Open Discover beside Peers at the top; choose All catalog games or Global discovery. Library keeps its original continue-playing card and console shelves. The detail page shows descriptions, source genre/player tags, developer, publisher, release text and cited series. Optional model tagging and catalog sharing between devices are separate.

`WikipediaTags` contains normalized tags derived only from the infobox genre and player-mode fields. These appear immediately and participate in tag filters, without a local model. They are labeled separately from AI suggestions. Unknown genres remain unclassified. Reimporting refreshes the source tags without overwriting AI tags. `Catalog.ImportWikipediaDatabase` reads the source in read-only mode and commits metadata in resumable batches; interruption can leave earlier complete batches imported, and retrying is safe.

Descriptions and facts are sourced Wikipedia text (CC BY-SA); source links and attribution are retained. Respect Wikipedia's attribution/share-alike requirements when redistributing the database. Infobox genres are source facts, separate from optional AI-suggested tags. Popularity cannot be inferred from this offline snapshot: page views remain unknown until separately fetched. Release strings are preserved verbatim rather than treating the first regional release as a worldwide release date.

## Check a single article or run a bounded batch

```powershell
$env:PYTHONPATH = 'native/build/zim-python'
python tools/zim-games/import_zim.py E:/wikipedia_en_all_maxi_2026-08.zim --database native/build/wikipedia-games.sqlite --article "Luigi's Mansion"
python tools/zim-games/import_zim.py E:/wikipedia_en_all_maxi_2026-08.zim --database native/build/wikipedia-games.sqlite --limit 1000
python -m unittest discover -s tools/zim-games -p test_import_zim.py
dotnet test dotnet/RetroHub.Sync.Tests/RetroHub.Sync.Tests.csproj --filter FullyQualifiedName~MetadataTests
```

Only run one extraction process against a given database. Never run the converter against the live app database; the command deliberately refuses an existing output filename.

Reader: https://python-libzim.readthedocs.io/en/latest/api_reference/libzim.reader/
