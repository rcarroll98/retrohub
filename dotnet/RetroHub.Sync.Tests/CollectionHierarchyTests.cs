namespace RetroHub.Sync.Tests;

public sealed class CollectionHierarchyTests
{
    [Fact]
    public void Parents_roll_up_distinct_reviewed_games_and_preserve_child_evidence()
    {
        using var c=Catalog.Open(":memory:","test","test");
        string a="wiki_123456789012345678901231",b="wiki_123456789012345678901232",d="wiki_123456789012345678901233";
        OfflineWikipediaGame Game(string id,string platform="PSP")=>new(id,id,id,"The game features vehicle combat.",platform,"","","","2001","Action","Single-player","https://en.wikipedia.org/wiki/Example");
        c.ImportOfflineWikipediaBatch([Game(a),Game(b),Game(d)]);
        CollectionMember Member(string id)=>new(id,"features vehicle combat","supported",.95,"Directly supported.","reviewer");
        c.SaveGeneratedCollections("model",c.NextCollectionSources("model"),[new("Niche A","Vehicle battles in one setting.",[Member(a),Member(b)]),new("Niche B","Vehicle battles in another setting.",[Member(b),Member(d)])]);
        var children=c.GeneratedCollections(); Assert.Empty(c.FeaturedCollections());
        var parent=new GeneratedCollection("","Broader theme","Games involving vehicle combat.",0);
        foreach(var child in children) c.SaveCollectionParent(child.Id,parent,"reviewer",.95,"Child definition is a subset of the parent.");
        var root=Assert.Single(c.FeaturedCollections()); Assert.Equal(3,root.Count);
        Assert.Equal(3,c.GeneratedCollectionGames(root.Id).Count);
        Assert.Contains("Included via Niche",c.GeneratedCollectionEvidence(root.Id,a));
        Assert.Contains("features vehicle combat",c.GeneratedCollectionEvidence(root.Id,a));
        Assert.Throws<InvalidDataException>(()=>c.SaveCollectionParent(root.Id,children[0],"reviewer",.95,"Would create a cycle."));
        Assert.Throws<InvalidDataException>(()=>c.SaveCollectionParent(children[0].Id,parent,"reviewer",.5,"Uncertain."));
        c.ImportOfflineWikipedia(Game(d,"Xbox 360"));
        Assert.Empty(c.FeaturedCollections(supportedOnly:true));
        Assert.Equal(3,Assert.Single(c.FeaturedCollections(supportedOnly:false)).Count);
    }
    [Fact]
    public void Review_object_preserves_a_verdict_for_each_game_without_duplicate_array_ids()
    {
        var proposal=new CollectionSuggestion("Theme","Definition",[new("game-a","Exact quotation one"),new("game-b","Exact quotation two")]);
        using var json=System.Text.Json.JsonDocument.Parse("""{"canonicalId":"","equivalent":false,"equivalenceConfidence":0,"members":{"game-a":{"verdict":"supported","confidence":0.95,"reason":"Supported."},"game-b":{"verdict":"uncertain","confidence":0.5,"reason":"Insufficient detail."}}}""");
        var reviewed=SemanticCollectionPipeline.ApplyReview(proposal,[],json.RootElement,"reviewer");
        Assert.Equal(2,reviewed.Members.Count); Assert.Equal("uncertain",reviewed.Members[1].Verdict);
    }
}
