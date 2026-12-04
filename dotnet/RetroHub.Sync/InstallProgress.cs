using System.Globalization;

namespace RetroHub.Sync;

public sealed record InstallTransferSnapshot(long Received,long Total,double Fraction,double BytesPerSecond,TimeSpan? Remaining)
{
    public bool Verifying=>Total>0&&Received>=Total;
}

// Reports stay on the network thread. The UI samples this at a fixed rate,
// avoiding one dispatcher message for every downloaded chunk.
public sealed class InstallTransferProgress : IProgress<FileDownloadProgress>
{
    readonly object gate=new();
    readonly Func<TimeSpan> clock;
    readonly Queue<(TimeSpan At,long Bytes)> samples=new();
    long received,total;
    TimeSpan lastReport;
    public InstallTransferProgress(long existing,long expected,Func<TimeSpan>? clock=null)
    {
        var watch=Stopwatch.StartNew();this.clock=clock??(()=>watch.Elapsed);
        received=Math.Max(0,existing);total=Math.Max(0,expected);lastReport=this.clock();
        samples.Enqueue((lastReport,received));
    }
    public void Report(FileDownloadProgress progress)
    {
        lock(gate)
        {
            var now=clock();
            if(progress.Received<received){samples.Clear();samples.Enqueue((now,Math.Max(0,progress.Received)));}
            received=Math.Max(0,progress.Received);
            if(progress.Total>0)total=progress.Total;
            lastReport=now;samples.Enqueue((now,received));
            while(samples.Count>2&&now-samples.Peek().At>TimeSpan.FromSeconds(8))samples.Dequeue();
        }
    }
    public InstallTransferSnapshot Snapshot()
    {
        lock(gate)
        {
            var now=clock();var first=samples.Peek();double seconds=(lastReport-first.At).TotalSeconds;
            double speed=seconds>=.2&&now-lastReport<=TimeSpan.FromSeconds(3)?Math.Max(0,(received-first.Bytes)/seconds):0;
            double fraction=total>0?Math.Clamp((double)received/total,0,1):0;
            double eta=total>0&&speed>0?Math.Max(0,total-received)/speed:double.NaN;
            TimeSpan? remaining=double.IsFinite(eta)&&eta<TimeSpan.MaxValue.TotalSeconds?TimeSpan.FromSeconds(eta):null;
            return new(received,total,fraction,speed,remaining);
        }
    }
}

public static class InstallDisplay
{
    public static long Required(long total,long existing)=>Math.Max(0,Math.Max(0,total)-Math.Max(0,existing));
    public static string Size(long bytes)
    {
        string[] units=["B","KB","MB","GB","TB","PB","EB"];
        double value=Math.Max(0,bytes);int unit=0;
        while(value>=1000&&unit<units.Length-1){value/=1000;unit++;}
        return value.ToString(unit==0?"0":"0.0",CultureInfo.InvariantCulture)+" "+units[unit];
    }
    public static string TimeLeft(TimeSpan? time)
    {
        if(time is null)return "Estimating time remaining…";
        long seconds=(long)Math.Ceiling(Math.Max(0,time.Value.TotalSeconds));
        if(seconds>=3600)return $"~{seconds/3600}h {(seconds%3600)/60}m remaining";
        if(seconds>=60)return $"~{seconds/60}m {seconds%60}s remaining";
        return $"~{seconds}s remaining";
    }
}
