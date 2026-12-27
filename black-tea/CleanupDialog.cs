// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BlackTea;

public partial class MainWindow
{
    void Cleanup_Click(object sender, RoutedEventArgs e) => Guard(ManageCache);
    void ManageCache()
    {
        if (busy) return;
        CheckIdle();
        Block(true);
        try { new CleanupDialog(this, ShaderCleanup.Sources(prefs, configHome)).ShowDialog(); }
        finally { Block(false); }
    }
}

internal sealed class CleanupDialog : Window
{
    readonly List<ShaderCleanup.Location> sources;
    readonly List<(CheckBox Check, TextBlock Detail, ShaderCleanup.Snapshot Scan)> rows = new();
    readonly StackPanel list = new();
    readonly ComboBox age = new() { Width=185, HorizontalAlignment=HorizontalAlignment.Right };
    readonly TextBlock summary = new() { FontSize=17, FontWeight=FontWeights.SemiBold, TextWrapping=TextWrapping.Wrap };
    readonly TextBlock note = new() { TextWrapping=TextWrapping.Wrap, Foreground=Brushes.LightGray, Margin=new(0,8,0,14) };
    readonly ProgressBar bar = new() { Height=4, Foreground=Brushes.IndianRed, Background=Brushes.DimGray, Margin=new(0,10,0,12) };
    readonly Button close = new() { Content="Close", MinWidth=96 };
    readonly Button remove = new() { Content="Clear selected", Background=new SolidColorBrush(Color.FromRgb(171,32,43)), Margin=new(12,0,0,0) };
    readonly DateTime now = DateTime.UtcNow;
    CancellationTokenSource? operation;
    internal bool CanClear => remove.IsEnabled;
    internal CheckBox SourceBox(int i) => rows[i].Check;
    DateTime Cutoff => age.SelectedIndex switch { 0=>now.AddDays(-30), 1=>now.AddDays(-7), 2=>now.AddDays(-2), 3=>now.AddDays(-1), _=>now };

    internal CleanupDialog(MainWindow owner, List<ShaderCleanup.Location> paths)
    {
        if(owner.IsLoaded)Owner=owner;
        sources=paths;
        Title="BLACK-TEA  /  Shader cleanup";
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=680; Height=620; MinWidth=500; MinHeight=470;
        MaxHeight=SystemParameters.WorkArea.Height;
        Background=owner.Background; Foreground=owner.Foreground; FontSize=14;
        Resources.MergedDictionaries.Add(owner.Resources);
        var layout=new DockPanel {Margin=new(24)};
        Content=layout;
        var header=new StackPanel();
        DockPanel.SetDock(header,Dock.Top);
        layout.Children.Add(header);
        header.Children.Add(new TextBlock { Text="Shader cleanup", FontSize=26, FontWeight=FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text="Select the caches to clean. Age is based on the last write. Older entries may still be in use and will need to be rebuilt.", Margin=new(0,6,0,14), Foreground=Brushes.LightGray, TextWrapping=TextWrapping.Wrap });
        var filter=new DockPanel();
        age.Style=(Style)owner.FindResource("Picker");
        age.ItemsSource=new[]{"Older than 30 days","Older than 7 days","Older than 2 days","Older than 24 hours","All ages"};
        age.SelectedIndex=1;
        DockPanel.SetDock(age,Dock.Right); filter.Children.Add(age);
        filter.Children.Add(new TextBlock { Text="SHADERS  /  PIPELINE BLOBS", Foreground=Brushes.LightCoral, FontWeight=FontWeights.SemiBold, VerticalAlignment=VerticalAlignment.Center });
        header.Children.Add(filter);
        header.Children.Add(bar);
        var footer=new StackPanel();
        DockPanel.SetDock(footer,Dock.Bottom);
        layout.Children.Add(footer);
        footer.Children.Add(summary);
        footer.Children.Add(note);
        var actions=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
        actions.Children.Add(close); actions.Children.Add(remove);
        footer.Children.Add(actions);
        layout.Children.Add(new ScrollViewer {Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new(0,0,0,10)});
        close.Click+=(_,_)=>{if(operation==null)Close();else operation.Cancel();};
        Closing+=(_,e)=>{if(operation!=null){e.Cancel=true;operation.Cancel();}};
        remove.Click+=(_,_)=>ClearSelected();
        age.SelectionChanged+=(_,_)=>RefreshSummary();
        Loaded+=async (_,_)=>await Scan();
    }

    void Working(bool value)
    {
        age.IsEnabled=list.IsEnabled=!value;
        remove.IsEnabled=false;
        close.Content=value?"Cancel":"Close";
        bar.IsIndeterminate=value;
        if (!value) {operation?.Dispose();operation=null;}
    }

