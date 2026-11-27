using System.Runtime.InteropServices;
namespace Stillwall.Check;
// PDH is sampled by the external verifier. The wallpaper host never polls GPU counters.
sealed class GpuSampler : IDisposable
{
    nint query,counter;
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]static extern uint PdhOpenQuery(string? source,nint user,out nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]static extern uint PdhAddEnglishCounter(nint query,string path,nint user,out nint counter);
    [DllImport("pdh.dll")]static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]static extern uint PdhGetFormattedCounterArray(nint counter,uint format,ref uint size,out uint count,nint values);
    [DllImport("pdh.dll")]static extern uint PdhCloseQuery(nint query);
    public GpuSampler(){if(PdhOpenQuery(null,0,out query)==0&&PdhAddEnglishCounter(query,@"\GPU Engine(*)\Utilization Percentage",0,out counter)==0)PdhCollectQueryData(query);}
    public Dictionary<string,double>? Read(ICollection<int> pids)
    {
        if(counter==0||PdhCollectQueryData(query)!=0)return null;
        uint size=0;PdhGetFormattedCounterArray(counter,0x200,ref size,out _,0);
        if(size==0)return null;var buffer=Marshal.AllocHGlobal((int)size);
        try{
            if(PdhGetFormattedCounterArray(counter,0x200,ref size,out var count,buffer)!=0)return null;
            var result=new Dictionary<string,double>();int valid=0;
            for(int i=0;i<count;i++){
                var row=buffer+i*24;int status=Marshal.ReadInt32(row,8);if(status is not (0 or 1))continue;valid++;
                var name=Marshal.PtrToStringUni(Marshal.ReadIntPtr(row))??"";
                var parts=name.Split('_');if(parts.Length<3||!int.TryParse(parts[1],out int pid)||!pids.Contains(pid))continue;
                double value=BitConverter.Int64BitsToDouble(Marshal.ReadInt64(row,16));string engine=parts[^1];result[engine]=result.GetValueOrDefault(engine)+value;
            }
            return valid>0?result:null;
        }finally{Marshal.FreeHGlobal(buffer);}
    }
    public void Dispose(){if(query!=0)PdhCloseQuery(query);}
}

