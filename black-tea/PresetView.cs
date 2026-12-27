// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BlackTea;

public partial class MainWindow
{
    internal Machine machine;
    Recommendation? recommendation;
    int previewTier=-1;
    Preferences? previous,applied;

    async void Quick_Click(object sender,RoutedEventArgs e)
    {
        if(section==13){ShowPage(0);return;}
        Block(true);
        Report? report=null;
        try {report=await Task.Run(()=>PcPresets.Recent(Path.Combine(configHome,"logs"),gpu));}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {Status.Text="Previous session unavailable. Using hardware only.";}
        finally {Block(false);}
        recommendation=PcPresets.Recommend(machine,report);
        NativeAA.IsChecked=false;
        previewTier=recommendation.Tier;
        ShowPage(13);
    }

    void ShowPresets()
    {
        var pick=recommendation??=PcPresets.Recommend(machine);
        if(previewTier<0)previewTier=pick.Tier;
        Suggested.Text=PcPresets.Plans[pick.Tier].Name+" recommended";
        Why.Text=pick.Reason;
        Why.ToolTip=pick.Reason;
        PcCards.Children.Clear();
        for(int i=0;i<PcPresets.Plans.Length;i++)
        {
            int index=i;
            var plan=PcPresets.Plans[i];
            bool current=i==previewTier;
            Brush accent=current?Gold:Muted;
            var content=new StackPanel();
            var bars=new StackPanel{Orientation=Orientation.Horizontal,Height=25,Margin=new Thickness(0,0,0,9)};
            for(int j=0;j<5;j++)bars.Children.Add(new Border{
                Width=13,Height=6+4*j,CornerRadius=new CornerRadius(2),VerticalAlignment=VerticalAlignment.Bottom,
                Margin=new Thickness(0,0,4,0),Background=accent,Opacity=j<=i?1:.17});
            content.Children.Add(bars);
            void Label(string value,int size,Brush ink,bool bold=false)=>content.Children.Add(new TextBlock{
                Text=value,FontSize=size,Foreground=ink,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                Margin=new Thickness(0,2,0,2)});
            Label(plan.Name,21,current?Gold:Brushes.White,true);
            Label(plan.Target+" VRAM",13,Muted);
            Label(PcPresets.Outputs[plan.Output]+"  ·  "+Preferences.Caps[plan.Cap]+" FPS",12,Muted);
            Label(i==pick.Tier?"RECOMMENDED":current?"SELECTED":plan.Summary,11,accent,true);
            var card=new Button{Content=content,Margin=new Thickness(5,0,5,0),Padding=new Thickness(8),
                Background=current?new SolidColorBrush(Color.FromRgb(72,21,27)):new SolidColorBrush(Color.FromRgb(32,40,68))};
            System.Windows.Automation.AutomationProperties.SetName(card,"Preview "+plan.Name);
            card.Click+=(_,_)=>{previewTier=index;ShowPresets();};
            PcCards.Children.Add(card);
        }
        var preset=PcPresets.Plans[previewTier];
        bool available=previewTier==4 && PcPresets.Dlss(prefs,gpu);
        NativeAA.Visibility=available?Visibility.Visible:Visibility.Collapsed;
        if(!available)NativeAA.IsChecked=false;
        var next=PreviewSettings();
        PlanTitle.Text=preset.Name+"   /   Launch preview";
        PlanDetails.Text=$"{next.Resolution}   ·   {next.UpscaleLabel}   ·   {Preferences.Caps[next.Cap]} FPS base cap\n"+
            $"Textures {Preferences.Details[next.Detail]}   ·   Draw distance {preset.Draw}\n"+
            $"Crowds {preset.Population}   ·   Traffic {preset.Population}   ·   {Preferences.Scheduling[next.Schedule]} scheduling";
        PlanCaution.Text=gpu.IsAmd?(next.ActualUpscaler=="fsr"?"Radeon preview · FSR ready. Check base FPS before enabling 2× FG.":"Radeon preview · Game TAAU. Install FSR in System & logs for optional upscaling."):
            gpu.IsGtx?"Experimental GTX support. Missing DXR 1.1 can cause incomplete lighting.":
            NativeAA.IsChecked==true?"Native rendering can lower FPS and increase VRAM use.":
            previewTier>pick.Tier?"Above the recommendation. Watch memory and frame times in F9.":
            next.ActualUpscaler=="off"?"Game TAAU selected. DLSS requires an RTX GPU and the DLSS runtime.":
            next.Resolution!=PcPresets.Outputs[preset.Output]?"Output limited by the display.":
            "Check base FPS with F9 before enabling optional effects.";
        ApplyPreset.Content="Apply "+preset.Name;
        UndoPreset.IsEnabled=previous!=null && ReferenceEquals(applied,prefs);
    }

    Preferences PreviewSettings()=>PcPresets.Apply(prefs,machine,previewTier,PcPresets.Dlss(prefs,gpu),NativeAA.IsChecked==true);
    void NativeAA_Click(object sender,RoutedEventArgs e)=>ShowPresets();

    void Suggest_Click(object sender,RoutedEventArgs e)
    {
        NativeAA.IsChecked=false;
        previewTier=recommendation!.Tier;
        ShowPresets();
    }

    void ApplyPreset_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        var old=prefs;
        Set(PreviewSettings());
        previous=old;
        applied=prefs;
        BuildSettings();
        ShowPresets();
        Status.Text=PcPresets.Plans[previewTier].Name+" saved. Select Back to Play to launch.";
    });

    void UndoPreset_Click(object sender,RoutedEventArgs e)=>Guard(()=>{
        if(previous==null || !ReferenceEquals(applied,prefs))return;
        Set(previous);
        applied=previous=null;
        BuildSettings();
        ShowPresets();
        Status.Text="Restored your previous settings.";
    });
}
