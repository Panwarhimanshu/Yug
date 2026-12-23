using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;

namespace Yug;

public partial class MainWindow
{
    public record Shortcut(string Title,string Input,Brush Fill,Geometry Icon,Thickness Divider);
    bool expanded;
    void MoreClick(object s,RoutedEventArgs e)
    {
        if(!unlocked || busy || listening) return;
        expanded=!expanded;
        ShowShortcuts();
    }
    void ShowShortcuts()
    {
        const string pulse="M1 12H6L9.6 3 14 21 17.3 12H23",folder="M2 6Q2 4 4 4H10L12 6H20Q22 6 22 8V18Q22 20 20 20H4Q2 20 2 18Z M2 10H22";
        const string note="M12 4H5Q3 4 3 6V19Q3 21 5 21H18Q20 21 20 19V12 M8 16L12 15 22 5 19 2 9 12Z M16 5L19 8";
        const string search="M17.7 10.5 A7.2 7.2 0 1 1 3.3 10.5 A7.2 7.2 0 1 1 17.7 10.5 M16 16L21.5 21.5";
        const string pc="M2 4H22V17H2Z M12 17V21M8 21H16";
        const string calc="M5 2H19V22H5Z M8 6H16M9 11H11M14 11H16M9 15H11M14 15H16M9 18H11M14 18H16";
        const string shell="M4 5L11 12 4 19M12 19H22";
        const string padlock="M5 10H19V21H5Z M8 10V7 A4 4 0 0 1 16 7V10M12 14V17";
        List<(string Title,string Text,string Color,string Path)> entries=mode switch{
            Mode.PC=>[
                ("Check PC status","","#0BA88E",pulse),("Open Downloads","","#1384F9",folder),
                ("Write a note","Take a note ","#E9AA13",note),("Find a file","Find file ","#8264E7",search),
                ("Open Calculator","","#FF921C",calc),("Create a folder","Create folder ","#1384F9",folder),
                ("Open Settings","","#636E81",pc),("Search the web","Search the web for ","#1384F9",search),
                ("Lock my PC","","#636E81",padlock)],
            Mode.AI=>[("Draft an email","Draft an email about ","#1384F9",note),("Explain a topic","Explain ","#8264E7",search),
                ("Get help with Windows","How do I ","#0BA88E",pc)],
            _=>[("Show date and time","Get-Date","#636E81",shell),("List file system drives","Get-PSDrive -PSProvider FileSystem","#1384F9",shell)]
        };
        ListHeading.Text=mode==Mode.PC?"Shortcuts":"Examples";
        More.Visibility=ShowIf(entries.Count>4);
        More.Content=expanded?"Show less":"Show all";
        Examples.Children.Clear();
        foreach(var (title,input,color,path) in entries.Take(expanded?entries.Count:4))
        {
            var item=new Shortcut(title,input==""?title:input,new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),Geometry.Parse(path),
                new Thickness(0,Examples.Children.Count==0?0:1,0,0));
            var button=new Button{Style=(Style)FindResource("Shortcut"),DataContext=item,ToolTip=item.Input};
            AutomationProperties.SetName(button,title);
            button.Click+=(_,_)=>{Entry.Text=item.Input;Entry.Focus();Entry.CaretIndex=Entry.Text.Length;};
            Examples.Children.Add(button);
        }
    }
}
