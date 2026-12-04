namespace RetroHub.Sync.Tests;

public sealed class CuratedCatalogTests
{
    static OfflineWikipediaGame Game(string id,string body)=>new(id,"Example "+id,"Example "+id,body,"PSP","Source series","","","2001","Adventure","Single-player","https://en.wikipedia.org/wiki/Example");
    [Fact]
    public void Generated_collections_have_no_presets_and_persist_with_evidence()
    {
        string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".db");
        string id="wiki_123456789012345678901234";
        try
        {
            using(var c=Catalog.Open(file,"test","test"))
            {
                c.ImportOfflineWikipedia(Game(id,"The game explores clockwork cities and forgotten inventions."));
                Assert.Empty(c.GeneratedCollections());
                var sources=c.NextCollectionSources("local-model");
                c.SaveGeneratedCollections("local-model",sources,[new("Clockwork journeys","Exploring mechanical worlds.",[new(id,"clockwork cities and forgotten inventions","supported",.95,"Test evidence review","test-review")])]);
                Assert.Empty(c.NextCollectionSources("local-model"));
                var collection=Assert.Single(c.GeneratedCollections());
                Assert.Equal("Clockwork journeys",collection.Name);
                Assert.Equal(id,Assert.Single(c.GeneratedCollectionGames(collection.Id)).Id);
                Assert.Contains("clockwork cities",c.GeneratedCollectionEvidence(collection.Id,id));
                Assert.Single(c.NextCollectionSources("other-model"));
            }
            using(var c=Catalog.Open(file,"test","test"))
            {
                Assert.Single(c.GeneratedCollections());
                Assert.Empty(c.NextCollectionSources("local-model"));
                c.ImportOfflineWikipedia(Game(id,"A different source description with new facts."));
                Assert.Empty(c.GeneratedCollections());
                Assert.Single(c.NextCollectionSources("local-model"));
            }
        }
        finally { File.Delete(file); }
    }
    [Fact]
    public void Invalid_members_do_not_replace_saved_work_and_stale_batches_are_rejected()
    {
        using var c=Catalog.Open(":memory:","test","test");
        string id="wiki_123456789012345678901234";
        c.ImportOfflineWikipedia(Game(id,"The game explores clockwork cities."));
        var sources=c.NextCollectionSources("model");
        c.SaveGeneratedCollections("model",sources,[new("Mechanical worlds","Places built from machines.",[new(id,"clockwork cities","supported",.95,"Test evidence review","test-review")])]);
        Assert.Throws<InvalidDataException>(()=>c.SaveGeneratedCollections("model",sources,[new("Fake","Unsupported.",[new(id,"won a major award","supported",.95,"Test evidence review","test-review")])]));
        Assert.Throws<InvalidDataException>(()=>c.SaveGeneratedCollections("model",sources,[new("Fake","Unsupported.",[new("unknown-id","clockwork cities")])]));
        Assert.Equal("Mechanical worlds",Assert.Single(c.GeneratedCollections()).Name);
        c.ImportOfflineWikipedia(Game(id,"The story has changed entirely."));
        Assert.Throws<InvalidDataException>(()=>c.SaveGeneratedCollections("model",sources,[]));
        Assert.Single(c.NextCollectionSources("model"));
    }
    [Fact]
    public void New_batches_merge_model_named_collections_without_losing_previous_members()
    {
        using var c=Catalog.Open(":memory:","test","test");
        string first="wiki_123456789012345678901234",second="wiki_123456789012345678901235";
        c.ImportOfflineWikipedia(Game(first,"The game explores clockwork cities."));
        c.SaveGeneratedCollections("model",c.NextCollectionSources("model"),[new("Mechanical worlds","Places built from machines.",[new(first,"clockwork cities","supported",.95,"Test evidence review","test-review")])]);
        c.ImportOfflineWikipedia(Game(second,"The setting features mechanical cities."));
        c.SaveGeneratedCollections("model",c.NextCollectionSources("model"),[new("mechanical worlds","Places built from machines.",[new(second,"mechanical cities","supported",.95,"Test evidence review","test-review")])]);
        var collection=Assert.Single(c.GeneratedCollections());
        Assert.Equal(2,collection.Count); Assert.Equal(2,c.GeneratedCollectionGames(collection.Id).Count);
    }
    [Fact]
    public void Valid_empty_model_result_marks_source_processed_without_creating_a_preset()
    {
        using var c=Catalog.Open(":memory:","test","test");
        c.ImportOfflineWikipedia(Game("wiki_123456789012345678901234","A game with limited information."));
        c.SaveGeneratedCollections("model",c.NextCollectionSources("model"),OllamaCollections.Parse("{\"collections\":[]}"));
        Assert.Empty(c.GeneratedCollections()); Assert.Empty(c.NextCollectionSources("model"));
    }
}
