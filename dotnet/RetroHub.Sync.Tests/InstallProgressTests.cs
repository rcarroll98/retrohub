namespace RetroHub.Sync.Tests;

public class InstallProgressTests
{
    [Fact]
    public void ResumedBytesDoNotInflateSpeedOrEta()
    {
        TimeSpan now=TimeSpan.Zero;var meter=new InstallTransferProgress(1000000,3000000,()=>now);
        now=TimeSpan.FromSeconds(2);meter.Report(new(1500000,3000000));var result=meter.Snapshot();
        Assert.Equal(.5,result.Fraction);Assert.Equal(250000,result.BytesPerSecond);
        Assert.Equal(TimeSpan.FromSeconds(6),result.Remaining);
    }
    [Fact]
    public void StalledTransferDoesNotKeepShowingOldSpeed()
    {
        TimeSpan now=TimeSpan.Zero;var meter=new InstallTransferProgress(0,1000,()=>now);
        now=TimeSpan.FromSeconds(1);meter.Report(new(500,1000));Assert.Equal(500,meter.Snapshot().BytesPerSecond);
        now=TimeSpan.FromSeconds(5);Assert.Equal(0,meter.Snapshot().BytesPerSecond);Assert.Null(meter.Snapshot().Remaining);
    }
    [Fact]
    public void UnknownTotalAndVeryEarlySamplesDoNotInventPercentOrEta()
    {
        TimeSpan now=TimeSpan.Zero;var meter=new InstallTransferProgress(0,0,()=>now);
        now=TimeSpan.FromMilliseconds(10);meter.Report(new(100,-1));
        Assert.Equal(0,meter.Snapshot().Fraction);Assert.Null(meter.Snapshot().Remaining);
        now=TimeSpan.FromSeconds(1);meter.Report(new(1000,1000));Assert.True(meter.Snapshot().Verifying);Assert.Equal(1,meter.Snapshot().Fraction);
    }
    [Theory]
    [InlineData(1000,200,800)]
    [InlineData(1000,1200,0)]
    [InlineData(1000,-1,1000)]
    public void AdditionalStorageExcludesTheSavedPartial(long total,long existing,long expected)=>Assert.Equal(expected,InstallDisplay.Required(total,existing));
}
