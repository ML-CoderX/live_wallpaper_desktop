using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using System.Diagnostics;
using System.Text.Json;
using WinRT.Interop;

namespace Stillwall.Studio;

static class Program
{
    [STAThread] static void Main()
    {
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>Log(e.ExceptionObject.ToString()!);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(unused=>{
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            try { _ = new StudioApp(); } catch(Exception e){Log(e.ToString());throw;}
        });
    }
    public static void Log(string message){Directory.CreateDirectory(Files.Home);File.AppendAllText(Path.Combine(Files.Home,"studio.log"),message+Environment.NewLine);}
}
public partial class StudioApp:Application
{
    Window? window;
    public StudioApp(){UnhandledException+=(_,e)=>Program.Log(e.Exception.ToString());InitializeComponent();}
    protected override void OnLaunched(LaunchActivatedEventArgs args){try{window=new StudioWindow();window.Activate();}catch(Exception e){Program.Log(e.ToString());throw;}}
}
sealed class StudioWindow:Window
{
    readonly NavigationView nav=new(){IsBackButtonVisible=NavigationViewBackButtonVisible.Collapsed,IsBackEnabled=false,IsSettingsVisible=false,
        PaneDisplayMode=NavigationViewPaneDisplayMode.LeftCompact,OpenPaneLength=190,PaneTitle="Stillwall"};
    readonly StackPanel body=new(){Spacing=18,Padding=new Thickness(30,24,30,32)};
    readonly InfoBar notice=new(){IsClosable=true};
    readonly StackPanel page=new(){Spacing=16};
    Settings state=new(); Item[] items=[]; string display="primary",current="Library";
    JsonElement[] monitors=[]; bool loading;
    string T(string en,string hi)=>state.Language=="hi"?hi:en;
    public StudioWindow()
    {
        Title="Stillwall";AppWindow.Resize(new SizeInt32(1040,740));
        Content=nav;body.Children.Add(notice);body.Children.Add(page);nav.Content=new ScrollViewer{Content=body};
        foreach(var (name,glyph) in new[]{("Library",Symbol.Library),("Displays",Symbol.View),("Playback",Symbol.Play),("Screensaver",Symbol.FullScreen),("Settings",Symbol.Setting)}){
            nav.MenuItems.Add(new NavigationViewItem{Content=name,Tag=name,Icon=new SymbolIcon(glyph)});
        }
        nav.ItemInvoked+=async(_,e)=>{if(e.InvokedItemContainer?.Tag is string tag){current=tag;await Safe(Refresh);}};
        nav.SelectedItem=nav.MenuItems[0];
        nav.Loaded+=async(_,_)=>await Safe(Refresh);
        nav.AllowDrop=true;
        nav.DragOver+=(_,e)=>{if(e.DataView.Contains(StandardDataFormats.StorageItems))e.AcceptedOperation=DataPackageOperation.Copy;};
        nav.Drop+=async(_,e)=>await Safe(async()=>{foreach(var file in await e.DataView.GetStorageItemsAsync())await Import(file.Path);await Refresh();});
    }
    async Task Safe(Func<Task> action){try{await action();}catch(Exception e){Show(e.GetBaseException().Message,true);}}
    void Show(string msg,bool error=false){notice.Message=msg;notice.Severity=error?InfoBarSeverity.Error:InfoBarSeverity.Success;notice.IsOpen=true;}
    static async Task<string> Call(params string[] args){var r=await Bus.Call(args);if(!r.Ok)throw new InvalidOperationException(r.Message);return r.Message;}
    async Task Change(params string[] args){await Call(args);await Refresh();}
    async Task Refresh()
    {
        if(loading)return;loading=true;
        try{
            state=JsonSerializer.Deserialize<Settings>(await Call("settings"),Files.Json)!;
            items=JsonSerializer.Deserialize<Item[]>(await Call("list"),Files.Json)??[];
            monitors=JsonSerializer.Deserialize<JsonElement[]>(await Call("displays"))??[];
            nav.RequestedTheme=state.Theme switch{"light"=>ElementTheme.Light,"dark"=>ElementTheme.Dark,_=>ElementTheme.Default};
            var labels=new[]{T("Library","संग्रह"),T("Displays","डिस्प्ले"),T("Playback","प्लेबैक"),T("Screensaver","स्क्रीनसेवर"),T("Settings","सेटिंग्स")};
            for(int i=0;i<labels.Length;i++)((NavigationViewItem)nav.MenuItems[i]).Content=labels[i];
            page.Children.Clear();page.Children.Add(new TextBlock{Text=current=="Library"?T("Wallpaper library","वॉलपेपर संग्रह"):labels[Array.IndexOf(new[]{"Library","Displays","Playback","Screensaver","Settings"},current)],
                Style=(Style)Application.Current.Resources["TitleTextBlockStyle"]});
            if(current=="Library")LibraryPage();
            else if(current=="Displays")await DisplaysPage();
            else if(current=="Playback")PlaybackPage();
            else if(current=="Screensaver")SaverPage();
            else await SettingsPage();
        }finally{loading=false;}
    }
    Button Button(string label,Func<Task> fn,bool accent=false)
    {
        var b=new Button{Content=label};if(accent)b.Style=(Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click+=async(_,_)=>await Safe(fn);return b;
    }
    static StackPanel Row(params UIElement[] nodes){var p=new StackPanel{Orientation=Orientation.Horizontal,Spacing=8};foreach(var n in nodes)p.Children.Add(n);return p;}
    static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap};
    static StackPanel Group(string name){var p=new StackPanel{Spacing=8};p.Children.Add(new TextBlock{Text=name,Style=(Style)Application.Current.Resources["SubtitleTextBlockStyle"]});return p;}
    async Task<string?> Prompt(string title,string initial="",string placeholder="")
    {
        var t=new TextBox{Text=initial,PlaceholderText=placeholder,MinWidth=300};
        var d=new ContentDialog{Title=title,Content=t,PrimaryButtonText=T("Save","सहेजें"),CloseButtonText=T("Cancel","रद्द करें"),XamlRoot=nav.XamlRoot};
        return await d.ShowAsync()==ContentDialogResult.Primary?t.Text:null;
    }
    async Task<bool> Confirm(string title,string msg)
    {
        var d=new ContentDialog{Title=title,Content=Label(msg),PrimaryButtonText=T("Continue","जारी रखें"),CloseButtonText=T("Cancel","रद्द करें"),XamlRoot=nav.XamlRoot};
        return await d.ShowAsync()==ContentDialogResult.Primary;
    }
    void Init(object picker)=>InitializeWithWindow.Initialize(picker,WindowNative.GetWindowHandle(this));
    sealed record DialogOwner(nint Handle):System.Windows.Forms.IWin32Window;
    Task<string[]> PickMedia(bool videoOnly)
    {
        string videos=string.Join(";",Library.VideoExtensions.Select(ext=>"*"+ext));
        string supported=videos+";*.wallpack;*.jpg;*.jpeg;*.bmp;*.png;*.html;*.htm;*.exe";
        var title=videoOnly?T("Set video wallpaper","वीडियो वॉलपेपर लगाएँ"):T("Import files","फ़ाइलें जोड़ें");
        var owner=new DialogOwner(WindowNative.GetWindowHandle(this));
        var selection=new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Give the shell picker its own STA message pump while WinUI handles activation and accessibility.
        var thread=new Thread(()=>{
            try{
                using var picker=new System.Windows.Forms.OpenFileDialog{
                    Title=title,Filter=videoOnly?$"Video files|{videos}":$"Wallpaper files|{supported}|Video files|{videos}|All files|*.*",
                    Multiselect=!videoOnly,RestoreDirectory=true,CheckFileExists=true
                };
                selection.SetResult(picker.ShowDialog(owner)==System.Windows.Forms.DialogResult.OK?picker.FileNames:[]);
            }catch(Exception e){selection.SetException(e);}
        }){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return selection.Task;
    }
    async Task<string?> Folder(){var p=new FolderPicker();p.FileTypeFilter.Add("*");Init(p);return (await p.PickSingleFolderAsync())?.Path;}
    async Task<string[]> Pick(bool multiple,params string[] extensions)
    {
        var p=new FileOpenPicker();foreach(var e in extensions)p.FileTypeFilter.Add(e);Init(p);
        if(multiple)return (await p.PickMultipleFilesAsync()).Select(x=>x.Path).ToArray();
        var f=await p.PickSingleFileAsync();return f==null?[]:[f.Path];
    }
    async Task<string?> Save(string name,string ext)
    {
        var p=new FileSavePicker{SuggestedFileName=name};p.FileTypeChoices.Add(ext,new List<string>{ext});Init(p);
        return (await p.PickSaveFileAsync())?.Path;
    }
    async Task<Item?> Import(string path)
    {
        string json;
        try{json=await Call("import",path);}
        catch(InvalidOperationException ex) when(ex.Message.Contains("trusted-app")){
            if(!await Confirm("Import application wallpaper?","Applying this wallpaper launches the Windows program included in the selected project."))return null;
            json=await Call("import",path,"--trust-app");
        }
        return JsonSerializer.Deserialize<Item>(json,Files.Json);
    }
    async Task Apply(Item item,string target)
    {
        await Call("apply",item.Id,target);
        var monitor=monitors.First(m=>target=="primary"?m.GetProperty("primary").GetBoolean():m.GetProperty("number").GetInt32().ToString()==target);
        using var status=JsonDocument.Parse(await Call("status"));
        var output=status.RootElement.GetProperty("outputs").EnumerateArray().FirstOrDefault(o=>
            o.GetProperty("displayId").GetString()==monitor.GetProperty("id").GetString()&&o.GetProperty("itemId").GetString()==item.Id);
        if(output.ValueKind!=JsonValueKind.Object)throw new InvalidOperationException("Assignment saved. The selected wallpaper is not currently on this display.");
        if(output.GetProperty("error").GetString() is string error)throw new InvalidOperationException(error);
        var reason=output.GetProperty("reason").GetString();
        string result=output.GetProperty("live").GetBoolean()?T("Playing","चल रहा है"):
            reason=="visible"?T("Showing picture","चित्र दिख रहा है"):T("Showing still","स्थिर चित्र")+" ("+reason+")";
        Show(item.Pack.Title+" · "+result);
    }
    ComboBox Choice(string header,IEnumerable<string> options,string? currentValue,Func<string,Task> changed)
    {
        var c=new ComboBox{Header=header,MinWidth=200,ItemsSource=options.ToList(),SelectedItem=currentValue};
        c.SelectionChanged+=async(_,_)=>{if(c.SelectedItem is string v)await Safe(()=>changed(v));};return c;
    }
    ComboBox DisplayPicker()
    {
        var choices=monitors.Select(d=>d.GetProperty("number").GetInt32().ToString()).Prepend("primary").ToArray();
        return Choice(T("Display","डिस्प्ले"),choices,display,v=>{display=v;return Task.CompletedTask;});
    }
    void LibraryPage()
    {
        var video=Button(T("Set video wallpaper","वीडियो वॉलपेपर लगाएँ"),async()=>{
            var target=display;
            if((await PickMedia(true)).FirstOrDefault() is not string path)return;
            Show(T("Importing video…","वीडियो जोड़ा जा रहा है…"));
            if(await Import(path) is not Item item)return;
            await Refresh();await Apply(item,target);
        },true);
        var add=Button(T("Import files","फ़ाइलें जोड़ें"),async()=>{
            int count=0;
            try{foreach(var path in await PickMedia(false))if(await Import(path)!=null)count++;}
            finally{if(count>0)await Refresh();}
            if(count>0)Show(T("Added to the library. Choose Apply to use a wallpaper.","संग्रह में जोड़ा गया। वॉलपेपर लगाने के लिए लागू करें चुनें।"));
        });
        var folder=Button(T("Project folder","प्रोजेक्ट फ़ोल्डर"),async()=>{if(await Folder() is string p){await Import(p);await Refresh();}});
        var url=Button(T("Web address","वेब पता"),async()=>{if(await Prompt("Wallpaper URL","","https://") is string p){await Import(p);await Refresh();}});
        var depth=Button(T("Create depth wallpaper","डेप्थ वॉलपेपर बनाएँ"),async()=>{
            var pic=(await Pick(false,".jpg",".png",".jpeg")).FirstOrDefault();if(pic==null)return;
            await Call("depth",pic);await Refresh();
        });page.Children.Add(Row(DisplayPicker(),video));page.Children.Add(Row(add,folder,url,depth));
        var grid=new GridView{SelectionMode=ListViewSelectionMode.None,IsItemClickEnabled=false,HorizontalAlignment=HorizontalAlignment.Stretch};
        foreach(var item in items){
            var title=item.Pack.Titles?.GetValueOrDefault(state.Language)??item.Pack.Title;
            var card=new StackPanel{Width=234,Margin=new Thickness(4),Spacing=7};
            var image=new Image{Width=234,Height=128,Stretch=Stretch.UniformToFill};
            if(item.Pack.Preview is string src)image.Source=new BitmapImage(new Uri(Path.Combine(state.Library,item.Id,src)));
            var border=new Border{CornerRadius=new CornerRadius(7),Child=image,Background=new SolidColorBrush(Microsoft.UI.Colors.DarkSlateGray)};
            card.Children.Add(border);card.Children.Add(new TextBlock{Text=title,TextTrimming=TextTrimming.CharacterEllipsis,Style=(Style)Application.Current.Resources["BodyStrongTextBlockStyle"]});
            var more=new Button{Content="•••"};var menu=new MenuFlyout();
            void Action(string text,Func<Task> cb){var m=new MenuFlyoutItem{Text=text};m.Click+=async(_,_)=>await Safe(cb);menu.Items.Add(m);}
            Action("Preview",async()=>{if(item.Pack.Preview==null){Show("No package preview supplied.");return;}var img=new Image{MaxWidth=640,MaxHeight=410,Source=new BitmapImage(new Uri(Path.Combine(state.Library,item.Id,item.Pack.Preview)))};
                await new ContentDialog{Title=title,Content=img,CloseButtonText="Close",XamlRoot=nav.XamlRoot}.ShowAsync();});
            Action("Customize",()=>Customize(item));
            Action("Rename",async()=>{if(await Prompt("Wallpaper title",title) is string v)await Change("rename",item.Id,v);});
            Action("Export",async()=>{if(await Save(title,".wallpack") is string p)await Call("export",item.Id,p);});
            Action("Use as screensaver",()=>Change("screensaver","select",item.Id,display));
            Action("Remove",async()=>{if(await Confirm("Remove wallpaper?",title))await Change("remove",item.Id);});
            more.Flyout=menu;card.Children.Add(Row(Button(T("Apply","लागू करें"),()=>Apply(item,display)),more));
            grid.Items.Add(card);
        }
        page.Children.Add(grid);
    }
    async Task Customize(Item item)
    {
        if(item.Pack.Controls is not {Length:>0} knobs){Show("This wallpaper has no custom controls.");return;}
        await Call("apply",item.Id,display);
        string key=monitors.First(d=>display=="primary"?d.GetProperty("primary").GetBoolean():d.GetProperty("number").GetInt32().ToString()==display).GetProperty("id").GetString()!;
        var values=state.Properties.GetValueOrDefault(item.Id+"@"+key)??new();
        var panel=new StackPanel{Spacing=10};var read=new Dictionary<string,Func<string>>();
        foreach(var k in knobs){
            var v=values.GetValueOrDefault(k.Name,k.Default);
            if(k.Type=="choice"){var c=new ComboBox{Header=k.Name,ItemsSource=k.Options,SelectedItem=v};panel.Children.Add(c);read[k.Name]=()=>c.SelectedItem.ToString()!;}
            else if(k.Type=="toggle"){var c=new ToggleSwitch{Header=k.Name,IsOn=bool.Parse(v)};panel.Children.Add(c);read[k.Name]=()=>c.IsOn.ToString();}
            else{var c=new TextBox{Header=k.Name,Text=v};panel.Children.Add(c);read[k.Name]=()=>c.Text;}
        }
        var d=new ContentDialog{Title=item.Pack.Title,Content=panel,PrimaryButtonText="Apply",CloseButtonText="Cancel",XamlRoot=nav.XamlRoot};
        if(await d.ShowAsync()==ContentDialogResult.Primary)foreach(var k in knobs)await Call("prop",k.Name,read[k.Name](),display);
    }
    async Task DisplaysPage()
    {
        page.Children.Add(DisplayPicker());page.Children.Add(Choice("Layout",Enum.GetNames<Layout>(),state.Layout.ToString(),v=>Change("layout",v)));
        page.Children.Add(Row(Button("Random wallpaper",()=>Change("random",display)),Button("Clear display",()=>Change("close",display)),
            Button("Capture frame",async()=>{if(await Save("Stillwall frame",".png") is string p)await Call("capture",p,display);})));
        var status=JsonDocument.Parse(await Call("status")).RootElement;
        foreach(var o in status.GetProperty("outputs").EnumerateArray()){page.Children.Add(Label(o.GetProperty("displayId").GetString()+"   ·   "+o.GetProperty("reason").GetString()));}
    }
    void Toggle(string title,bool value,Func<bool,Task> update)
    {
        var t=new ToggleSwitch{Header=title,IsOn=value};t.Toggled+=async(_,_)=>await Safe(()=>update(t.IsOn));page.Children.Add(t);
    }
    void PlaybackPage()
    {
        Toggle("Pause wallpapers",state.Paused,v=>Change("pause",v.ToString()));
        var t=new NumberBox{Header="Pause when display coverage reaches (%)",Minimum=1,Maximum=100,Value=state.Coverage,Width=285,HorizontalAlignment=HorizontalAlignment.Left};
        page.Children.Add(Row(t,Button("Save threshold",()=>Change("set","coverage",((int)t.Value).ToString()))));
        var vol=new NumberBox{Header="Volume",Minimum=0,Maximum=100,Value=state.Volume,Width=180};page.Children.Add(Row(vol,Button("Save volume",()=>Change("volume",((int)vol.Value).ToString()))));
        Toggle("Pause for foreground apps",state.ForegroundPause,v=>Change("set","foreground",v.ToString()));
        Toggle("Pause for games",state.GamePause,v=>Change("set","game",v.ToString()));
        Toggle("Pause on battery power",state.OnBatteryPause,v=>Change("set","battery",v.ToString()));
        Toggle("Pause all displays when one is covered",state.PauseAllDisplays,v=>Change("set","pausealldisplays",v.ToString()));
        Toggle("Pause during remote sessions",state.RemotePause,v=>Change("set","remote",v.ToString()));
        page.Children.Add(Button("Application pause rules",async()=>{if(await Prompt("Process names, separated by commas",string.Join(",",state.PauseApps)) is string v)await Change("set","pauseapps",v);}));
        page.Children.Add(Label("Energy Saver pauses wallpaper playback on battery. While plugged in or charging, playback follows the other rules, including display sleep and session lock."));
    }
    void SaverPage()
    {
        page.Children.Add(DisplayPicker());page.Children.Add(Choice("Wallpaper",items.Select(i=>i.Pack.Title),null,v=>Change("screensaver","select",items.First(i=>i.Pack.Title==v).Id,display)));
        Toggle("Lock on resume",state.LockOnResume,v=>Change("set","lockonresume",v.ToString()));
        Toggle("Fade in",state.SaverFade,v=>Change("set","saverfade",v.ToString()));
        var level=new NumberBox{Header="Screensaver volume",Minimum=0,Maximum=100,Value=state.SaverVolume,Width=180};
        page.Children.Add(Row(level,Button("Save",()=>Change("set","savervolume",((int)level.Value).ToString()))));
        page.Children.Add(Row(Button("Start screensaver",()=>Change("screensaver","start")),Button("Use for Windows idle",()=>Change("screensaver","register")),Button("Windows screensaver settings",()=>{
            Process.Start(new ProcessStartInfo("control.exe","desk.cpl,,@screensaver"){UseShellExecute=true});return Task.CompletedTask;})));
    }
    async Task SettingsPage()
    {
        page.Children.Add(Row(Choice("Appearance",["system","light","dark"],state.Theme,v=>Change("set","theme",v)),
            Choice("Language",["en","hi"],state.Language,v=>Change("set","language",v))));
        page.Children.Add(Row(Choice("Video player",["mpv","vlc"],state.VideoPlayer,v=>Change("set","videoplayer",v)),
            Choice("Web player",["webview2","cef"],state.WebPlayer,v=>Change("set","webplayer",v))));
        page.Children.Add(Row(Choice("Picture fit",["cover","contain","stretch"],state.Fit,v=>Change("set","fit",v)),
            Choice("Taskbar",["system","clear","blur"],state.Taskbar,v=>Change("set","taskbar",v))));
        Toggle("Hardware video decoding",state.HardwareDecode,v=>Change("set","hardwaredecode",v.ToString()));
        Toggle("HDR output",state.Hdr,v=>Change("set","hdr",v.ToString()));
        Toggle("Show tray icon",state.TrayVisible,v=>Change("set","tray",v.ToString()));
        Toggle("Sound only while using the desktop",state.DesktopOnlyAudio,v=>Change("set","desktoponlyaudio",v.ToString()));
        var outputs=new Dictionary<string,string>{{"Primary display","primary"},{"All displays","all"},{"Muted","none"}};
        foreach(var d in monitors)outputs["Display "+d.GetProperty("number")]=d.GetProperty("id").GetString()!;
        page.Children.Add(Choice("Wallpaper sound",outputs.Keys,outputs.FirstOrDefault(x=>x.Value==state.AudioDisplay).Key,v=>Change("set","audiodisplay",outputs[v])));
        var endpoints=new Dictionary<string,string>{{"System default","default"}};
        foreach(var d in JsonSerializer.Deserialize<JsonElement[]>(await Call("devices"))??[])
            endpoints[d.GetProperty("name").GetString()!]=d.GetProperty("id").GetString()!;
        page.Children.Add(Choice("Visualizer audio source",endpoints.Keys,endpoints.FirstOrDefault(x=>x.Value==state.AudioDevice).Key,v=>Change("set","audiodevice",endpoints[v])));
        page.Children.Add(Button("Video filters",async()=>{if(await Prompt("mpv video filter chain",state.VideoFilter) is string v)await Change("set","videofilter",v);}));
        Toggle("Desktop interaction",state.Input,v=>Change("set","input",v.ToString()));
        Toggle("Keyboard interaction while the desktop has focus",state.Keyboard,v=>Change("set","keyboard",v.ToString()));
        Toggle("Reduced motion",state.ReducedMotion,v=>Change("set","reducedmotion",v.ToString()));
        page.Children.Add(Row(Button("Enable startup",()=>Change("startup","true")),Button("Disable startup",()=>Change("startup","false")),
            Button("Move library",async()=>{if(await Folder() is string dest)await Change("library",dest);})));
        page.Children.Add(Button("Diagnostics",async()=>{await new ContentDialog{Title="Desktop diagnostics",Content=new ScrollViewer{Content=new TextBox{Text=await Call("status"),IsReadOnly=true,TextWrapping=TextWrapping.Wrap}},CloseButtonText="Close",XamlRoot=nav.XamlRoot}.ShowAsync();}));
    }
}

