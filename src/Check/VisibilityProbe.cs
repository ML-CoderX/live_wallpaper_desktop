using System.Reflection;
namespace Stillwall.Check;

static class VisibilityProbe
{
    public static async Task Run(Form window,string install,string output)
    {
        // Exercise the exact window enumerator in the shipped host DLL on real HWNDs.
        var assembly=Assembly.LoadFrom(Path.Combine(install,"Stillwall.Host.dll"));
        var enumerate=assembly.GetType("Stillwall.Host.Win",true)!.GetMethod("Windows",BindingFlags.Static|BindingFlags.Public)!;
        var working=Screen.PrimaryScreen!.WorkingArea;
        window.FormBorderStyle=FormBorderStyle.None;
        window.TopMost=true;
        window.Bounds=new(working.Left+51,working.Top+93,307,199);
        var bounds=window.Bounds;
        var expected=new Box(bounds.Left,bounds.Top,bounds.Width,bounds.Height);
        bool Counted()=>((IEnumerable<Box>)enumerate.Invoke(null,null)!).Contains(expected);
        var results=new Dictionary<string,bool>();
        await Task.Delay(200);
        results["opaque window contributes to coverage"]=Counted();
        window.Opacity=.5;
        await Task.Delay(180);
        results["translucent overlay leaves wallpaper visible"]=!Counted();
        window.Opacity=1;
        await Task.Delay(180);
        results["opaque again restores coverage"]=Counted();
        window.WindowState=FormWindowState.Minimized;
        await Task.Delay(250);
        results["minimized window is ignored"]=!Counted();
        window.WindowState=FormWindowState.Normal;
        window.Bounds=bounds;
        await Task.Delay(180);
        bool consistent=true;
        for(int i=0;i<6;i++){
            window.Opacity=i%2==0?.45:1;
            await Task.Delay(90);
            consistent&=Counted()==(i%2!=0);
        }
        results["six rapid opaque and translucent transitions"]=consistent;
        Directory.CreateDirectory(output);
        Files.Write(Path.Combine(output,"visibility.json"),results);
        foreach(var pair in results)Console.WriteLine($"{pair.Key}: {pair.Value}");
        if(results.ContainsValue(false))throw new InvalidOperationException("Window coverage probe failed.");
    }
}
