// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace BlackTea;

static class PictureTransfer
{
    // Stable picture controls only. Never copy paths, title IDs, device choices,
    // experimental toggles, keyboard bindings or arbitrary INI lines.
    internal static readonly Option[] Fields=Profile.Catalog.Where(o=>o.Group=="Picture" &&
        o.Key is "texture_detail" or "draw_scale" or "crowd_density" or "traffic_density" or
            "depth_of_field" or "first_person" or "first_person_fov" or "vignette" or
            "aim_vignette" or "dark_edges" or "heat_haze" or "motion_blur" or "motion_blur_limit" or
            "motion_blur_scale" or "rain_fix" or "gamma" or "upscaler_sharpener" or "upscaler_sharpening").ToArray();

    internal static Dictionary<string,string> Valid(Dictionary<string,string> source)=>
        Fields.Where(o=>source.TryGetValue(o.Key,out var value) && o.Values.Contains(value))
              .ToDictionary(o=>o.Key,o=>source[o.Key]);

    internal static Dictionary<string,string> Load(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length>1024*1024)throw new InvalidDataException("Choose a settings file under 1 MiB.");
        using var reader=new StreamReader(stream);
        var values=Valid(Profile.Parse(reader.ReadToEnd()));
        if(values.Count==0)throw new InvalidDataException("No supported picture values were found. Automatic and experimental settings are skipped.");
        return values;
    }

    internal static Dictionary<string,string> Current(Preferences settings,Gpu gpu,string home)
    {
        var current=Profile.Read(Profile.SettingPath(settings,home));
        foreach(var pair in Profile.Values(settings,gpu))current[pair.Key]=pair.Value;
        return Valid(current);
    }

    internal static Preferences Apply(Preferences original,Dictionary<string,string> chosen)
    {
        var result=original;
        foreach(var (key,value) in Valid(chosen))result=Profile.WithValue(result,key,value);
        return result;
    }

    internal static string Export(Dictionary<string,string> current)=>
        "; BLACK-TEA picture profile 1\r\n[picture]\r\n"+
        string.Concat(Valid(current).Select(v=>$"{v.Key} = {v.Value}\r\n"));
}

public partial class MainWindow
{
    Dictionary<string,string>? incoming;
    Preferences? beforeTransfer,afterTransfer;
    void ChoosePicture()
    {
        var picker=new OpenFileDialog{Title="Preview picture settings",Filter="Picture settings|*.ini;*.btlook"};
        if(Saves.Locate(prefs.Source) is string folder && Directory.GetParent(folder) is { } parent)
            picker.InitialDirectory=parent.FullName;
        if(picker.ShowDialog(this)!=true)return;
        PreviewPicture(picker.FileName);
    }

    const string PreviewStatus="Preview only. Select the settings you want to carry over.";
    string priorStatus="";
    void CancelPicture()
    {
        incoming=null;
        if(Status.Text==PreviewStatus) Status.Text=priorStatus;
    }

    internal void PreviewPicture(string file)
    {
        incoming=PictureTransfer.Load(file);
        ShowPage(14);
        if(Status.Text!=PreviewStatus) priorStatus=Status.Text;
        Status.Text=PreviewStatus;
    }

    void ExportPicture()
    {
        var dialog=new SaveFileDialog{Title="Share picture settings",Filter="BLACK-TEA picture profile|*.btlook",
            FileName="My picture.btlook",DefaultExt=".btlook"};
        if(dialog.ShowDialog(this)!=true)return;
        if(!string.Equals(Path.GetExtension(dialog.FileName),".btlook",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Use the .btlook extension.");
        string text=PictureTransfer.Export(PictureTransfer.Current(prefs,gpu,configHome));
        File.WriteAllText(dialog.FileName,text,new UTF8Encoding(false));
        Status.Text="Picture profile exported without paths, hardware data or saved games.";
    }

    void TransferRows()
    {
        if(beforeTransfer!=null && ReferenceEquals(afterTransfer,prefs))
            ButtonRow("Last transfer","Restore the previous choices before editing other settings or playing.","Undo transfer",()=>{
                CheckIdle();
                Set(beforeTransfer);
                beforeTransfer=afterTransfer=null;
                BuildSettings();
                Status.Text="Previous picture settings restored.";
            });
        ButtonRow("Import picture settings","Preview a VODKA settings.ini or BLACK-TEA .btlook file. The source stays untouched.","Choose file",ChoosePicture);
        if(incoming==null)
        {
            ButtonRow("Share your picture profile","Export explicit world, camera, sharpening and effect choices without personal data.","Export profile",ExportPicture);
            ButtonRow("What comes across",$"{PictureTransfer.Fields.Length} supported options. Automatic values, experimental settings, resolution and device features are skipped.","View controls",()=>ShowPage(6));
            ButtonRow("Save games and shaders","Import saves with verification or choose a read-only shader cache on the Launch page.","Go to Launch",()=>ShowPage(0));
            return;
        }
        var current=PictureTransfer.Current(prefs,gpu,configHome);
        var changes=PictureTransfer.Fields.Where(o=>incoming.TryGetValue(o.Key,out var next) && current.GetValueOrDefault(o.Key)!=next).ToArray();
        var chosen=new Dictionary<string,string>();
        var apply=new Button{Content="Apply selected",Foreground=Gold,IsEnabled=false};
        apply.Click+=(_,_)=>Guard(()=>{
            if(chosen.Count==0 || !Confirm($"Apply {chosen.Count} picture settings to BLACK-TEA on next launch?"))return;
            CheckIdle();
            beforeTransfer=prefs;
            incoming=null;
            Filter.Clear();
            Set(PictureTransfer.Apply(prefs,chosen));
            afterTransfer=prefs;
            BuildSettings();
            RenderSection();
            Status.Text=$"Saved {chosen.Count} picture settings. You can undo this transfer now.";
        });
        AddRow($"{changes.Length} changes available",(incoming.Count-changes.Length==1?"1 matching value. ":(incoming.Count-changes.Length)+" matching values. ")+"Only checked changes will be saved.",apply);
        ButtonRow("Leave preview","Discard the selection without changing your settings.","Cancel preview",()=>{CancelPicture();ShowPage(14);});
        foreach(var field in changes)
        {
            string key=field.Key, next=incoming[key];
            var choice=new CheckBox{Content="Import   ·   "+next};
            choice.Click+=(_,_)=>{
                if(choice.IsChecked==true)chosen[key]=next;else chosen.Remove(key);
                apply.Content=$"Apply selected ({chosen.Count})";
                apply.IsEnabled=chosen.Count>0;
            };
            AddRow(field.Label,$"Current   {current.GetValueOrDefault(key,"Game default")}     →     {next}",choice,field.Timing);
        }
    }
}
