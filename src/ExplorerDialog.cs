using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Moa {
    internal partial class Prompt {
        internal static void Explorer(Window parent,ExplorerMenu menu) {
            var options=menu.Read();
            var p=new Prompt(parent,"탐색기 연동","적용");
            p.win.Width=580;
            var enabled=new CheckBox{Name="EnableExplorer",Content="파일과 폴더의 우클릭 메뉴에 모아집 표시",
                IsChecked=options.Enabled,FontSize=15,FontWeight=FontWeights.SemiBold,VerticalContentAlignment=VerticalAlignment.Center};
            p.body.Children.Add(new Border{Child=enabled,Padding=new Thickness(14,13,14,13),Margin=new Thickness(0,12,0,0),
                CornerRadius=new CornerRadius(8),Background=p.Tone("Soft")});
            p.Note("여러 항목을 선택하면 ‘각각’ 메뉴가 바로 표시됩니다.\nWindows 11에서는 우클릭 후 ‘더 많은 옵션 표시’를 누르세요.");
            var panel=new StackPanel{Margin=new Thickness(0,10,0,0)};
            p.body.Children.Add(panel);
            var layout=new ComboBox{Name="Layout",ItemsSource=new[]{
                "주요 기능은 바로 표시하고 나머지는 ‘더 보기’로 묶기",
                "선택한 기능 모두 바로 표시",
                "단일 선택 메뉴를 ‘모아집’ 아래로 묶기"},SelectedIndex=(int)options.Layout};
            panel.Children.Add(layout);
            var showNames=new CheckBox{Name="ShowNames",Content="ZIP·7Z 메뉴에 파일명 표시  ( ‘1.zip’으로 압축 )",
                IsChecked=options.ShowNames,Margin=new Thickness(0,13,0,0),VerticalContentAlignment=VerticalAlignment.Center,
                ToolTip="ZIP과 7Z 바로 압축에 적용됩니다. 이름이 겹치면 저장할 때 번호를 붙입니다."};
            panel.Children.Add(showNames);
            var grid=new Grid{Margin=new Thickness(0,12,0,0)};
            var scroll=new ScrollViewer{Content=grid,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                MaxHeight=Math.Max(100,SystemParameters.WorkArea.Height-452)};
            panel.Children.Add(new Border{Background=p.Tone("Surface"),Child=scroll,CornerRadius=new CornerRadius(8),
                Margin=new Thickness(0,12,0,0),Padding=new Thickness(16,0,12,10)});
            var controls=new Dictionary<string,CheckBox>();
            for(int i=0;i<2;i++) {
                var column=new StackPanel();
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(i==0?46:54,GridUnitType.Star)});
                Grid.SetColumn(column,i);grid.Children.Add(column);
                column.Children.Add(new TextBlock{Text=i==0?"일반 파일 · 폴더":"압축 파일",FontWeight=FontWeights.Bold,
                    Foreground=p.Tone("AccentText"),Margin=new Thickness(0,0,0,6)});
                foreach(var a in ExplorerAction.All.Where(a=>a.ArchiveOnly==(i==1))) {
                    var box=new CheckBox{Content=a.Id=="attach"?a.Title+" (ZIP·7Z)":a.Title,IsChecked=options.Selected.Contains(a.Id),
                        VerticalContentAlignment=VerticalAlignment.Center,Height=29,Tag=a.Id};
                    controls.Add(a.Id,box);
                    column.Children.Add(box);
                }
            }
            controls["eachzip"].ToolTip="파일이나 폴더를 여러 개 선택하면 항목마다 ZIP 파일을 만듭니다.";
            controls["each7z"].ToolTip="파일이나 폴더를 여러 개 선택하면 항목마다 7Z 파일을 만듭니다.";
            controls["eachfolder"].ToolTip="압축 파일마다 새 폴더를 만들고, 이름이 겹치면 번호를 붙입니다.";
            controls["smart"].ToolTip="맨 위에 항목이 여러 개일 때만 새 폴더를 만듭니다.";
            controls["cover"].ToolTip="파일이나 폴더 하나에 붙일 이미지를 고릅니다. 압축 형식은 ZIP 또는 7Z를 선택할 수 있습니다.";
            controls["attach"].ToolTip="기존 ZIP·7Z를 다시 압축하지 않고 이미지를 붙여 새 파일로 저장합니다.";
            controls["here"].ToolTip="현재 위치에 풉니다. 이름이 겹치면 번호를 붙입니다.";
            Action refresh=delegate {
                panel.IsEnabled=enabled.IsChecked==true;
                showNames.IsEnabled=controls["zip"].IsChecked==true || controls["7z"].IsChecked==true;
                p.submit.IsEnabled=!panel.IsEnabled || controls.Values.Any(c=>c.IsChecked==true);
                foreach(var a in ExplorerAction.All)
                    controls[a.Id].FontWeight=layout.SelectedIndex==0 && a.Primary?FontWeights.SemiBold:FontWeights.Normal;
            };
            enabled.Click+=delegate{refresh();};
            layout.SelectionChanged+=delegate{refresh();};
            foreach(var box in controls.Values)box.Click+=delegate{refresh();};
            refresh();
            string path=Assembly.GetExecutingAssembly().Location;
            bool moved=options.Enabled && !String.Equals(path,options.Executable,StringComparison.OrdinalIgnoreCase);
            p.Note(moved?"다른 위치의 모아집이 연결돼 있습니다. 켠 상태로 적용하면 현재 위치로 바뀝니다.":
                "현재 계정에만 적용됩니다. 프로그램을 옮기거나 삭제하기 전에 꺼 주세요.");
            var location=new TextBlock{Text=path,ToolTip=path,TextTrimming=TextTrimming.CharacterEllipsis,
                FontSize=12,Foreground=p.Tone("Muted")};
            p.body.Children.Add(location);
            p.Show(delegate {
                options.ShowNames=showNames.IsChecked==true;
                options.Enabled=enabled.IsChecked==true;
                options.Layout=(MenuLayout)layout.SelectedIndex;
                options.Selected=new HashSet<string>(controls.Where(pair=>pair.Value.IsChecked==true).Select(pair=>pair.Key));
                menu.Apply(options);
                return true;
            },true);
        }
    }
}
