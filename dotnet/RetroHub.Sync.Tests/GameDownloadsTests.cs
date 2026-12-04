namespace RetroHub.Sync.Tests;

public class GameDownloadsTests
{
    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    [Fact]
    public async Task WorkAndProgressSurviveObserversLeaving()
    {
        await using var downloads=new GameDownloads();var started=Signal();var finish=Signal();
        var job=downloads.Start("hash","game",async(j,ct)=>{j.InitializeProgress(100,1000);j.Report(new(400,1000));started.SetResult();await finish.Task.WaitAsync(ct);j.Report(new(1000,1000));});
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(.4,downloads.Snapshot("hash")!.Progress.Fraction);
        // Observers may come and go without any cancellation/lifetime token.
        Assert.True(downloads.Snapshot("hash")!.Active);finish.SetResult();await job.Completion;
        Assert.Equal(GameDownloadPhase.Completed,downloads.Snapshot("hash")!.Phase);
        Assert.Equal(1,downloads.Snapshot("hash")!.Progress.Fraction);
    }
    [Fact]
    public async Task SameFileIsDeduplicatedAndOtherFilesAreQueued()
    {
        await using var downloads=new GameDownloads();var started=Signal();var finish=Signal();bool secondStarted=false;
        var first=downloads.Start("one","game",async(_,ct)=>{started.SetResult();await finish.Task.WaitAsync(ct);});
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Same(first,downloads.Start("one","alias",(_,_)=>throw new Exception("duplicate")));
        var second=downloads.Start("two","other",(_,_)=>{secondStarted=true;return Task.CompletedTask;});
        Assert.Equal(GameDownloadPhase.Queued,second.Snapshot().Phase);Assert.False(secondStarted);
        finish.SetResult();await Task.WhenAll(first.Completion,second.Completion);Assert.True(secondStarted);
    }
    [Fact]
    public async Task ExplicitCancelAndRetryDoNotPreventLaterInstalls()
    {
        await using var downloads=new GameDownloads();var started=Signal();
        var first=downloads.Start("hash","game",async(j,ct)=>{j.InitializeProgress(200,1000);started.SetResult();await Task.Delay(Timeout.Infinite,ct);});
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));downloads.Cancel("hash");await first.Completion;
        Assert.Equal(GameDownloadPhase.Paused,first.Snapshot().Phase);Assert.Equal(200,first.Snapshot().Progress.Received);
        var retry=downloads.Start("hash","game",(j,_)=>{j.InitializeProgress(200,1000);j.Report(new(1000,1000));return Task.CompletedTask;});
        await retry.Completion;Assert.Equal(GameDownloadPhase.Completed,retry.Snapshot().Phase);
    }
    [Fact]
    public async Task FailedTransferIsReportedAndQueuedCancellationDoesNotStartRunner()
    {
        await using var downloads=new GameDownloads();var started=Signal();var hold=Signal();bool ran=false;
        var first=downloads.Start("one","game",async(_,ct)=>{started.SetResult();await hold.Task.WaitAsync(ct);throw new IOException("Source offline");});
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var queued=downloads.Start("two","other",(_,_)=>{ran=true;return Task.CompletedTask;});downloads.Cancel("two");
        await queued.Completion;Assert.False(ran);Assert.Equal(GameDownloadPhase.Paused,queued.Snapshot().Phase);
        hold.SetResult();await first.Completion;Assert.Equal("Source offline",first.Snapshot().Message);
    }
}
