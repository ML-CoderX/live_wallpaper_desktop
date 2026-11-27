using System.Drawing.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;
using System.Runtime.InteropServices;
using System.Diagnostics;
namespace Stillwall.Host;
static class Imports
{
    public static async Task<Item> Add(Library library,string source,bool trust)
    {
        var item=library.Import(source,trust);if(item.Pack.Preview!=null)return item;
        string folder=library.Folder(item.Id),name="stillwall-preview-"+Guid.NewGuid().ToString("N")+".png";
        string png=Path.Combine(folder,name);bool captured=false;
        if(item.Pack.Kind is Kind.Video or Kind.Picture)
        {
            try{
                var file=await StorageFile.GetFileFromPathAsync(Library.Inside(folder,item.Pack.Entry));
                using var thumb=await file.GetThumbnailAsync(ThumbnailMode.SingleItem,960);
                if(thumb is {Type:ThumbnailType.Image}){
                    using var stream=thumb.AsStreamForRead();using var bitmap=new Bitmap(stream);bitmap.Save(png,ImageFormat.Png);captured=true;
                }
            }catch(Exception ex){HostLog.Write("Thumbnail: "+ex.Message);}
        }
        if(!captured){
            using var still=new Bitmap(960,540);using var gfx=Graphics.FromImage(still);
            gfx.Clear(Color.FromArgb(20,34,42));using var font=new Font("Segoe UI",30);
            gfx.DrawString(item.Pack.Title,font,Brushes.White,new RectangleF(44,385,864,110));still.Save(png,ImageFormat.Png);
        }
        var pack=item.Pack with{Preview=name};Files.Write(Path.Combine(folder,"manifest.json"),pack);
        return item with{Pack=pack};
    }
}
static class OwnedProcesses
{
    [DllImport("kernel32",CharSet=CharSet.Unicode)]static extern nint CreateJobObject(nint attrs,string? name);
    [DllImport("kernel32")]static extern bool SetInformationJobObject(nint job,int cls,nint data,uint size);
    [DllImport("kernel32")]static extern bool AssignProcessToJobObject(nint job,nint proc);
    [DllImport("kernel32")]static extern bool CloseHandle(nint obj);
    static readonly nint job=Create();
    static nint Create()
    {
        var h=CreateJobObject(0,null);if(h==0)return 0;
        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on x64, BasicLimitInformation.LimitFlags at offset 16.
        const int length=144;var buffer=Marshal.AllocHGlobal(length);
        try{Marshal.Copy(new byte[length],0,buffer,length);Marshal.WriteInt32(buffer,16,0x2000);
            if(!SetInformationJobObject(h,9,buffer,length)){CloseHandle(h);return 0;}
        }finally{Marshal.FreeHGlobal(buffer);}
        return h;
    }
    public static Process Track(Process child)
    {
        if(job!=0&&!AssignProcessToJobObject(job,child.Handle))HostLog.Write("OS job assignment unavailable for "+child.ProcessName);
        return child;
    }
}

