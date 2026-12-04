namespace RetroHub.Sync;

public sealed partial class Catalog
{
    public TimeSpan ClaimArtworkRequest(DateTimeOffset now,TimeSpan interval,bool imageDownload=false)
    {
        lock(_gate)
        {
            EnsureMetadata(); using var transaction=_db.BeginTransaction();
            var until=now;
            foreach(string key in new[]{"nextArtworkRequest","wikimediaBackoffUntil"})
                if(DateTimeOffset.TryParse(MetadataValue(key),out var next)&&next>until) until=next;
            if(imageDownload&&DateTimeOffset.TryParse(MetadataValue("nextArtworkDownload"),out var picture)&&picture>until) until=picture;
            var wait=until-now;
            if(wait<=TimeSpan.Zero)
            {
                SetMetadataValue("nextArtworkRequest",now.Add(interval).ToString("O"));
                if(imageDownload) SetMetadataValue("nextArtworkDownload",now.AddSeconds(30).ToString("O"));
            }
            transaction.Commit(); return wait;
        }
    }
    public void BackOffArtworkUntil(DateTimeOffset until)
    {
        lock(_gate)
        {
            EnsureMetadata(); using var transaction=_db.BeginTransaction();
            if(DateTimeOffset.TryParse(MetadataValue("wikimediaBackoffUntil"),out var previous)&&previous>until) until=previous;
            SetMetadataValue("wikimediaBackoffUntil",until.ToString("O"));
            DelayMetadataUntil(until); transaction.Commit();
        }
    }
}

public sealed class CatalogArtworkGate(Catalog catalog,TimeSpan? interval=null,Func<DateTimeOffset>? clock=null,Func<TimeSpan,CancellationToken,Task>? delay=null,bool imageDownload=false):IMetadataRequestGate
{
    static readonly SemaphoreSlim Gate=new(1,1);
    DateTimeOffset Now=>clock?.Invoke()??DateTimeOffset.UtcNow;
    public async Task WaitAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            while(true)
            {
                ct.ThrowIfCancellationRequested();
                var spacing=interval??TimeSpan.FromSeconds(10);
                if(spacing<TimeSpan.FromSeconds(10)) spacing=TimeSpan.FromSeconds(10);
                var wait=catalog.ClaimArtworkRequest(Now,spacing,imageDownload);
                if(wait<=TimeSpan.Zero) return;
                await(delay??Task.Delay)(wait,ct);
            }
        }
        finally { Gate.Release(); }
    }
    public void BackOff(TimeSpan amount)=>catalog.BackOffArtworkUntil(Now.Add(amount));
}
