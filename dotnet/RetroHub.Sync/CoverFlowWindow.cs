namespace RetroHub.Sync;

public static class CoverFlowWindow
{
    public static int Wrap(int index,int count)=>count<=0?0:((index%count)+count)%count;
    public static int[] Indices(int count,int selected,bool circular,int radius=4)
    {
        if(count<=0)return [];
        if(!circular)return Enumerable.Range(Math.Max(0,selected-radius),Math.Min(count,selected+radius+1)-Math.Max(0,selected-radius)).ToArray();
        int length=Math.Min(2*radius+1,count),before=length/2;
        return Enumerable.Range(-before,length).Select(offset=>Wrap(selected+offset,count)).ToArray();
    }
}
