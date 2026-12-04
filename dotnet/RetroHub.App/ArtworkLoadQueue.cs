namespace RetroHub.App;

// Loaded does not imply visible: MAUI creates all the cards in a shelf/page.
// Keep distant cards as placeholders and re-rank work as the viewport moves.
static class ArtworkLoadQueue
{
    sealed class Entry(ContentView host, string title, Func<CancellationToken,Task> local, Func<CancellationToken, Task>? fetch)
    {
        public readonly ContentView Host = host;
        public readonly string Title = title;
        public readonly Func<CancellationToken,Task> Local = local;
        public readonly Func<CancellationToken, Task>? Fetch = fetch;
        public bool LocalLoaded, Fetched;
        public CancellationTokenSource? Work;
        public CancellationTokenSource? LocalWork;
        public int Revision;
    }

    readonly record struct Priority(int Tier, double Top, double Left);
    static readonly List<Entry> Entries = [];
    static Microsoft.Maui.Dispatching.IDispatcherTimer? _timer;
    static Entry? _active;
    static Entry? _localActive;

    public static void Add(ContentView host, string title, Func<CancellationToken,Task> local, Func<CancellationToken, Task>? fetch)
    {
        if (Entries.Any(e => ReferenceEquals(e.Host, host))) return;
        Entries.Add(new(host, title, local, fetch));
        if (_timer is null)
        {
            _timer = host.Dispatcher.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(100);
            _timer.Tick += (_, _) => Tick();
        }
        _timer.Start();
    }

    public static void Remove(ContentView host)
    {
        var entry = Entries.FirstOrDefault(e => ReferenceEquals(e.Host, host));
        if (entry is null) return;
        entry.Work?.Cancel();
        entry.LocalWork?.Cancel();
        Entries.Remove(entry);
        if (Entries.Count == 0) _timer?.Stop();
    }

    public static void RefreshMetadata()
    {
        // Re-evaluate local cache keys without rebuilding the cards or losing
        // controller focus when synced genre metadata arrives.
        foreach(var entry in Entries){entry.LocalLoaded=false;entry.Revision++;}
        if(Entries.Count>0)_timer?.Start();
    }

    static void Tick()
    {
        if(_localActive is {} local&&Rank(local.Host) is null)local.LocalWork?.Cancel();
        var ranked = Entries.Select(e => (Entry: e, Rank: Rank(e.Host)))
            .Where(e => e.Rank is not null)
            .OrderBy(e => e.Rank!.Value.Tier).ThenBy(e => e.Rank!.Value.Top).ThenBy(e => e.Rank!.Value.Left)
            .ToArray();
        if(BootSequence.IsRunning)
        {
            // Warm the first visible row behind the intro. Distant WebViews
            // must not all initialize at once and stall video composition.
            var first=ranked.FirstOrDefault(e=>e.Entry.Host is RecentMediaScene).Entry;
            ranked=ranked.Where(e=>e.Entry.Host is not RecentMediaScene||ReferenceEquals(e.Entry,first)).ToArray();
        }
        // A small per-tick budget keeps decoding below-the-fold covers from
        // competing with input/scrolling. Visible cards always go first.
        if(_localActive is null)
        {
            var item=ranked.FirstOrDefault(e=>!e.Entry.LocalLoaded);
            if(item.Entry is not null)_=LoadLocalAsync(item.Entry,item.Rank!.Value);
        }
        if (_active is { } active)
        {
            // Reprioritize work waiting on the download rate gate after the
            // reader moves far away. The existing HTTP rate limits still apply.
            if (Rank(active.Host) is null) active.Work?.Cancel();
            return;
        }
        var next = ranked.FirstOrDefault(e => e.Rank!.Value.Tier == 0 && e.Entry.LocalLoaded && !e.Entry.Fetched && e.Entry.Fetch is not null);
        if (next.Entry is not null) _ = FetchAsync(next.Entry, next.Rank!.Value);
    }

    static async Task LoadLocalAsync(Entry entry,Priority priority)
    {
        _localActive=entry;int revision=entry.Revision;
        using var work=new CancellationTokenSource();entry.LocalWork=work;
        try
        {
            await entry.Local(work.Token).WaitAsync(work.Token);
            entry.LocalLoaded=revision==entry.Revision;
            Trace("local",entry,priority);
        }
        catch(OperationCanceledException){}
        catch(Exception){entry.LocalLoaded=revision==entry.Revision;}
        finally{entry.LocalWork=null;_localActive=null;}
    }

    static async Task FetchAsync(Entry entry, Priority priority)
    {
        _active = entry;
        using var work = new CancellationTokenSource();
        entry.Work = work;
        try
        {
            Trace("lookup", entry, priority);
            await entry.Fetch!(work.Token);
            entry.Fetched = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception) { entry.Fetched = true; } // Retain local art; retry on the next page visit.
        finally { entry.Work = null; _active = null; }
    }

    static Priority? Rank(VisualElement host)
    {
        if (!host.IsLoaded || host.Width <= 0 || host.Height <= 0) return null;
        var rect = new Rect(0, 0, host.Width, host.Height);
        int tier = 0;
        Element child = host;
        for (Element? parent = host.Parent; parent is not null; child = parent, parent = parent.Parent)
        {
            if (child is VisualElement view)
            {
                if (!view.IsVisible) return null;
                rect = new Rect(rect.X + view.X, rect.Y + view.Y, rect.Width, rect.Height);
            }
            if (parent is ScrollView scroll)
            {
                if (scroll.Width <= 0 || scroll.Height <= 0) return null;
                rect = new Rect(rect.X - scroll.ScrollX, rect.Y - scroll.ScrollY, rect.Width, rect.Height);
                // Prefetch at most one viewport beyond the visible area.
                if (rect.Right <= -scroll.Width || rect.Left >= scroll.Width * 2 ||
                    rect.Bottom <= -scroll.Height || rect.Top >= scroll.Height * 2) return null;
                if (rect.Right <= 0 || rect.Left >= scroll.Width || rect.Bottom <= 0 || rect.Top >= scroll.Height)
                    tier = Math.Max(tier, rect.Top >= scroll.Height || rect.Left >= scroll.Width ? 1 : 2);
            }
            if (parent is Page page)
            {
                if (!ControllerNavigation.IsVisiblePage(page)) return null;
                return new(tier, rect.Top, rect.Left);
            }
        }
        return null;
    }

    [System.Diagnostics.Conditional("DEBUG")]
    static void Trace(string kind, Entry entry, Priority rank)
    {
#if ANDROID
        Android.Util.Log.Debug("RetroHubArt", $"{kind} tier={rank.Tier} y={rank.Top:0} x={rank.Left:0} {entry.Title}");
#endif
    }
}
