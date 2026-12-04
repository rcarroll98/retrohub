using System.Text.Json;

namespace RetroHub.Sync.Tests;

public sealed class SeriesGuideTests
{
    static readonly string Source="Example is a spin-off of the series. It includes a tutorial for new players.";
    [Fact]
    public void Relationship_and_start_evidence_need_exact_quotes_and_semantic_approval()
    {
        using var proposed=JsonDocument.Parse("""{"role":"spinoff","roleQuote":"Example is a spin-off of the series.","startSignal":"tutorial","startQuote":"It includes a tutorial for new players."}""");
        using var yes=JsonDocument.Parse("""{"roleSupported":true,"startSupported":true,"confidence":0.95,"reason":"Direct source statements."}""");
        var guide=SeriesGuidePolicy.Validate("game",Source,"local",proposed.RootElement,yes.RootElement);
        Assert.Equal("spinoff",guide.Role); Assert.Equal("tutorial",guide.StartSignal);
        using var no=JsonDocument.Parse("""{"roleSupported":false,"startSupported":false,"confidence":0.95,"reason":"Insufficient support."}""");
        var rejected=SeriesGuidePolicy.Validate("game",Source,"local",proposed.RootElement,no.RootElement);
        Assert.Equal("unknown",rejected.Role); Assert.Equal("none",rejected.StartSignal);
        Assert.Equal("unknown",SeriesGuidePolicy.Validate("game","Different source.","local",proposed.RootElement,yes.RootElement).Role);
    }
    [Fact]
    public void Generic_sequel_and_negative_tutorial_mentions_do_not_qualify_even_if_model_agrees()
    {
        const string text="Example 2 is a sequel to a side game. It has no tutorial for new players.";
        using var proposed=JsonDocument.Parse("""{"role":"main","roleQuote":"Example 2 is a sequel to a side game.","startSignal":"tutorial","startQuote":"It has no tutorial for new players."}""");
        using var review=JsonDocument.Parse("""{"roleSupported":true,"startSupported":true,"confidence":0.99,"reason":"Model guess."}""");
        var guide=SeriesGuidePolicy.Validate("game",text,"local",proposed.RootElement,review.RootElement);
        Assert.Equal("unknown",guide.Role); Assert.Equal("none",guide.StartSignal);
    }
    [Fact]
    public void Recommendation_uses_supported_features_or_labels_a_release_order_fallback()
    {
        CuratedGame[] games=[new("a","Alpha","PSP"),new("b","Beta","PSP")];
        var guides=new Dictionary<string,SeriesGameGuide> { ["b"]=new("b","spinoff","quote","tutorial","quote","hash","model","reason") };
        var years=new Dictionary<string,int?> { ["a"]=2000,["b"]=2005 };
        Assert.Equal(new SeriesStart("b",true),SeriesGuidePolicy.ChooseStart(games,guides,years));
        Assert.Equal(new SeriesStart("a",false),SeriesGuidePolicy.ChooseStart(games,new Dictionary<string,SeriesGameGuide>(),years));
        Assert.Null(SeriesGuidePolicy.ChooseStart(games,new Dictionary<string,SeriesGameGuide>(),new Dictionary<string,int?>()));
    }
    [Fact]
    public void Saved_guides_are_case_insensitive_and_stale_source_is_hidden()
    {
        using var c=Catalog.Open(":memory:","test","test"); string id="wiki_123456789012345678901234";
        var game=new OfflineWikipediaGame(id,"Example","Example",Source,"PSP","Example series","","","2004","Action","Single-player","https://en.wikipedia.org/wiki/Example"); c.ImportOfflineWikipedia(game);
        c.SaveSeriesGuide("Example series",new(id,"spinoff","Example is a spin-off of the series.","none","",SeriesGuidePolicy.Hash(c.CollectionInputText(id)),"model","Reviewed."));
        Assert.Equal("spinoff",Assert.Single(c.SeriesGuides("EXAMPLE SERIES")).Value.Role);
        Assert.Equal(new SeriesStart(id,false),c.SaveSeriesStartingPoint("Example series"));
        using(var saved=JsonDocument.Parse(c.MetadataValue("seriesStartingPoint-EXAMPLE SERIES")))
        {
            Assert.Equal(id,saved.RootElement.GetProperty("GameId").GetString());
            Assert.Equal("release_order",saved.RootElement.GetProperty("Basis").GetString());
        }
        c.ImportOfflineWikipedia(game with { Description="The source changed." });
        Assert.Empty(c.SeriesGuides("Example series"));
    }
    [Fact]
    public void Literal_relationships_are_scoped_to_the_article_and_named_series()
    {
        Assert.Equal("spinoff",SeriesGuidePolicy.ExplicitRelationship("Example Quest","Example","Example Quest is a game. It is a spin-off of the Example series.").Role);
        Assert.Equal("main",SeriesGuidePolicy.ExplicitRelationship("Example 2","Example","Example 2 is a game. It is the second main installment of the Example series.").Role);
        Assert.Equal("unknown",SeriesGuidePolicy.ExplicitRelationship("Example 2","Example","Example 2 is a game. Other Quest is a spin-off of the Example series.").Role);
        Assert.Equal("unknown",SeriesGuidePolicy.ExplicitRelationship("Example Quest","Example","Example Quest is a spin-off of the Different series.").Role);
    }
    [Fact]
    public void Relationship_review_is_independent_of_starting_feature_review()
    {
        using var proposed=JsonDocument.Parse("""{"role":"spinoff","roleQuote":"Example is a spin-off of the series.","startSignal":"tutorial","startQuote":"It includes a tutorial for new players."}""");
        using var review=JsonDocument.Parse("""{"roleSupported":true,"startSupported":false,"roleConfidence":0.95,"startConfidence":0.2,"reason":"Only the role is supported."}""");
        var guide=SeriesGuidePolicy.Validate("game",Source,"local",proposed.RootElement,review.RootElement);
        Assert.Equal("spinoff",guide.Role); Assert.Equal("none",guide.StartSignal);
    }
}
