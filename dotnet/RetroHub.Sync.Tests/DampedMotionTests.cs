namespace RetroHub.Sync.Tests;

public class DampedMotionTests
{
    [Fact]
    public void DifferentFrameRatesFollowTheSameTrajectory()
    {
        var slow=new DampedMotion(0){Target=1000};var fast=new DampedMotion(0){Target=1000};
        for(int i=0;i<15;i++)slow.Step(1d/30);
        for(int i=0;i<60;i++)fast.Step(1d/120);
        Assert.Equal(slow.Position,fast.Position,8);Assert.Equal(slow.Velocity,fast.Velocity,8);
        Assert.InRange(fast.Position,995,1000);
    }
    [Fact]
    public void RetargetingPreservesMomentumAndEventuallySettlesInEitherDirection()
    {
        var motion=new DampedMotion(0){Target=1000};motion.Step(.1);
        double position=motion.Position,velocity=motion.Velocity;motion.Target=-500;
        Assert.Equal(position,motion.Position);Assert.Equal(velocity,motion.Velocity);
        for(int i=0;i<180;i++)motion.Step(1d/60);
        Assert.True(motion.Settled);Assert.Equal(-500,motion.Position,6);
    }
    [Fact]
    public void LongFrameDoesNotDestabilizeMotion()
    {
        var motion=new DampedMotion(20){Target=900};motion.Step(5);
        Assert.True(motion.Settled);Assert.InRange(motion.Position,20,900);
        motion.Step(double.NaN);Assert.True(double.IsFinite(motion.Position));
    }
}
