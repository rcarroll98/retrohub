namespace RetroHub.Sync;

// Exact critically damped spring: stable across frame rates, with continuous
// position and velocity when input changes the destination mid-transition.
public sealed class DampedMotion(double position)
{
    public double Position {get;private set;}=position;
    public double Velocity {get;private set;}
    public double Target {get;set;}=position;
    public bool Settled=>Math.Abs(Position-Target)<.25&&Math.Abs(Velocity)<1;
    public void Step(double seconds)
    {
        if(!double.IsFinite(seconds)||seconds<=0)return;
        const double frequency=18;
        double offset=Position-Target,c=Velocity+frequency*offset,decay=Math.Exp(-frequency*seconds);
        Position=Target+(offset+c*seconds)*decay;
        Velocity=(Velocity-frequency*c*seconds)*decay;
    }
}
