namespace RetroHub.Sync;

public enum GameCardAvailability { Installed,Downloadable,Unavailable }

public static class GameCardStatus
{
    public static GameCardAvailability For(bool local,IEnumerable<GameDeviceCopy> devices)
    {
        if(local)return GameCardAvailability.Installed;
        bool online=false;
        foreach(var device in devices)
        {
            if(device.Local)return GameCardAvailability.Installed;
            online|=device.Confirmed&&device.Status=="Online";
        }
        return online?GameCardAvailability.Downloadable:GameCardAvailability.Unavailable;
    }
}
