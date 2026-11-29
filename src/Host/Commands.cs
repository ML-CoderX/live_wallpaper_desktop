using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
namespace Stillwall.Host;
sealed partial class Engine
{
    async Task<string> Command(string[] a)
    {
        string Arg(int i)=>a.Length>i?a[i]:throw new ArgumentException("Missing argument. Run wallctl help.");
        string Display(int i){
            string val=a.ElementAtOrDefault(i)??"primary";
            var screens=Screen.AllScreens;
            if(val=="primary")return Name(Screen.PrimaryScreen!);
            if(int.TryParse(val,out int n)&&n>=1&&n<=screens.Length)return Name(screens[n-1]);
            return screens.Any(d=>Name(d)==val)?val:throw new ArgumentException("Unknown display. Run wallctl displays.");
        }
        async Task Rebuild(){foreach(var k in outputs.Keys.ToArray())await Drop(k);await Reconcile();}
        string Json(object value)=>JsonSerializer.Serialize(value,Files.Json);
        switch(Arg(0).ToLowerInvariant())
        {
            case "list":return Json(Library.Items());
            case "displays":return Json(Screen.AllScreens.Select((d,i)=>new{number=i+1,id=Name(d),primary=d.Primary,bounds=d.Bounds.ToString()}));
            case "devices":using(var e=new MMDeviceEnumerator())return Json(e.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active).Select(d=>new{id=d.ID,name=d.FriendlyName}));
            case "status":return Json(new{s.Layout,s.Paused,s.Coverage,s.Volume,energySaver=events.EnergySaving,
                externalPower=events.ExternalPower,onBattery=events.OnBattery,saverPausesPlayback=events.SaverPausesPlayback,displayOff=events.Off,locked=events.Locked,
                desktopAttached=parent!=0,screenSaver=saver,lastFault,audioCaptures=Signals.ActiveAudio,hardwareCollectors=Signals.ActiveHardware,
                outputs=outputs.Values.Select(o=>new{o.DisplayId,o.ItemId,o.Reason,o.Live,o.Starts,o.Stops,error=o.Error??o.DesktopPictureError,parentWindowClass=Win.Class(Win.GetParent(o.Handle)),covered=coverage.GetValueOrDefault(o.DisplayId)})});
            case "settings":return Json(s);
            case "dashboard":
                switch(Arg(1))
                {
                    case "status": return Json(dashboard.Status());
                    case "enable":
                        dashboard.Settings.Enabled=bool.Parse(Arg(2));
                        if(dashboard.Settings.Enabled){windowsBackgrounds.Clear();refresh=true;}
                        break;
                    case "folder":
                        string name=Arg(2);
                        if(!DashboardSettings.FolderNames.Contains(name))throw new ArgumentException("Unknown shortcut.");
                        if(Arg(3).Length==0)dashboard.Settings.Folders.Remove(name);
                        else dashboard.Settings.Folders[name]=ExistingFolder(Arg(3));
                        break;
                    case "repository":
                        string? repository=Arg(2).Length==0?null:ExistingFolder(Arg(2));
                        if(repository!=null&&DashboardGit.Branch(repository)==null)throw new ArgumentException("Choose a Git working folder.");
                        dashboard.Settings.Repository=repository;
                        dashboard.Settings.Save();
                        dashboard.RepositoryChanged();
                        return "OK";
                    case "move":
                        if(!Enum.TryParse<DashboardWidget>(Arg(2),true,out var widget)||!Enum.IsDefined(widget))
                            throw new ArgumentException("Unknown dashboard widget.");
                        double x=double.Parse(Arg(3),CultureInfo.InvariantCulture),y=double.Parse(Arg(4),CultureInfo.InvariantCulture);
                        var frame=DashboardSettings.Frame(widget);
                        if(!double.IsFinite(x)||!double.IsFinite(y)||x<0||y<0||x+frame.Width>1.00000001||y+frame.Height>1.00000001)
                            throw new ArgumentException("Keep the widget inside the usable desktop.");
                        foreach(var other in Enum.GetValues<DashboardWidget>().Where(w=>w!=widget))
                        {
                            var origin=dashboard.Settings.Position(other);
                            var size=DashboardSettings.Frame(other);
                            if(x<origin.X+size.Width&&x+frame.Width>origin.X&&y<origin.Y+size.Height&&y+frame.Height>origin.Y)
                                throw new ArgumentException("Choose a position clear of the other widgets.");
                        }
                        dashboard.Settings.Positions[widget]=new(x,y);
                        break;
                    case "reset": dashboard.Settings.Positions.Clear();break;
                    case "months": dashboard.ChangeRange(int.Parse(Arg(2),CultureInfo.InvariantCulture));return "OK";
                    case "connect": dashboard.Connect(Arg(2));return "OK";
                    case "disconnect": dashboard.Disconnect();return "OK";
                    case "refresh": dashboard.RefreshGitHub();return "OK";
                    default: throw new ArgumentException("Unknown dashboard command.");
                }
                dashboard.Settings.Save();await Reconcile();return "OK";
            case "import":{
                var item=await Imports.Add(Library,Arg(1),a.Contains("--trust-app"));return Json(item);}
            case "depth":{var item=await Task.Run(()=>Depth.Create(Library,Arg(1),a.ElementAtOrDefault(2)??Path.Combine(Files.Install,"Models","midas-small.onnx")));return Json(item);}
            case "export":Library.Export(Arg(1),Path.GetFullPath(Arg(2)));return "Exported";
            case "rename":{
                var id=Arg(1);var title=Arg(2).Trim();if(title.Length==0)throw new ArgumentException("Title required.");
                Files.Write(Path.Combine(Library.Folder(id),"manifest.json"),Library.Get(id) with{Title=title});return "Renamed";}
            case "remove":{
                var id=Arg(1);_=Library.Get(id);
                foreach(var k in outputs.Where(p=>p.Value.ItemId==id).Select(p=>p.Key).ToArray())await Drop(k);
                foreach(var map in new[]{s.Displays,s.SaverDisplays})foreach(var k in map.Where(p=>p.Value==id).Select(p=>p.Key).ToArray())map.Remove(k);
                if(s.Shared==id)s.Shared=null;s.Save();Directory.Delete(Library.Folder(id),true);await Reconcile();return "Removed";}
            case "library":{
                var dest=Path.GetFullPath(Arg(1));if(Directory.Exists(dest)&&Directory.EnumerateFileSystemEntries(dest).Any())throw new IOException("Choose an empty library folder.");
                var stage=dest+".new-"+Guid.NewGuid().ToString("N");
                try{Library.CopyTree(s.Library,stage);if(Directory.Exists(dest))Directory.Delete(dest);Directory.Move(stage,dest);}
                finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
                s.Library=dest;s.Save();await Rebuild();return dest;}
            case "random":case "apply":{
                var d=Display(a[0]=="random"?1:2);
                var list=Library.Items().ToArray();
                var choice=list.Where(x=>x.Id!=s.Assigned(d)).ToArray();if(choice.Length==0)choice=list;
                var id=a[0]=="random"?(choice.Length>0?choice[Random.Shared.Next(choice.Length)].Id:throw new InvalidOperationException("Library is empty.")):Arg(1);
                _=Library.Get(id);
                if(outputs.TryGetValue(d,out var existing)&&existing.ItemId==id)existing.NeedsDesktopPicture=true;
                if(s.Layout==Layout.PerDisplay)s.Displays[d]=id;else s.Shared=id;
                if(!saver&&parent==0)refresh=true;
                s.Save();await Reconcile();
                if(parent==0&&!saver)throw new InvalidOperationException("Assignment saved. Explorer's desktop wallpaper layer is unavailable in this session.");
                if(outputs.TryGetValue(d,out var result)&&(result.Error??result.DesktopPictureError) is string error)throw new InvalidOperationException(error);return id;}
            case "layout":{
                var next=Enum.Parse<Layout>(Arg(1),true);if(!Enum.IsDefined(next))throw new ArgumentException("Unknown layout.");
                s.Shared??=s.Displays.GetValueOrDefault(Name(Screen.PrimaryScreen!))??s.Displays.Values.FirstOrDefault();
                if(next==Layout.PerDisplay&&s.Shared!=null)foreach(var d in Screen.AllScreens)s.Displays.TryAdd(Name(d),s.Shared);
                s.Layout=next;break;}
            case "close":{
                if(a.ElementAtOrDefault(1)=="all"){s.Displays.Clear();s.Shared=null;}
                else if(s.Layout==Layout.PerDisplay)s.Displays.Remove(Display(1));else s.Shared=null;break;}
            case "reload":await Rebuild();return "Reloaded";
            case "pause":s.Paused=bool.Parse(Arg(1));break;
            case "volume":s.Volume=Math.Clamp(int.Parse(Arg(1)),0,100);foreach(var o in outputs.Values)o.Volume(Volume(o.DisplayId));break;
            case "seek":{
                var d=Display(2);var pos=double.Parse(Arg(1),CultureInfo.InvariantCulture);if(!double.IsFinite(pos)||pos<0)throw new ArgumentOutOfRangeException("seconds");
                var id=s.Assigned(d)??throw new InvalidOperationException("No wallpaper selected.");s.Positions[id+"@"+d]=pos;
                if(outputs.TryGetValue(d,out var o))await o.Seek(pos);break;}
            case "prop":{
                var d=Display(3);var id=s.Assigned(d)??throw new InvalidOperationException("No wallpaper selected.");
                var k=Library.Get(id).Controls?.SingleOrDefault(c=>c.Name==Arg(1))??throw new ArgumentException("Unknown control.");
                Library.ValidateValue(k,Arg(2));var key=id+"@"+d;
                if(!s.Properties.TryGetValue(key,out var v))s.Properties[key]=v=new();
                v[k.Name]=Arg(2);outputs.GetValueOrDefault(d)?.Property(k.Name,Arg(2));break;}
            case "capture":case "snapshot":{
                var d=Display(2);var o=outputs.GetValueOrDefault(d)??throw new InvalidOperationException("No wallpaper on display.");
                var path=Path.GetFullPath(Arg(1));await o.SaveCapture(path,Volume(d));
                if(a[0]=="snapshot"&&!Win.SystemParametersInfo(20,0,path,3))throw new IOException("Windows could not set the desktop picture.");return path;}
            case "set":SetOption(Arg(1),Arg(2));break;
            case "startup":{
                using var run=Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if(bool.Parse(Arg(1)))run.SetValue("Stillwall","\""+Bus.Exe("Stillwall.Host")+"\"");else run.DeleteValue("Stillwall",false);return "Updated startup";}
            case "screensaver":{
                switch(Arg(1)){
                    case "register":
                        using(var desk=Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop")){
                            desk.SetValue("SCRNSAVE.EXE",Path.Combine(Files.Install,"Stillwall.scr"));
                            desk.SetValue("ScreenSaveActive","1");
                        }
                        return "Stillwall is selected as the Windows screensaver.";
                    case "select":var id=Arg(2);_=Library.Get(id);s.SaverDisplays[Display(3)]=id;break;
                    case "start":case "preview":
                        if(!Screen.AllScreens.Any(d=>s.SaverDisplays.ContainsKey(Name(d))||s.Assigned(Name(d))!=null))throw new InvalidOperationException("Select a screensaver wallpaper first.");
                        preview=a[1]=="preview"?(nint)long.Parse(Arg(2)):0;
                        if(a[1]=="preview"&&(preview==0||!Win.IsWindow(preview)))throw new InvalidDataException("Invalid preview window.");
                        saverFinished??=new(TaskCreationOptions.RunContinuationsAsynchronously);
                        events.ObservePreview(preview);saver=true;saverStart=Environment.TickCount64;events.SavingScreen=preview==0;events.ListenSaverKeyboard(preview==0);break;
                    case "stop":case "dismiss":
                        bool lockNow=a[1]=="dismiss"&&s.LockOnResume&&preview==0&&Environment.TickCount64-saverStart>5000;
                        EndSaver();
                        if(lockNow)Win.LockWorkStation();break;
                    default:throw new ArgumentException("Unknown screensaver command.");
                }refresh=true;break;}
            case "exit":
                if(exiting)return "Stopped";
                exiting=true;
                tray.Visible=false;
                // Native decoders can still be unwinding. Exiting the host releases
                // any in-process resources and ends the job that owns external players.
                var stopping=Task.WhenAll(outputs.Values.Select(o=>o.StopPlayer(false)));
                if(await Task.WhenAny(stopping,Task.Delay(400))==stopping)await stopping;
                return "Stopped";
            default:throw new ArgumentException("Unknown command. Run wallctl help.");
        }
        s.Save();await Reconcile();return "OK";
    }
    static string ExistingFolder(string path)
    {
        string folder=Path.GetFullPath(path);
        return Directory.Exists(folder)?folder:throw new DirectoryNotFoundException("Choose an existing folder.");
    }
    void SetOption(string key,string value)
    {
        string Pick(params string[] valid)=>valid.Contains(value)?value:throw new ArgumentException("Choose "+string.Join(", ",valid));
        switch(key.ToLowerInvariant()){
            case "coverage":int t=int.Parse(value);s.Coverage=t is >=1 and <=100?t:throw new ArgumentOutOfRangeException("coverage");break;
            case "audiodevice":s.AudioDevice=value;break;
            case "audiodisplay":s.AudioDisplay=value;foreach(var o in outputs.Values)o.Volume(Volume(o.DisplayId));break;
            case "hardwaredecode":s.HardwareDecode=bool.Parse(value);break;
            case "hdr":s.Hdr=bool.Parse(value);break;
            case "videofilter":s.VideoFilter=value;break;
            case "videoplayer":s.VideoPlayer=Pick("mpv","vlc");break;
            case "webplayer":s.WebPlayer=Pick("webview2","cef");break;
            case "fit":s.Fit=Pick("cover","contain","stretch");break;
            case "remote":s.RemotePause=bool.Parse(value);break;
            case "battery":s.OnBatteryPause=bool.Parse(value);break;
            case "pausealldisplays":s.PauseAllDisplays=bool.Parse(value);break;
            case "desktoponlyaudio":s.DesktopOnlyAudio=bool.Parse(value);break;
            case "tray":s.TrayVisible=bool.Parse(value);tray.Visible=s.TrayVisible;break;
            case "savervolume":s.SaverVolume=Math.Clamp(int.Parse(value),0,100);break;
            case "saverfade":s.SaverFade=bool.Parse(value);break;
            case "foreground":s.ForegroundPause=bool.Parse(value);break;
            case "game":s.GamePause=bool.Parse(value);break;
            case "pauseapps":s.PauseApps=value.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);break;
            case "input":s.Input=bool.Parse(value);break;
            case "keyboard":s.Keyboard=bool.Parse(value);break;
            case "reducedmotion":s.ReducedMotion=bool.Parse(value);break;
            case "lockonresume":s.LockOnResume=bool.Parse(value);break;
            case "theme":s.Theme=Pick("system","light","dark");break;
            case "language":s.Language=Pick("en","hi");break;
            case "taskbar":var style=Pick("system","clear","blur");Taskbar.Apply(style);s.Taskbar=style;break;
            default:throw new ArgumentException("Unknown setting: "+key);
        }
    }
}

