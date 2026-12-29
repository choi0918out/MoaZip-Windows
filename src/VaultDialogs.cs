using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Moa {
    internal partial class Prompt {
        static Button ActionButton(string title,Action action) {
            var b=new Button{Content=title,Padding=new Thickness(12,0,12,0),Margin=new Thickness(0,0,7,0)};
            b.Click+=delegate {
                try {action();}
                catch(Exception ex) {MessageBox.Show(Window.GetWindow(b),ex.Message,"모아집",MessageBoxButton.OK,MessageBoxImage.Warning);}
            };
            return b;
        }
        static CheckBox Option(string title,bool yes=false) {
            return new CheckBox{Content=title,IsChecked=yes,Margin=new Thickness(0,12,0,0),VerticalContentAlignment=VerticalAlignment.Center};
        }
        static StackPanel Line(params UIElement[] controls) {
            var line=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,10,0,0)};
            foreach(var control in controls) line.Children.Add(control);
            return line;
        }
        TextBlock Caption(string text) {
            return new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=13,Foreground=Tone("Muted"),Margin=new Thickness(0,8,0,2)};
        }
        static VaultData Access(Window parent,Vault vault) {
            try { return vault.Read(); }
            catch(VaultLocked) {
                var p=new Prompt(parent,"보관함 잠금 해제","열기");
                p.Note("마스터 비밀번호를 입력하세요. 모아집을 종료하거나 직접 잠그면 다시 잠깁니다.");
                var pass=new PasswordBox();p.body.Children.Add(pass);
                p.win.Loaded+=delegate{pass.Focus();};
                VaultData data=null;
                bool ok=p.Show(delegate {
                    if(pass.Password.Length==0)return false;
                    data=vault.Read(pass.Password);return true;
                },true);
                pass.Clear();return ok?data:null;
            }
        }
        static void Master(Window parent,Vault vault,VaultData data) {
            bool has=vault.HasMaster;
            var p=new Prompt(parent,has?"마스터 비밀번호 변경":"마스터 비밀번호 설정","저장");
            var old=new PasswordBox();
            if(has){p.Note("현재 마스터 비밀번호");p.body.Children.Add(old);}
            var first=new PasswordBox();var again=new PasswordBox();
            p.Note("새 마스터 비밀번호 (8자 이상)");p.body.Children.Add(first);
            p.Note("새 비밀번호 확인");p.body.Children.Add(again);
            var remove=Option("마스터 비밀번호 해제");
            if(has) {
                p.body.Children.Add(remove);
                remove.Click+=delegate{first.IsEnabled=again.IsEnabled=remove.IsChecked!=true;};
            }
            p.Note("마스터 비밀번호를 잊으면 저장한 비밀번호를 복구할 수 없습니다. Windows 계정 보호는 계속 적용됩니다.");
            p.win.Loaded+=delegate{(has?old:first).Focus();};
            p.Show(delegate {
                bool clear=remove.IsChecked==true;
                if(!clear && (first.Password.Length<8 || first.Password!=again.Password))
                    throw new ArgumentException("8자 이상의 새 비밀번호를 두 칸에 똑같이 입력해 주세요.");
                vault.ChangeMaster(data,old.Password,clear?"":first.Password);
                return true;
            },true);
            old.Clear();first.Clear();again.Clear();
        }
        static VaultItem EditItem(Window parent,Vault vault,VaultItem item) {
            var p=new Prompt(parent,item==null?"비밀번호 추가":"비밀번호 수정","저장");
            var label=new TextBox{MaxLength=100,Text=item==null?"":item.Label};
            var value=new PasswordBox{Password=item==null?"":item.Secret};
            p.Note("이름");p.body.Children.Add(label);
            p.Note("압축 비밀번호");p.body.Children.Add(value);
            p.Note("이 PC의 현재 Windows 계정으로 암호화해 보관합니다.");
            p.win.Loaded+=delegate{label.Focus();};
            var state=vault.Read();
            VaultItem changed=null;
            bool saved=p.Show(delegate{
                changed=state.Edit(item==null?Guid.Empty:item.Id,label.Text,value.Password);
                vault.Save(state);return true;
            },true);
            value.Clear();return saved?changed:null;
        }

        // Exclude sensitive content from Windows history and cross-device clipboard sync.
        static void CopyLocal(string secret) {
            var obj=new DataObject();
            obj.SetData("ExcludeClipboardContentFromMonitorProcessing",new MemoryStream(new byte[4]));
            obj.SetData("CanIncludeInClipboardHistory",new MemoryStream(new byte[4]));
            obj.SetData("CanUploadToCloudClipboard",new MemoryStream(new byte[4]));
            obj.SetText(secret);
            Clipboard.SetDataObject(obj,false);
            var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(30)};
            timer.Tick+=delegate {
                timer.Stop();
                try {if(Clipboard.IsCurrent(obj))Clipboard.Clear();}
                catch(System.Runtime.InteropServices.ExternalException){}
            };
            timer.Start();
        }

        internal static void Manage(Window parent,Vault vault) {
            var data=Access(parent,vault);
            if(data==null)return;
            var p=new Prompt(parent,"비밀번호 관리","닫기");p.win.Width=540;
            p.Note("이 PC에만 저장하며 현재 Windows 계정으로 보호합니다.");
            var list=new ListBox{Height=138,Margin=new Thickness(0,7,0,0),Padding=new Thickness(4),
                BorderBrush=p.Tone("Line"),HorizontalContentAlignment=HorizontalAlignment.Stretch};
            var hint=p.Caption("");
            var automatic=Option("저장된 비밀번호 자동 적용",data.Automatic);
            var info=p.Caption("파일별 연결을 우선합니다. 연결이 없으면 지정한 기본값만 사용합니다.");
            Action<Guid> refresh=null;
            Func<VaultItem> selected=()=>list.SelectedItem==null?null:(VaultItem)((ListBoxItem)list.SelectedItem).Tag;
            var add=ActionButton("추가",delegate{
                var added=EditItem(p.win,vault,null);if(added!=null)refresh(added.Id);
            });
            var edit=ActionButton("수정",delegate{
                var changed=EditItem(p.win,vault,selected());if(changed!=null)refresh(changed.Id);
            });
            var copy=ActionButton("복사",delegate {
                CopyLocal(selected().Secret);hint.Text="복사했습니다. 다른 내용을 복사하지 않으면 30초 뒤 지웁니다.";
            });
            copy.ToolTip="클립보드에 있는 동안 다른 앱이 읽을 수 있습니다.";
            var remove=ActionButton("삭제",delegate {
                var item=selected();
                if(MessageBox.Show(p.win,"‘"+item.Label+"’ 비밀번호와 파일 연결을 삭제할까요?","비밀번호 삭제",
                    MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                var next=vault.Read();next.Remove(item.Id);vault.Save(next);refresh(Guid.Empty);
            });
            var unlink=ActionButton("연결 해제",delegate {
                Guid id=selected().Id;var next=vault.Read();next.Unlink(id);vault.Save(next);refresh(id);
            });
            unlink.ToolTip="선택한 항목에 연결된 모든 파일을 해제합니다.";
            var preferred=ActionButton("기본값 지정",delegate {
                Guid id=selected().Id;
                if(data.DefaultId!=id && MessageBox.Show(p.win,"연결된 비밀번호가 없는 다른 압축 파일에도 이 비밀번호를 한 번 자동 적용할까요?",
                    "기본 비밀번호",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
                var next=vault.Read();next.DefaultId=next.DefaultId==id?Guid.Empty:id;vault.Save(next);refresh(id);
            });
            var master=ActionButton("",delegate {
                Master(p.win,vault,vault.Read());refresh(Guid.Empty);
            });
            var lockNow=ActionButton("지금 잠그기",delegate {vault.Lock();p.win.DialogResult=true;});
            Action update=delegate {
                var item=selected();
                edit.IsEnabled=copy.IsEnabled=remove.IsEnabled=preferred.IsEnabled=item!=null;
                int links=item==null?0:data.Links.Values.Count(id=>id==item.Id);
                unlink.IsEnabled=links!=0;
                preferred.Content=item!=null && data.DefaultId==item.Id?"기본값 해제":"기본값 지정";
                hint.Text=item==null?"‘추가’를 눌러 비밀번호를 보관하세요.":"연결된 파일 "+links+"개  ·  저장한 이름만 목록에 표시됩니다.";
            };
            refresh=delegate(Guid id) {
                data=vault.Read();list.Items.Clear();
                foreach(var item in data.Items.OrderBy(e=>e.Label)) {
                    var row=new ListBoxItem{Tag=item,Padding=new Thickness(9,5,9,5),
                        Content=new TextBlock{Text=(data.DefaultId==item.Id?"★  기본   ":"")+item.Label,TextTrimming=TextTrimming.CharacterEllipsis}};
                    list.Items.Add(row);if(item.Id==id)list.SelectedItem=row;
                }
                if(list.SelectedIndex<0 && list.Items.Count>0)list.SelectedIndex=0;
                if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);
                automatic.IsChecked=data.Automatic;
                master.Content=vault.HasMaster?"마스터 비밀번호 변경":"마스터 비밀번호 설정";
                lockNow.IsEnabled=vault.HasMaster;update();
            };
            list.SelectionChanged+=delegate{update();};
            automatic.Click+=delegate{
                try {
                    var next=vault.Read();next.Automatic=automatic.IsChecked==true;vault.Save(next);
                    data=next;
                }catch(Exception ex){automatic.IsChecked=data.Automatic;MessageBox.Show(p.win,ex.Message);}
            };
            p.body.Children.Add(list);p.body.Children.Add(hint);
            p.body.Children.Add(Line(add,edit,copy,remove,unlink));
            p.body.Children.Add(automatic);p.body.Children.Add(info);
            p.body.Children.Add(Line(preferred,master,lockNow));
            refresh(Guid.Empty);
            p.Show(null,false);
        }

        internal static string PickForCreation(Window parent,Vault vault) {
            var data=Access(parent,vault);if(data==null)return null;
            if(data.Items.Count==0) {
                Manage(parent,vault);
                data=Access(parent,vault);
                if(data==null || data.Items.Count==0)return null;
            }
            var p=new Prompt(parent,"저장한 비밀번호 사용","적용");
            var box=new ComboBox{ItemsSource=data.Items,SelectedIndex=0};
            p.Note("새 압축 파일에 사용할 비밀번호를 선택하세요.");p.body.Children.Add(box);
            return p.Show(()=>box.SelectedItem!=null,true)?((VaultItem)box.SelectedItem).Secret:null;
        }
        internal static PasswordChoice Unlock(Window parent,Vault vault,string path,bool retry,Action cancelAll=null) {
            var p=new Prompt(parent,"비밀번호 입력","확인");
            p.body.Children.Add(new TextBlock{Text=Path.GetFileName(path),TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=path,
                Margin=new Thickness(0,10,0,3),FontWeight=FontWeights.SemiBold});
            var status=p.Caption("");p.body.Children.Add(status);
            var pass=new PasswordBox();
            var names=new ComboBox{Margin=new Thickness(0,0,8,0)};
            var remember=Option("이 PC에 비밀번호 저장");
            var label=new TextBox{MaxLength=100,Margin=new Thickness(0,6,0,0),ToolTip="저장할 이름"};
            var link=Option("이 파일에 다음부터 자동 적용");
            var guidance=p.Caption("");
            VaultData data=null;
            bool loading=false;
            Action sync=delegate {
                var selected=names.SelectedItem as VaultItem;
                bool saved=selected!=null && selected.Secret==pass.Password;
                remember.IsEnabled=data!=null && !saved;
                bool keep=data!=null && (saved || remember.IsChecked==true);
                link.IsEnabled=keep;
                label.Visibility=keep && !saved?Visibility.Visible:Visibility.Collapsed;
                guidance.Text=data==null?"보관함을 열지 않고 직접 입력해도 됩니다.":
                    !data.Automatic?"자동 적용이 꺼져 있습니다. 비밀번호 관리에서 켤 수 있습니다.":
                    keep && !saved?"저장할 이름을 입력하세요. 작업에 성공한 뒤 저장합니다.":"저장한 비밀번호는 이 PC의 Windows 계정으로 보호합니다.";
            };
            var identity=VaultData.Identity(path);
            Action reload=delegate {
                loading=true;names.Items.Clear();names.Items.Add("직접 입력");data=null;
                status.Text=retry?"비밀번호가 맞지 않거나 파일이 손상되었습니다. 다시 입력하세요.":"비밀번호를 선택하거나 직접 입력하세요.";
                try {data=vault.Read();}
                catch(VaultLocked){status.Text="보관함이 잠겨 있습니다. ‘관리’에서 잠금을 풀 수 있습니다.";}
                catch(Exception){status.Text="보관함을 열 수 없습니다. 비밀번호를 직접 입력하세요.";}
                if(data!=null)foreach(var x in data.Items.OrderBy(x=>x.Label))names.Items.Add(x);
                names.SelectedIndex=0;pass.Clear();remember.IsChecked=false;link.IsChecked=false;
                string stem=Path.GetFileName(path);
                if(stem.Length>85)stem=stem.Substring(0,85);
                label.Text=stem;
                if(data!=null)for(int i=2;data.Items.Any(x=>String.Equals(x.Label,label.Text,StringComparison.OrdinalIgnoreCase));i++)
                    label.Text=stem+" ("+i+")";
                loading=false;sync();
            };
            var manager=ActionButton("관리",delegate{Manage(p.win,vault);reload();});
            manager.Margin=new Thickness(0);
            var row=new DockPanel{Margin=new Thickness(0,10,0,10)};
            DockPanel.SetDock(manager,Dock.Right);row.Children.Add(manager);row.Children.Add(names);
            names.SelectionChanged+=delegate {
                if(loading)return;
                loading=true;
                var chosen=names.SelectedItem as VaultItem;
                pass.Password=chosen==null?"":chosen.Secret;
                remember.IsChecked=chosen!=null;
                Guid id;
                link.IsChecked=chosen!=null && data.Links.TryGetValue(identity,out id) && id==chosen.Id;
                loading=false;sync();
            };
            pass.PasswordChanged+=delegate {
                if(loading)return;
                if(names.SelectedItem is VaultItem) {
                    loading=true;names.SelectedIndex=0;remember.IsChecked=false;link.IsChecked=false;loading=false;
                }
                sync();
            };
            remember.Click+=delegate{link.IsChecked=remember.IsChecked==true && data.Automatic;sync();};
            p.body.Children.Add(row);p.body.Children.Add(pass);
            p.body.Children.Add(remember);p.body.Children.Add(label);p.body.Children.Add(link);p.body.Children.Add(guidance);
            reload();
            p.win.Loaded+=delegate{pass.Focus();};
            PasswordChoice choice=null;
            p.Show(delegate {
                if(pass.Password.Length==0)throw new ArgumentException("비밀번호를 입력해 주세요.");
                var selected=names.SelectedItem as VaultItem;
                bool keep=data!=null && remember.IsChecked==true;
                if(keep && selected==null && (String.IsNullOrWhiteSpace(label.Text) ||
                    data.Items.Any(x=>String.Equals(x.Label,label.Text.Trim(),StringComparison.OrdinalIgnoreCase))))
                    throw new ArgumentException("비어 있지 않은 새 이름을 지정해 주세요.");
                choice=new PasswordChoice{Value=pass.Password,Label=label.Text,Identity=identity,
                    Selected=selected==null?Guid.Empty:selected.Id,Remember=keep,Link=keep && link.IsChecked==true};
                return true;
            },true,cancelAll);
            loading=true;pass.Clear();return choice;
        }
    }
}