    internal async Task Scan()
    {
        if (operation!=null) return;
        operation=new();
        var token=operation.Token;
        Working(true);
        summary.Text="Scanning local caches…";
        note.Text="The scan only reads file names, sizes and dates.";
        try
        {
            foreach (var path in sources)
            {
                summary.Text="Scanning "+path.Label+"…";
                var scan=await Task.Run(()=>ShaderCleanup.Scan(path,token),token);
                var box=new CheckBox { Content=path.Label, FontWeight=FontWeights.SemiBold };
                var detail=new TextBlock { Foreground=Brushes.LightCoral, Margin=new(0,6,0,0) };
                var row=new StackPanel();
                row.Children.Add(box);
                row.Children.Add(new TextBlock { Text=path.Root, TextWrapping=TextWrapping.Wrap, Foreground=Brushes.LightGray, Margin=new(0,5,0,0), FontSize=12 });
                row.Children.Add(detail);
                list.Children.Add(new Border { Child=row, Padding=new(12), CornerRadius=new(8), Background=new SolidColorBrush(Color.FromRgb(34,24,28)), Margin=new(0,0,8,8) });
                rows.Add((box,detail,scan));
                box.Click+=(_,_)=>RefreshSummary();
            }
            Working(false);
            RefreshSummary();
        }
        catch(OperationCanceledException){Working(false);Close();}
        catch(Exception ex){Finish("Scan interrupted",ex.Message);}
    }

    static string Files(int count) => count==1?"1 file":$"{count:N0} files";

    void RefreshSummary()
    {
        if(operation!=null) return;
        int count=0;
        long selected=0;
        var cutoff=Cutoff;
        foreach(var row in rows)
        {
            long shaders=0,blobs=0;
            int n=0;
            foreach(var f in row.Scan.Files)
            {
                if(f.Written>=cutoff) continue;
                if(f.Shader)shaders+=f.Bytes;else blobs+=f.Bytes;
                n++;
            }
            row.Check.IsEnabled=n>0;
            if(n==0)row.Check.IsChecked=false;
            row.Detail.Text=$"{Files(n)}   /   Shaders {ShaderCleanup.Size(shaders)}   /   Pipelines {ShaderCleanup.Size(blobs)}"+
                (row.Scan.Unreadable==0?"":"   /   Some paths skipped");
            if(row.Check.IsChecked==true){count+=n;selected+=shaders+blobs;}
        }
        summary.Text=rows.Count==0?"No local cache found":$"{ShaderCleanup.Size(selected)} selected   /   {Files(count)}";
        note.Text="Saves, settings, pipeline recordings, DirectStorage and system driver caches are excluded. Shared cache cleanup also affects other launchers.";
        remove.IsEnabled=count>0;
    }

    void Finish(string result,string message)
    {
        Working(false);
        list.IsEnabled=age.IsEnabled=false;
        bar.Value=0;
        summary.Text=result;note.Text=message;
        rows.Clear();
    }

    async void ClearSelected()
    {
        if(operation!=null || !remove.IsEnabled) return;
        var chosen=rows.Where(row=>row.Check.IsChecked==true).ToArray();
        var cutoff=Cutoff;
        string paths=string.Join("\n",chosen.Select(r=>r.Scan.Source.Root));
        if(MessageBox.Show(this,$"Permanently delete the selected cache entries?\n\n{summary.Text}\n{age.SelectedItem}\n{paths}\n\nThis bypasses the Recycle Bin. The next launch may recompile shaders and stutter. Keep games and shader preparation closed.",
            "Confirm shader cleanup",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        operation=new();
        var token=operation.Token;
        Working(true);
        bar.IsIndeterminate=false;
        bar.Maximum=chosen.Sum(row=>row.Scan.Files.Count(f=>f.Written<cutoff));
        summary.Text="Clearing selected entries…";
        note.Text="Cancel stops further removal. Files already deleted cannot be restored.";
        var progress=new Progress<int>(n=>{if(operation!=null && n>bar.Value){
            bar.Value=n;
            summary.Text=$"{n:N0} of {bar.Maximum:N0} files   /   {n/bar.Maximum:P0}";
        }});
        try
        {
            var result=await Task.Run(()=>ShaderCleanup.Remove(chosen.SelectMany(row=>row.Scan.Files).Where(f=>f.Written<cutoff),cutoff,token,()=>Engine.Running,progress));
            Finish($"{(result.Stopped?"Stopped":"Complete")}   /   {Files(result.Removed)} removed   /   {ShaderCleanup.Size(result.Bytes)}",
                $"{result.Skipped:N0} entries skipped (changed, unrecognized or in use)."+(result.Stopped?" Cleanup was cancelled or a game process started.":""));
        }
        catch(Exception ex){Finish("Cleanup interrupted",ex.Message);}
    }
}
