using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using WidgetRail.OverlayFrontend.WinUI.Presentation;
using WidgetRail.OverlayPlatformClient;
using System.Runtime.InteropServices.WindowsRuntime;

namespace WidgetRail.OverlayFrontend.WinUI.Shell;

internal sealed partial class FileBrowserDialog
{
    internal async Task OpenWindowsPickerForValidationAsync(Action<string> log)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!IsLoaded || page == null || reading != null || places.Items.Count == 0)
            await Task.Delay(35, timeout.Token);
        if (places.Visibility != Visibility.Visible) throw new InvalidOperationException("No Places list");
        var first = (ListViewItem)places.Items[0];
        places.ScrollIntoView(first);
        await Task.Delay(160, timeout.Token);
        if (!first.Focus(FocusState.Keyboard)) throw new InvalidOperationException("No initial Place focus");
        var neutral = ControllerFrame.Create();
        neutral.Connected = 1;
        Receive(neutral, true);
        var down = ControllerFrame.Create();
        down.Connected = 1;
        down.DpadNavigation = new() { Direction = NavigationDirection.Down, Phase = NavigationPhase.Pressed };
        for (var i = 0; i < places.Items.Count + 2; i++)
        {
            await Task.Delay(210, timeout.Token);
            var focused = FocusManager.GetFocusedElement(XamlRoot);
            log($"places {i}/{places.Items.Count} focus={focused?.GetType().Name} link={windows.ActualWidth:F1}x{windows.ActualHeight:F1}");
            if (ReferenceEquals(focused, windows))
            {
                var select = ControllerFrame.Create();
                select.Connected = 1;
                select.PressedButtons = select.State.Buttons = 0x1000;
                Receive(select, true);
                return;
            }
            Receive(down, true);
            Receive(neutral, true);
        }
        throw new InvalidOperationException("Down did not reach the Windows picker");
    }

    internal async Task ChooseFileForValidationAsync(string target)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!IsLoaded || page is null || reading is not null) await Task.Delay(20, timeout.Token);
        Go(target);
        while (selectedPath != target || reading is not null) await Task.Delay(20, timeout.Token);
        await CommitAsync();
        if (!Result.SequenceEqual([target])) throw new InvalidOperationException("Fixture file selection failed.");
    }

    internal async Task ChooseFolderForValidationAsync(string target)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!IsLoaded || page is null || reading is not null) await Task.Delay(20,timeout.Token);
        await NavigateAsync(target,"",null,null,true,true);
        if (page?.Directory != target) throw new InvalidOperationException("Test folder was not selected.");
        await CommitAsync();
    }
    internal static async Task DesktopCheckAsync(FrameworkElement origin,string output)
    {
        Directory.CreateDirectory(output);
        var root = Directory.CreateTempSubdirectory("wr-file-interaction-");
        try
        {
            var nested=root.CreateSubdirectory("Folder with spaces");
            await File.WriteAllTextAsync(Path.Combine(root.FullName,"First.txt"),"1");
            await File.WriteAllTextAsync(Path.Combine(nested.FullName,"Second.txt"),"2");
            await File.WriteAllTextAsync(Path.Combine(output,"source.txt"),nested.FullName);
            var dialog = new FileBrowserDialog(new(FileBrowserMode.Multiple,"Attach files","Attach",root.FullName,Limit:16)){XamlRoot=origin.XamlRoot};
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(2));
            using var theme=NativePopupTheme.Dialog(dialog,origin);
            await dialog.PresentAsync(origin,timeout.Token);
            await File.WriteAllTextAsync(Path.Combine(output,"result.json"),System.Text.Json.JsonSerializer.Serialize(dialog.Result.Select(Path.GetFileName).ToArray()));
        }
        finally { root.Delete(true); }
    }
    internal static async Task ValidateAsync(FrameworkElement origin,string output)
    {
        var checks=new List<string>();
        var data=Directory.CreateTempSubdirectory("wr-picker-ui-");
        var folder=data.CreateSubdirectory("Screenshots");
        var picture=Path.Combine(folder.FullName,"Capture 001.png");
        var clip=Path.Combine(data.FullName,"Replay 001.mp4");
        var package=Path.Combine(data.FullName,"Widget update.wrwidget");
        await File.WriteAllTextAsync(picture,"fixture"); await File.WriteAllTextAsync(clip,"fixture"); await File.WriteAllTextAsync(package,"fixture");
        File.SetLastWriteTimeUtc(clip, DateTime.UtcNow.AddDays(-2));
        Directory.CreateDirectory(output);
        string? failure=null;
        try
        {
            if(Environment.GetCommandLineArgs().Contains("--file-picker-compact"))
            {
                Microsoft.UI.Windowing.AppWindow.GetFromWindowId(origin.XamlRoot.ContentIslandEnvironment.AppWindowId)
                    .Resize(new Windows.Graphics.SizeInt32(410,360));
                await Until(()=>origin.XamlRoot.Size.Width<440);
            }
            await Run(new(FileBrowserMode.Multiple,"Attach files to Discord","Attach",data.FullName,Limit:2),async d=>
            {
                Check(d.FocusWithinRows(),"Directory contents receive initial focus");
                if(origin.XamlRoot.Size.Width<440) Check(d.PositionsOwnPopup,"Small requesting window retains a work-area file browser");
                d.FocusRow(d.rows.Single(r=>r.Entry.Path==clip)); Press(d,0x1000);
                Check(d.picked.ContainsKey(clip),"Controller A checks the file");
                d.sortBox.Focus(FocusState.Keyboard);
                Press(d,0x1000);
                await Until(()=>d.sortBox.IsDropDownOpen);
                var down = ControllerFrame.Create();
                down.Connected = 1;
                down.DpadNavigation = new() { Direction = NavigationDirection.Down, Phase = NavigationPhase.Pressed };
                d.Receive(down,true);
                Press(d,0x1000);
                await Until(()=>!d.sortBox.IsDropDownOpen && d.reading is null);
                Check(d.rows[0].Entry.Folder && d.rows[1].Entry.Path==package && d.rows[2].Checked,
                    "Controller sorts newest first with folders first and selection intact");
                await Shot(d,"newest");
                Press(d,0x1000);
                await Until(()=>d.sortBox.IsDropDownOpen);
                d.Receive(down,true);
                Press(d,0x2000);
                Check(!d.sortBox.IsDropDownOpen && d.appliedSort==FileBrowserSort.Newest,"B cancels sort without leaving the folder");
                d.search.Text="REPLAY";
                await Until(()=>d.reading is null && d.rows.Length==1);
                d.sortBox.SelectedIndex=(int)FileBrowserSort.Oldest;
                await Until(()=>d.reading is null);
                Check(d.rows.Single().Entry.Path==clip && d.rows[0].Checked,"Sort keeps the query and checked result");
                d.search.Text="";
                await Until(()=>d.reading is null && d.rows.Length==3);
                Check(d.appliedSort==FileBrowserSort.Oldest && d.rows[1].Entry.Path==clip,"Clearing search keeps the new order");
                d.typeFilter.SelectedIndex=(int)FileBrowserFilter.Documents;
                await Until(()=>d.reading is null && d.rows.Length==1);
                Check(d.picked.Count==1 && d.rows[0].Entry.Folder,"File-type filtering preserves selection and folder navigation");
                d.typeFilter.SelectedIndex=0; await Until(()=>d.reading is null && d.rows.Length==3);
                d.Activate(d.rows.Single(r=>r.Entry.Folder)); await Until(()=>d.page?.Directory==folder.FullName && d.reading is null);
                d.sortBox.SelectedIndex=(int)FileBrowserSort.Name;
                await Until(()=>d.reading is null);
                d.FocusRow(d.rows.Single());
                var f=ControllerFrame.Create(); f.Connected=1; f.State.LeftTrigger=255; d.Receive(f,true);
                Check(d.picked.ContainsKey(picture),"L2 adds a file across folder navigation");
                f.State.LeftTrigger=0;d.Receive(f,true);
                d.search.Text="absent";await Until(()=>d.rows.Length==0 && d.reading is null);
                Check(d.picked.Count==2,"Search never drops hidden selections");
                d.ToggleReview(); Check(d.rows.Length==2 && d.reviewing,"Review includes selections from both folders");
                d.ToggleReview(); Press(d,0x2000); await Until(()=>d.page?.Directory==data.FullName && d.reading is null);
                await Task.Delay(100);
                Check(d.appliedSort==FileBrowserSort.Oldest && d.sortBox.SelectedIndex==(int)d.appliedSort,"Back restores the sort with the page");
                Check(d.FocusedRow()?.Entry.Path==folder.FullName,$"Back restores the folder row (focus={d.FocusedRow()?.Name}, selected={Path.GetFileName(d.selectedPath)}, items={d.rows.Length}, query={d.appliedQuery}, filter={d.appliedFilter}, native={FocusManager.GetFocusedElement(d.XamlRoot)?.GetType().Name})");
                d.Go(@"Z:invalid");await Until(()=>d.reading is null);
                Check(d.page!.Directory==data.FullName && d.picked.Count==2,"Invalid location preserves the current folder and selection");
                d.Go(clip); await Until(()=>d.FocusedRow()?.Entry.Path==clip && d.reading is null);
                await Shot(d,"attach");
                Press(d,0x4000); await Until(()=>d.closed);
                Check(d.Result.ToHashSet().SetEquals(new[]{clip,picture}),"Explicit commit returns exactly the selected files");
            });
            await Run(new(FileBrowserMode.Open,"Open media","Open",data.FullName){ Filter=WidgetProtocol.WidgetFileFilter.Media },async d=>
            {
                Check(d.typeFilter.Items.Count==3 && d.rows.Length==2,"Media picker offers only media types");
                d.typeFilter.SelectedIndex=1;
                await Until(()=>d.reading is null);
                Check(d.rows.Any(r=>r.Entry.Path==clip) && d.appliedFilter==FileBrowserFilter.Videos,"Videos includes playable video");
                await Shot(d,"media");
            });
            await Run(new(FileBrowserMode.Multiple,"Add music","Add",data.FullName){ Filter=WidgetProtocol.WidgetFileFilter.Audio },async d=>
            {
                Check(d.typeFilter.Visibility==Visibility.Collapsed && d.rows.Single().Entry.Folder,"Audio-only picker omits unrelated type choices");
                d.search.Text="no matches";
                await Until(()=>d.appliedQuery=="no matches" && d.reading is null);
                Check(d.rows.Length==0 && d.empty.Visibility==Visibility.Visible,"Search reports an empty folder match");
                d.search.Text="screen";
                d.sortBox.SelectedIndex=(int)FileBrowserSort.Newest;
                await Until(()=>d.reading is null && d.appliedQuery=="screen");
                Check(d.rows.Single().Entry.Path==folder.FullName && d.appliedSort==FileBrowserSort.Newest,"Sorting during search takes the latest query");
            });
            await Run(new(FileBrowserMode.Open,"Choose widget package","Review package",data.FullName,".wrwidget"),async d=>
            {
                Check(d.rows.All(r=>r.Entry.Folder || r.Entry.Path==package),"Settings retains the widget-package filter");
                d.Go(package);await Until(()=>d.selectedPath==package && d.reading is null);
                await d.CommitAsync(); Check(d.Result.SequenceEqual([package]),"Pasted package path is admitted after explicit confirmation");
            });
            await Run(new(FileBrowserMode.Folder,"Copy captures","Copy here",data.FullName),async d=>
            {
                Check(d.rows.Length==1 && d.rows[0].Entry.Folder,"Copy destination shows folders");
                Check(d.sortBox.Items.Count==3,"Folder mode omits file size");
                d.Activate(d.rows[0]); await Until(()=>d.page?.Directory==folder.FullName && d.reading is null);
                await Shot(d,"copy");await d.CommitAsync(); Check(d.Result.SequenceEqual([folder.FullName]),"Copy here returns the browsed folder");
            });
            await Run(new(FileBrowserMode.Save,"Save download","Save",data.FullName,".mp4","Replay 001.mp4"),async d=>
            {
                await d.CommitAsync(); Check(d.confirming && d.Result.Length==0,"Existing file requires separate replace confirmation");
                d.Back(); d.filename.Text="New replay"; await d.CommitAsync();
                Check(d.Result.SequenceEqual([Path.Combine(data.FullName,"New replay.mp4")]) && !File.Exists(d.Result[0]),"Save returns a destination without writing it");
            });
            await Run(new(FileBrowserMode.Open,"Choose file","Open",data.FullName),async d=>
            {
                d.Edit(d.search); await Until(()=>d.Keyboard is { IsLoaded:true });
                Check(true,"Controller search uses the existing on-screen keyboard");
                d.Keyboard!.Hide(); await Until(()=>d.Keyboard is null && d.body.IsLoaded);
                d.Cancel(); Check(d.Result.Length==0,"Keyboard dismissal and picker cancellation produce no selection");
            });
            await Run(new(FileBrowserMode.Folder, "Choose captures folder", "Choose", data.FullName), async d =>
            {
                d.newFolder.Focus(FocusState.Keyboard);
                Press(d, 0x1000);
                await Until(() => d.Keyboard is { IsLoaded: true });
                Check(!d.Keyboard!.IsCompact, "Controller new folder opens the full keyboard");
                d.Keyboard!.Handle(WidgetRail.WidgetProtocol.ControllerButton.B, WidgetRail.WidgetProtocol.ControllerEventPhase.Pressed);
                await Until(() => d.Keyboard is null && d.newFolder.IsLoaded);
                await Until(() => ReferenceEquals(FocusManager.GetFocusedElement(d.XamlRoot), d.newFolder));
                Check(true, "Folder-name cancel restores its button after the dialog reopens");
                Check(!Directory.Exists(Path.Combine(data.FullName, "New folder")), "Cancelling the folder name returns focus without creating anything");
                var opener = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(d.newFolder);
                ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)opener.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
                await Until(() => d.Keyboard is { IsLoaded: true });
                var first = d.Keyboard!;
                Check(first.IsCompact, "Desktop new folder opens the compact editor");
                SetName(first, folder.Name);
                first.Handle(WidgetRail.WidgetProtocol.ControllerButton.RightTrigger, WidgetRail.WidgetProtocol.ControllerEventPhase.Pressed);
                await Until(() => d.Keyboard is { IsLoaded: true } retry && !ReferenceEquals(first, retry));
                Check(d.Keyboard!.IsCompact && d.Keyboard.TakeValue() == folder.Name, "A duplicate folder name stays in the same mode for correction");
                SetName(d.Keyboard!, "Saved clips");
                d.Keyboard!.Handle(WidgetRail.WidgetProtocol.ControllerButton.RightTrigger, WidgetRail.WidgetProtocol.ControllerEventPhase.Pressed);
                var created = Path.Combine(data.FullName, "Saved clips");
                await Until(() => d.Keyboard is null && d.reading is null && d.FocusedRow()?.Entry.Path == created);
                Check(Directory.Exists(created) && d.Result.Length == 0, "Creating a folder focuses it without committing the picker");
                Press(d, 0x1000);
                await Until(() => d.page?.Directory == created && d.reading is null);
                await d.CommitAsync();
                Check(d.Result.SequenceEqual([created]), "The created folder can be chosen normally");
            });
            if (!Environment.GetCommandLineArgs().Contains("--file-picker-compact"))
            {
                var many=data.CreateSubdirectory("Large directory");
                await Task.Run(() =>
                {
                    for(var i=0;i<4096;i++)using(File.Create(Path.Combine(many.FullName,$"Capture {i:0000}.png"))){}
                });
                await Run(new(FileBrowserMode.Multiple,"Choose files","Choose",data.FullName,Limit:16),async d=>
                {
                    var begin=System.Diagnostics.Stopwatch.GetTimestamp();
                    await d.NavigateAsync(many.FullName,"",null,null,false,true);
                    Check(d.rows.Length==FileBrowserDirectory.PageSize && d.page!.HasMore,
                        $"4096 files produce one {d.rows.Length}-row native page in {System.Diagnostics.Stopwatch.GetElapsedTime(begin).TotalMilliseconds:F0} ms");
                    d.Page(1);await Until(()=>d.reading is null);
                    Check(d.rows[0].Name=="Capture 0128.png","Next page preserves file order");
                    var unavailable = many.FullName + "-unavailable";
                    Directory.Move(many.FullName, unavailable);
                    try
                    {
                        d.Page(-1);
                        await Until(() => d.reading is null);
                        Check(d.pages.Count == 1 && d.rows[0].Name == "Capture 0128.png" && d.notice.Visibility == Visibility.Visible,
                            "A failed page read keeps the current entries and previous-page cursor");
                        d.sortBox.SelectedIndex=(int)FileBrowserSort.Oldest;
                        await Until(()=>d.reading is null);
                        Check(d.sortBox.SelectedIndex==(int)FileBrowserSort.Name && d.pages.Count==1 && d.rows[0].Name=="Capture 0128.png",
                            "An unavailable folder restores both the prior sort and page");
                    }
                    finally { Directory.Move(unavailable, many.FullName); }
                    d.Page(-1);await Until(()=>d.reading is null);
                    Check(d.rows[0].Name=="Capture 0000.png","Previous page restores its first entry");
                    d.Page(1);await Until(()=>d.reading is null);
                    d.sortBox.SelectedIndex=(int)FileBrowserSort.Largest;
                    await Until(()=>d.reading is null);
                    Check(d.pages.Count==0 && d.cursor is null && d.rows[0].Name=="Capture 0000.png","New sort discards old page cursors");
                    d.Go(many.FullName); d.Go(folder.FullName); await Until(()=>d.reading is null);
                    Check(d.page?.Directory==folder.FullName && d.rows.Length==1,"A superseded large-directory read cannot replace the current folder");
                    Press(d, 0x100);
                    await Until(() => d.page?.Directory == data.FullName && d.reading is null);
                    Check(d.FocusedRow()?.Entry.Path == folder.FullName, "LB opens the parent and reveals the folder just left");
                    d.Go(many.FullName);
                    await Until(() => d.page?.Directory == many.FullName && d.reading is null);
                    d.FocusRow(d.rows[80]);
                    Press(d, 0x1000);
                    Check(d.picked.Count == 1, "Controller can select a file deep in a long list");
                    Press(d, 0x10);
                    await Until(() => d.closed);
                    Check(d.Result.Length == 0, "Menu cancels from the list without committing the checked file");
                });
            }
        }
        catch(Exception error){failure=error.ToString();}
        finally {data.Delete(true);await File.WriteAllTextAsync(Path.Combine(output,"result.json"),System.Text.Json.JsonSerializer.Serialize(new{passed=failure is null,checks,failure}));}

        async Task Run(FileBrowserRequest request,Func<FileBrowserDialog,Task> test)
        {
            var dialog=new FileBrowserDialog(request){XamlRoot=origin.XamlRoot};
            using var theme=NativePopupTheme.Dialog(dialog,origin);
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var showing=dialog.PresentAsync(origin,deadline.Token);
            try {await Until(()=>dialog.page is not null && dialog.reading is null && dialog.IsLoaded);await test(dialog);}
            finally {if(!dialog.closed)dialog.Cancel();await showing;}
        }
        static void SetName(DependencyObject root, string value)
        {
            if (root is TextBox box) { box.Text = value; return; }
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.TryDequeue(out var node))
            {
                if (node is TextBox editor) { editor.Text = value; return; }
                for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node); i++)
                    queue.Enqueue(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i));
            }
            throw new InvalidOperationException("The folder name editor was not realized.");
        }
        void Check(bool ok,string label){if(!ok)throw new InvalidOperationException(label);checks.Add(label);}
        static async Task Until(Func<bool> predicate)
        {using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));while(!predicate())await Task.Delay(20,timeout.Token);}
        static void Press(FileBrowserDialog d,ushort mask)
        {
            var frame=ControllerFrame.Create();frame.Connected=1;d.Receive(frame,true);
            frame.PressedButtons=frame.State.Buttons=mask;d.Receive(frame,true);
            frame.PressedButtons=frame.State.Buttons=0;frame.ReleasedButtons=mask;d.Receive(frame,true);
        }
        async Task Shot(FileBrowserDialog dialog,string name)
        {
            await Task.Delay(220);
            var bitmap=new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
            await bitmap.RenderAsync(dialog.DialogTemplatePart("BackgroundElement")??dialog);
            using var stream=new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var encoder=await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,stream);
            encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                (uint)bitmap.PixelWidth,(uint)bitmap.PixelHeight,96,96,(await bitmap.GetPixelsAsync()).ToArray());
            await encoder.FlushAsync();stream.Seek(0);using var dest=File.Create(Path.Combine(output,name+".png"));await stream.AsStreamForRead().CopyToAsync(dest);
        }
    }
    private bool FocusWithinRows()=>FocusedRow() is not null;
}
