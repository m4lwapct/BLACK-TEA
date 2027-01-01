// BLACK-TEA | GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BlackTea;

public partial class MainWindow
{
    bool syncingHome;
    void BuildHome()
    {
        void Group(Panel panel,string[] labels,Func<int,Preferences> change)
        {
            for(int i=0;i<labels.Length;i++){
                int index=i;
                var item=new RadioButton{Content=labels[i],Style=(Style)FindResource("Segment")};
                if(panel==HomeProfiles)item.FontSize=13;
                if(panel==HomeStyles)item.Tag=i switch {0=>"\uE945",1=>"\uE9D2",_=>"\uE734"};
                item.Checked+=(_,_)=>{
                    if(syncingHome || busy)return;
                    Guard(()=>{
                        prefs=change(index);
                        BuildSettings();
                        Set(prefs);
                    });
                };
                panel.Children.Add(item);
            }
        }
        Group(HomeProfiles,Preferences.ConsoleChoices,i=>prefs.SetOption("console",i==0?"":Preferences.ConsoleChoices[i]));
        Group(HomeStyles,Preferences.FocusNames,i=>prefs.Focus(Preferences.PlayOrder[i]));
        Group(HomeReflections,ReflectionValues,i=>prefs.Reflection(ReflectionValues[i]));
    }

    void UpdateHome()
    {
        if(HomeProfiles.Children.Count==0)return;
        syncingHome=true;
        try {
            ((RadioButton)HomeProfiles.Children[Array.IndexOf(Preferences.ConsoleChoices,prefs.ConsoleChoice)]).IsChecked=true;
            ((RadioButton)HomeStyles.Children[Array.IndexOf(Preferences.PlayOrder,prefs.PlayId)]).IsChecked=true;
            ((RadioButton)HomeReflections.Children[Array.IndexOf(ReflectionValues,prefs.ReflectionMode)]).IsChecked=true;
        } finally {syncingHome=false;}
        HomeGpu.Text=gpu.Name+(gpu.MiB>0?$"   ·   {gpu.MiB/1024.0:0.#} GB":"")+(prefs.FullVram?"   ·   Full mips":"");
        HomeAction.Text=File.Exists(prefs.Exe)?"Play":"Select game folder";
    }

    internal void OpenHome()
    {
        if(busy)return;
        if(section==14 && incoming!=null)CancelPicture();
        section=0;
        SettingsShell.Visibility=Visibility.Collapsed;
        Landing.Visibility=Visibility.Visible;
        Describe();
    }

    void Home_Click(object sender,RoutedEventArgs e)=>OpenHome();
    void Community_Click(object sender,RoutedEventArgs e){
        if(busy)return;
        invited=false;
        InviteOnce(true);
    }
    async void Dock_Click(object sender,RoutedEventArgs e)
    {
        if(busy || sender is not Button b)return;
        switch(b.Tag as string){
            case "files": ShowPage(11);break;
            case "review": ShowPage(3);await LoadReviewAsync();break;
            case "presets": ShowPage(13);break;
            default:
                ShowPage(0);
                if(b.Tag as string=="setup")SetupTab.IsChecked=true;
                else QuickTab.IsChecked=true;
                if(b.Tag as string=="vram")ModeTab.IsChecked=true;
                else OutputTab.IsChecked=true;
                break;
        }
    }
    void Caption_Down(object sender,MouseButtonEventArgs e)
    {
        if(e.LeftButton!=MouseButtonState.Pressed)return;
        if(e.ClickCount==2)Maximize_Click(sender,e);
        else DragMove();
    }
    void Maximize_Click(object sender,RoutedEventArgs e)=>
        WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    void Minimize_Click(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    void WindowClose_Click(object sender,RoutedEventArgs e)=>Close();
}
