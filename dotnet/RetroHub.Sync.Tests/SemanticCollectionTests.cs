using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class SemanticCollectionTests
{
    static OfflineWikipediaGame Game(string id)=>new(id,"Example","Example","The racing game includes music during competitions.","PSP","","","","2001","Racing","Single-player","https://en.wikipedia.org/wiki/Example");
    [Theory]
    [InlineData("supported",.95,1)]
    [InlineData("supported",.6,0)]
    [InlineData("uncertain",.95,0)]
    [InlineData("unsupported",.95,0)]
    [InlineData("pending",0,0)]
    public void Only_supported_high_confidence_reviewed_members_are_published(string verdict,double confidence,int count)
    {
        using var c=Catalog.Open(":memory:","test","test"); string id="wiki_123456789012345678901234";
        c.ImportOfflineWikipedia(Game(id)); var sources=c.NextCollectionSources("model");
        c.SaveGeneratedCollections("model",sources,[new("Rhythm games","Games where timing inputs to music is core gameplay.",[new(id,"music during competitions",verdict,confidence,"Music alone does not establish rhythm gameplay.","reviewer")])]);
        Assert.Equal(count,c.GeneratedCollections().Count);
        Assert.Empty(c.NextCollectionSources("model"));
        Assert.Single(c.CollectionDefinitions());
        var stats=c.CollectionReviewCounts(); Assert.Equal(count,stats.Accepted);
    }
    [Fact]
    public void Reviewer_must_return_all_members_and_cannot_merge_unknown_collections()
    {
        var proposal=new CollectionSuggestion("Car combat","Combat using vehicles.",[new("game-id","An exact source quotation")]);
        using var omitted=JsonDocument.Parse("""{"canonicalId":"","equivalent":false,"equivalenceConfidence":0,"members":[]}""");
        Assert.Throws<InvalidDataException>(()=>SemanticCollectionPipeline.ApplyReview(proposal,[],omitted.RootElement,"model"));
        using var unknown=JsonDocument.Parse("""{"canonicalId":"fake","equivalent":true,"equivalenceConfidence":0.99,"members":[]}""");
        Assert.Throws<InvalidDataException>(()=>SemanticCollectionPipeline.ApplyReview(proposal,[],unknown.RootElement,"model"));
        Assert.Equal(1,SemanticCollectionPipeline.Similarity([1,0],[2,0]),6);
        Assert.Equal(0,SemanticCollectionPipeline.Similarity([1,0],[0,1]),6);
    }
    [Fact]
    public void Equivalent_definitions_reuse_existing_id_and_preserve_its_definition()
    {
        var proposal=new CollectionSuggestion("Car combat","Battles fought in vehicles.",[new("game-id","Vehicles battle each other")]);
        var existing=new GeneratedCollection("real-id","Vehicular combat","Combat using vehicles.",2);
        using var review=JsonDocument.Parse("""{"canonicalId":"real-id","equivalent":true,"equivalenceConfidence":0.98,"members":[{"gameId":"game-id","verdict":"supported","confidence":0.95,"reason":"The quote directly describes vehicle combat."}]}""");
        var result=SemanticCollectionPipeline.ApplyReview(proposal,[existing],review.RootElement,"reviewer");
        Assert.Equal(existing.Id,result.CanonicalId); Assert.Equal(existing.Description,result.Description); Assert.Equal("supported",Assert.Single(result.Members).Verdict);
    }
}
