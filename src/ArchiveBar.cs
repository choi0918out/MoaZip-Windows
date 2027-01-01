using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Moa {
    internal partial class App {
        bool Classic {get{return mode==1 && appearance.Layout==1 && previewItem==null;}}
        TextBox SearchInput {get{return Classic?C<TextBox>("BarQuery"):query;}}
        void SearchFiles(){SearchInput.Focus();SearchInput.SelectAll();}
        void InvokeAction(string name) {
            var button=Btn(name);
            if(button.IsEnabled && active==null)button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        void SetupArchiveBar() {
            On("ArchiveHome",GoHome);
            On("BackOutside",ReturnOutside);
            On("BarColumns",()=>ColumnMenu().IsOpen=true);
            foreach(string action in new[]{"Open","All","New","Repack","EditAdd","EditDelete","Selected","Test","PreviewItem","ViewMode","CodePage","ClearQuery"}) {
                string name=action;
                On("Bar"+name,()=>InvokeAction(name));
            }
            AddArchiveMenu("파일(F)","열기|Open","새로 압축|New","다시 압축…|Repack","전체 풀기|All","선택 풀기|Selected","알아서 풀기|Smart","처음 화면|Home");
            AddArchiveMenu("편집(E)","파일 추가…|EditAdd","폴더 추가…|EditFolder","선택 삭제|EditDelete","모두 선택|select","선택 해제|clear","선택 반전|invert");
            AddArchiveMenu("찾기(I)","파일 검색|search","검색 지우기|ClearQuery");
            AddArchiveMenu("설정(S)","환경 설정|Preferences","기본 앱 설정|defaults","성능 설정|Performance","탐색기 연동|Explorer");
            AddArchiveMenu("보기(V)","미리보기|PreviewItem","목록 전환|ViewMode","상위 폴더|UpFolder","최상위로 이동|ArchiveRoot","코드페이지|CodePage");
            AddArchiveMenu("도구(T)","무결성 검사|Test","비밀번호 관리|Vault","일괄 작업|StartBatch");
            AddArchiveMenu("도움말(A)","사용법과 프로그램 정보|Help");
        }
        readonly HashSet<int> hiddenColumns=new HashSet<int>();
        internal ContextMenu ColumnMenu() {
            var menu=new ContextMenu{Resources=Window.Resources,Style=(Style)Window.Resources["EncodingPopup"],
                PlacementTarget=Btn("BarColumns"),Placement=PlacementMode.Bottom,FontFamily=Window.FontFamily,FontSize=13};
            foreach(int index in new[]{2,1,5,3}) {
                var column=table.Columns[index];
                var item=new MenuItem{Style=(Style)Window.Resources["EncodingEntry"],IsCheckable=true,
                    IsChecked=column.Visibility==Visibility.Visible,StaysOpenOnClick=true,
                    Header=new TextBlock{Text=(string)column.Header,MinWidth=103,Margin=new Thickness(0,6,15,6)}};
                item.Click+=delegate{
                    if(item.IsChecked)hiddenColumns.Remove(index);else hiddenColumns.Add(index);
                    column.Visibility=item.IsChecked?Visibility.Visible:Visibility.Collapsed;
                };
                menu.Items.Add(item);
            }
            return menu;
        }
        void AddArchiveMenu(string label,params string[] items) {
            var button=new Button{Content=new AccessText{Text=label.Replace("(","(_")},Style=(Style)Window.Resources["Bare"],Height=26,
                Padding=new Thickness(6,0,6,0),FontSize=12,FontWeight=FontWeights.Normal};
            C<StackPanel>("ArchiveMenus").Children.Add(button);
            button.Click+=delegate {
                var menu=new ContextMenu{Resources=Window.Resources,Style=(Style)Window.Resources["EncodingPopup"],
                    PlacementTarget=button,Placement=PlacementMode.Bottom,FontFamily=Window.FontFamily,FontSize=13};
                foreach(string line in items) {
                    string[] parts=line.Split('|');
                    string key=parts[1];
                    var action=new MenuItem{Style=(Style)Window.Resources["EncodingEntry"],
                        Header=new TextBlock{Text=parts[0],MinWidth=120,Margin=new Thickness(0,6,15,6)}};
                    if(Char.IsUpper(key[0]))action.IsEnabled=Btn(key).IsEnabled;
                    action.Click+=delegate{
                        switch(key) {
                            case "select":table.Focus();table.SelectAll();break;
                            case "clear":table.UnselectAll();break;
                            case "invert":
                                var old=new HashSet<object>(table.SelectedItems.Cast<object>());
                                updatingSelection=true;
                                try {table.UnselectAll();foreach(object row in table.Items)if(!old.Contains(row))table.SelectedItems.Add(row);}
                                finally {updatingSelection=false;Update();}
                                break;
                            case "search":SearchFiles();break;
                            case "defaults":OpenPreferences(4);break;
                            default:InvokeAction(key);break;
                        }
                    };
                    menu.Items.Add(action);
                }
                menu.IsOpen=true;
            };
        }
        void ArrangeArchiveBar() {
            bool classic=Classic;
            var shell=C<Grid>("Shell");
            shell.RowDefinitions[0].Height=new GridLength(classic?99:68);
            shell.RowDefinitions[2].Height=new GridLength(classic?27:42);
            Visible("MainHeader",!classic);
            Visible("ArchiveHeader",classic);
            Visible("TitleBar",!classic && previewItem==null);
            Visible("FileCommands",!classic && previewItem==null);
            Visible("TreeHeading",!classic);
            Visible("PreviewItem",!classic);
            Visible("ViewMode",!classic);
            Visible("EditActions",!classic && containers.Count==0);
            C<Grid>("MainBody").Margin=classic?new Thickness(0):new Thickness(26,22,26,0);
            C<DockPanel>("StatusBar").Margin=new Thickness(classic?10:28,0,classic?10:28,0);
            var frame=C<Border>("ListFrame");
            frame.CornerRadius=new CornerRadius(classic?0:10);
            frame.Padding=classic?new Thickness(0):new Thickness(1,5,1,6);
            var nav=C<DockPanel>("Navigation");
            nav.Margin=classic?new Thickness(5,3,5,3):new Thickness(0,0,0,9);
            bool nested=containers.Count>0;
            Visible("BackOutside",classic && nested);
            Visible("Navigation",mode==1 && (!classic || nested || Searching || flatList || (currentFolder!=null && currentFolder.Parent!=null)));
        }
    }
}
