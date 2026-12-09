using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using OpenDcs.Core;
using OpenDcs.Tekla;

namespace OpenDcs.UI
{
    public sealed class ViewModel : Observable
    {
        private Options options = new Options();
        public Options Options { get => options; set => Set(ref options, value); }
    }
    public sealed class MainController : IDisposable
    {
        private readonly Window window;
        private readonly StaRunner worker = new StaRunner();
        private readonly ViewModel vm = new ViewModel();
        private readonly ObservableCollection<ColorGroup> rows = new ObservableCollection<ColorGroup>();
        private readonly DataGrid grid;
        private readonly ICollectionView view;
        private Engine engine;
        private CancellationTokenSource cancellation;
        private ColorSpec quickColor = new ColorSpec();
        private bool busy, connected, closing;
        private string scanIdentity, pendingPresetIdentity, modelName = "";
        private RunResult lastRun;
        private bool colorsDirty;
        private readonly System.Windows.Threading.DispatcherTimer colorSaveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        private T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
        public MainController(Window window)
        {
            this.window = window; FixComboTags(window); window.DataContext = vm;
            rows.CollectionChanged += (sender, change) =>
            {
                if (change.OldItems != null) foreach (ColorGroup row in change.OldItems) row.PropertyChanged -= RowStyleChanged;
                if (change.NewItems != null) foreach (ColorGroup row in change.NewItems) row.PropertyChanged += RowStyleChanged;
            };
            colorSaveTimer.Tick += async (sender, change) =>
            {
                if (busy || !connected || !colorsDirty) return;
                colorSaveTimer.Stop();
                await Work(async (token, progress) => { await SaveColors(); });
            };
            grid = Find<DataGrid>("Groups"); grid.ItemsSource = rows; view = CollectionViewSource.GetDefaultView(rows);
            view.Filter = item => ((ColorGroup)item).Key.IndexOf(Find<TextBox>("Filter").Text, StringComparison.OrdinalIgnoreCase) >= 0;
            Find<TextBox>("Filter").TextChanged += (s,e) => { view.Refresh(); Counts(); };
            Find<ComboBox>("Mode").SelectionChanged += (s,e) => ModeChanged();
            Find<ComboBox>("ScanFrom").SelectionChanged += (s,e) => RefreshScopeLabels();
            Find<ComboBox>("Scope").SelectionChanged += (s,e) => RefreshScopeLabels();
            Click("CaptureDrawings", async () => await Work(async(token,progress)=>
            {
                await SaveColors();
                // A different drawing list changes the target, not the meaning of
                // existing Profile/Phase/Material colors. Keep the chosen table usable.
                Find<TextBlock>("CapturedCount").Text = "No captured drawings";
                var selected = await worker.Run(()=>engine.CaptureSelectedDrawings());
                var options=vm.Options.Copy(); options.Scope=ApplyScope.SelectedDrawings; options.ScanFrom=ScanSource.SelectedDrawings; vm.Options=options;
                Find<TextBlock>("CapturedCount").Text = selected.ToString(); RefreshScopeLabels();
                Status(selected + " — click Scan captured drawings, review colors, then Apply. No manual opening is needed.");
            }));
            Click("ClearDrawings", async () => await Work(async(token,progress)=>
            {
                await worker.Run(()=>{engine.ClearCapturedDrawings();return true;});
                Find<TextBlock>("CapturedCount").Text="No captured drawings";
                Status("Captured list cleared. Select rows in Document Manager and capture them again.");
            }));
            Click("Scan", async () => await Work(async (token,progress) =>
            {
                await SaveColors();
                var options = vm.Options.Copy(); var result = await worker.Run(() => { var found = engine.Scan(options,token,progress); engine.LoadProjectColors(options,found); return found; });
                var previous = rows.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase);
                if (scanIdentity == options.ScanIdentity || pendingPresetIdentity == options.ScanIdentity) foreach (var row in result) if (previous.TryGetValue(row.Key,out var old)) row.CopyStyle(old);
                rows.Clear(); foreach (var row in result) rows.Add(row);
                scanIdentity = options.ScanIdentity; colorsDirty = true; await SaveColors(); pendingPresetIdentity = null; Counts(); Status($"Scan complete — {rows.Count} groups, {rows.Sum(g=>g.Count)} unique model parts" + (engine.LastExcluded > 0 ? $", {engine.LastExcluded} excluded by your exclusion list." : "."));
            }));
            Click("SelectAll", () => { grid.SelectAll(); return Task.CompletedTask; });
            Click("SkipAll", () => { foreach (var g in Displayed()) g.Skip = true; return Task.CompletedTask; });
            Click("ResetColors", () =>
            {
                foreach (var row in rows) { var c = Palette.Default(row.Key,vm.Options.Mode,row.Number-1); row.Line=c; row.Face=c.Copy(); row.LineEnabled=true; row.FaceEnabled=false; row.Opacity=50; row.Skip=false; row.SkipLegend=false; }
                Palette.SeparateDefaults(rows, vm.Options.Mode);
                Status("Default row colors restored; drawings are unchanged until Apply."); return Task.CompletedTask;
            });
            Click("PrintColors", () =>
            {
                RequireRows();
                var selected = SelectedOrAll();
                PrintPalette.Assign(selected, rows, Faces());
                Status($"Print colors assigned to {selected.Count} groups ({(Faces() ? "faces" : "lines")}). Other settings unchanged. Use Preview, then Save Preset to reuse colors.");
                return Task.CompletedTask;
            });
            Click("QuickColor", () => { var c=ColorPicker.Pick(window,quickColor); if(c!=null){quickColor=c; var button=Find<Button>("QuickColor");button.Content=c.Label;button.Background=(Brush)new SwatchConverter().Convert(c,null,null,null);button.Foreground=(Brush)new ContrastConverter().Convert(c,null,null,null);} return Task.CompletedTask; });
            Click("QuickApply", () => { foreach(var r in SelectedOrAll()) if(Faces()){r.Face=quickColor.Copy();r.FaceEnabled=true;}else{r.Line=quickColor.Copy();r.LineEnabled=true;} Status("Color assigned to rows. Use Preview or Apply to update drawings.");return Task.CompletedTask; });
            Click("QuickOn", () => { foreach(var r in SelectedOrAll()) if(Faces())r.FaceEnabled=true;else r.LineEnabled=true;return Task.CompletedTask; });
            Click("QuickOff", () => { foreach(var r in SelectedOrAll()) if(Faces())r.FaceEnabled=false;else r.LineEnabled=false;return Task.CompletedTask; });
            Click("SetOpacity", () =>
            {
                if(!double.TryParse(Find<TextBox>("QuickOpacity").Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var value)||double.IsNaN(value)||double.IsInfinity(value)||value<0||value>100)throw new InvalidOperationException("Enter a percentage from 0 to 100.");
                foreach(var row in SelectedOrAll())row.Opacity=value;Status($"Face opacity set to {value:0.##}%.");return Task.CompletedTask;
            });
            Click("ByClass", () =>
            {
                int changed=0,mixed=0;
                foreach(var row in SelectedOrAll())
                {
                    if(string.IsNullOrWhiteSpace(row.ModelClass)){mixed++;continue;}
                    if(int.TryParse(row.ModelClass,out int n)){row.Line=Palette.Default(row.ModelClass,GroupMode.Class,Math.Abs(n % 1000));row.Face=row.Line.Copy();changed++;}
                }
                Status($"Class palette assigned to {changed} groups; {mixed} mixed-class groups unchanged. Use Class mode to separate them.");return Task.CompletedTask;
            });
            Click("SavePreset", () => { RequireRows(); var dialog=new SaveFileDialog{Filter="Drawing color preset (*.dcs)|*.dcs",FileName="ColorScheme.dcs"};if(dialog.ShowDialog(window)==true){JsonFiles.Write(dialog.FileName,new Preset{Options=vm.Options.Copy(),Groups=rows.Select(r=>r.Copy()).ToList()});Status("Preset saved.");}return Task.CompletedTask; });
            Click("LoadPreset", () =>
            {
                var dialog=new OpenFileDialog{Filter="Drawing color preset (*.dcs)|*.dcs"};
                if(dialog.ShowDialog(window)==true)
                {
                    var preset=Preset.Load(dialog.FileName);bool same=scanIdentity==preset.Options.ScanIdentity;
                    if(!same && rows.Count>0) throw new InvalidOperationException("This preset uses "+preset.Options.ScanIdentity+". Select that grouping and scan before loading it.");
                    // Loading a scheme must never broaden the user's operation scope.
                    preset.Options.Scope=vm.Options.Scope;preset.Options.DrawingType=vm.Options.DrawingType;preset.Options.ScanFrom=vm.Options.ScanFrom;
                    vm.Options=preset.Options;var map=preset.Groups.ToDictionary(r=>r.Key,StringComparer.OrdinalIgnoreCase);int matched=0;
                    foreach(var r in rows)if(map.TryGetValue(r.Key,out var saved)){r.CopyStyle(saved);matched++;}
                    if(rows.Count==0){foreach(var r in preset.Groups){r.Count=0;r.Weight=0;rows.Add(r);}scanIdentity=null;pendingPresetIdentity=preset.Options.ScanIdentity;}
                    ModeChanged();Counts();Status($"Preset loaded — {matched} scanned groups matched. "+(scanIdentity==null?"Scan the model before applying.":""));
                }
                return Task.CompletedTask;
            });
            Click("Export", () =>
            {
                RequireRows();var dialog=new SaveFileDialog{Filter="HTML color report (*.html)|*.html",FileName="ColorReport_By"+vm.Options.Mode+"_"+DateTime.Now.ToString("yyyyMMdd")+".html"};
                if(dialog.ShowDialog(window)==true){Report.WriteHtml(dialog.FileName,modelName,vm.Options,rows,lastRun);Status("Report exported. Open it in a browser to print or save as PDF.");}return Task.CompletedTask;
            });
            Click("Preview", async () =>
            {
                RequireRows(); await Work(async (token,progress) =>
                {
                    var options=vm.Options.Copy();var snapshot=rows.Select(r=>r.Copy()).ToList();
                    lastRun=await worker.Run(()=>engine.Preview(options,snapshot,token,progress));Status(lastRun.ToString());
                    var answer=MessageBox.Show(window,"Preview applied to the open drawing.\n"+lastRun+"\n\nScope: "+ScopeLabel()+" | Type: "+options.DrawingType+"\n\nYES — Apply colors to the selected scope.\nNO — Undo preview and restore previous colors.\nCANCEL — Keep preview; do nothing else.","Preview ready",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
                    if(answer==MessageBoxResult.Yes)
                    {
                        BatchPlan approved = null;
                        if(options.Scope!=ApplyScope.OpenDrawing)
                        {
                            approved = await ConfirmBatch(options,snapshot,token,progress);
                            if (approved == null) { await worker.Run(()=>{engine.UndoPreview();return true;}); Status("Preview undone."); return; }
                        }
                        lastRun=await worker.Run(()=>engine.Apply(options,snapshot,token,progress,false,approved));Status(lastRun.ToString());ShowFailures();
                    }
                    else if(answer==MessageBoxResult.No){await worker.Run(()=>{engine.UndoPreview();return true;});Status("Preview undone — previous colors restored.");}
                    else{await worker.Run(()=>{engine.KeepPreview();return true;});Status("Preview kept and saved. Undo last operation is available.");}
                });
            });
            Click("Apply", async () => {RequireRows();await Apply(false);});
            Click("ResetDrawings", async () =>
            {
                if(MessageBox.Show(window,"Restore the pre-coloring state recorded by this replacement for the selected scope?\nParts without an OpenDCS backup stay unchanged.\nScope: "+ScopeLabel(),"Reset Drawings",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                await Apply(true);
            });
            Click("SelectParts", async () => { RequireRows(); var selected = SelectedOrAll().Select(r=>r.Copy()).ToList(); var options = vm.Options.Copy(); await Work(async (token,progress)=> { int n=await worker.Run(()=>engine.SelectGroups(options,selected));Status(n+" drawing parts selected in Tekla."); }); });
            Click("SelectLegend", async () => await Work(async (token,progress)=> { int n=await worker.Run(()=>engine.SelectLegend());Status(n+" legend objects selected together. Use Tekla Move to move the selection."); }));
            Click("UpdateLegend", async () => await LegendAction(false));
            Click("PlaceLegend", async () => await LegendAction(true));
            Click("UndoLast", async () =>
            {
                if(MessageBox.Show(window,"Undo the last saved Daywalker operation, including its completed drawings and legend? The open drawing will be saved first.","Undo last operation",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
                await Work(async(token,progress)=> { lastRun=await worker.Run(()=>engine.UndoLast(token,progress));Status(lastRun.ToString());ShowFailures(); });
            });
            Click("UseTemplate", async () => await Work(async(token,progress)=>
            {
                await SaveColors(); int index=Find<ComboBox>("WorkflowTemplate").SelectedIndex;
                var options=WorkflowTemplates.Create(index,vm.Options);
                var found=await worker.Run(()=>engine.Scan(options,token,progress));
                WorkflowTemplates.Style(found,index); vm.Options=options;
                rows.Clear();foreach(var row in found)rows.Add(row); scanIdentity=options.ScanIdentity; pendingPresetIdentity=null;
                colorsDirty=true;await SaveColors();ModeChanged();Counts();Status("Template loaded and scanned. Review colors, then Preview.");
            }));
            Click("InspectBatch", async () => { RequireRows(); await Work(async(token,progress)=> { var plan=await worker.Run(()=>engine.InspectBatch(vm.Options.Copy(),rows.Select(r=>r.Copy()).ToList(),token,progress)); BatchReview.Show(window,plan,false);Status(plan.ToString()); }); });
            // Dark mode: windows switch through Tag (bound to the Dark switch); menus, tooltips,
            // popups, dialogs and the GA Tools window follow here.
            Theme.Apply(Theme.IsDark(window));
            var darkSwitch = Find<CheckBox>("DarkMode");
            RoutedEventHandler themeChanged = (s, e) => { bool dark = darkSwitch.IsChecked == true; Theme.Apply(dark); GaToolsController.SyncTheme(window.Tag); };
            darkSwitch.Checked += themeChanged; darkSwitch.Unchecked += themeChanged;
            Click("IconStyleButton", () =>
            {
                var style = IconStyle.Choose(window); if (style == null) return Task.CompletedTask;
                IconStyle.Use(style);
                var report = IconStyle.InstallToTekla(style);
                Status("Icon design " + style + " selected. " + report.Split('\n')[0]);
                MessageBox.Show(window, report, "Icon style", MessageBoxButton.OK, MessageBoxImage.Information);
                return Task.CompletedTask;
            });
            Click("GaTools", () => { GaToolsController.Show(window); return Task.CompletedTask; });
            Click("ExcludeGroups", async () =>
            {
                var selected = grid.SelectedItems.Cast<ColorGroup>().ToList();
                if (selected.Count == 0) throw new InvalidOperationException("Select the groups to exclude first (e.g. the D20 anchor bolts).");
                var field = Exclusions.FieldFor(vm.Options.Mode);
                if (field == null) throw new InvalidOperationException(vm.Options.Mode + " groups cannot become exclusion rules. Use Skip for them, or add a rule by Profile / Name in GA Tools.");
                if (MessageBox.Show(window, "Exclude " + selected.Count + " group(s) from every scan and apply?\n\n" + string.Join("\n", selected.Take(12).Select(r => r.Key)) + (selected.Count > 12 ? "\n…" : "")
                    + "\n\nThey will not be colored or changed. The rule is saved with the model; remove it in GA Tools > Exclusions.", "Exclude groups", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                await Work(async (token, progress) =>
                {
                    var rules = await worker.Run(() => engine.GetExclusions());
                    rules.AddRange(selected.Select(r => new ExclusionRule { Field = field.Value, Pattern = r.Key }));
                    await worker.Run(() => { engine.SaveExclusions(rules); return true; });
                    foreach (var r in selected) rows.Remove(r);
                    colorsDirty = true; await SaveColors(); Counts();
                    Status(selected.Count + " group(s) excluded. They are ignored by Scan, Preview and Apply (and by GA Tools).");
                });
            });
            Click("Pin", () => {window.Topmost=!window.Topmost;Status(window.Topmost?"Always on top enabled.":"Always on top disabled.");return Task.CompletedTask;});
            Click("About", () => {MessageBox.Show(window,"Daywalker Color Studio — Tekla 2026\nVersion 0.9.0 — GA tools moved to the separate Daywalker GA Studio; new GA Tools layout without scrolling; GA: mark rules per member type, text direction, arrange selected marks, batch restyle; marks on the part turned along the member, position along member, staggering, compact Marks tab, better row filters; GA table shows profile and name per assembly, loose plates not listed; marks retry step by step and report what Tekla refuses; member outlines from axis when exact outline unavailable; marks fall back to a simpler text if Tekla refuses one; GA: members on the grid line no longer read as cut, plates skipped, two-line assembly marks; assembly mark shows profile in brackets; starts with several Tekla windows open; GA Tools: background batch on ticked GA drawings, separate GA window; assemblies-only reading, assembly mark with main profile, mark size/frame fixed; mark style, overlap spreading, levels, mark table, check, presets, batch, dark mode by default, stronger interface contrast, GA Tools, exclusions, vivid print-safe colors.\n\nOpacity defaults to 50%, adjustable to 100%. White tint and open ANSI31 hatch are available. Hatch density is approximate; true alpha transparency is not verified.\n\nBeta build, tested by the author on his own models only. Always work on a copy of your model and check results before issuing drawings.\n\nFree and open source (MIT licence): https://github.com/mohammedabdo4040-hub/Daywalker-Tekla-Tools","About",MessageBoxButton.OK,MessageBoxImage.Information);return Task.CompletedTask;});
            Find<Button>("Cancel").Click+=(s,e)=>cancellation?.Cancel();
            grid.AddHandler(Button.ClickEvent,new RoutedEventHandler((s,e)=>
            {
                if(e.OriginalSource is Button button && button.DataContext is ColorGroup row && button.Tag is string tag && (tag=="Line"||tag=="Face"))
                {var color=ColorPicker.Pick(window,tag=="Line"?row.Line:row.Face);if(color!=null){if(tag=="Line"){row.Line=color;row.LineEnabled=true;}else{row.Face=color;row.FaceEnabled=true;}}e.Handled=true;}
            }));
            window.Loaded+=async(s,e)=>await Work(async(token,progress)=>
            {
                modelName=await worker.Run(()=>{engine=new Engine();return engine.Connect();});connected=true;Find<TextBlock>("Connection").Text="Connected: "+modelName;Status("Connected. Select a grouping and Scan.");
            },true);
            window.Closing+=(s,e)=>{if(colorsDirty && !busy && connected){e.Cancel=true;closing=true;_ = Work(async(token,progress)=>await SaveColors());return;}if(busy){e.Cancel=true;closing=true;cancellation?.Cancel();Status("Cancelling before closing…");}};
            ModeChanged(); RefreshScopeLabels();
        }
        private static void FixComboTags(DependencyObject item)
        {
            if(item is ComboBox combo)
            {
                var binding=BindingOperations.GetBinding(combo,ComboBox.SelectedValueProperty);
                string path=binding?.Path?.Path;
                if(path!=null&&path.StartsWith("Options."))
                {
                    var type=typeof(Options).GetProperty(path.Substring(8))?.PropertyType;
                    if(type!=null&&type.IsEnum)foreach(ComboBoxItem choice in combo.Items)choice.Tag=Enum.Parse(type,(string)choice.Tag);
                }
            }
            foreach(var child in LogicalTreeHelper.GetChildren(item).OfType<DependencyObject>())FixComboTags(child);
        }
        private async Task Apply(bool reset)
        {
            await Work(async(token,progress)=>
            {
                var options=vm.Options.Copy();var snapshot=rows.Select(r=>r.Copy()).ToList(); BatchPlan approved=null;
                if(options.Scope!=ApplyScope.OpenDrawing) { approved=await ConfirmBatch(options,snapshot,token,progress,reset);if(approved==null)return; }
                lastRun=await worker.Run(()=>engine.Apply(options,snapshot,token,progress,reset,approved));Status(lastRun.ToString());ShowFailures();
            });
        }
        private void ShowFailures()
        {
            if(lastRun==null)return;
            var special=lastRun.Messages.Where(m=>m.Contains("previous backup archived") || m.Contains("locked") || m.Contains("unavailable") || m.Contains("failed")).ToList();
            if(lastRun.Failed>0 || special.Count>0)
                MessageBox.Show(window,string.Join("\n",lastRun.Messages),"Operation results",MessageBoxButton.OK,lastRun.Failed>0?MessageBoxImage.Warning:MessageBoxImage.Information);
        }
        private async Task<BatchPlan> ConfirmBatch(Options options, IList<ColorGroup> snapshot, CancellationToken token, IProgress<string> progress, bool reset=false)
        {
            var plan=await worker.Run(()=>engine.InspectBatch(options,snapshot,token,progress,reset));
            return BatchReview.Show(window,plan,true) ? plan : null;
        }
        private void RowStyleChanged(object sender, PropertyChangedEventArgs e) { colorsDirty=true;colorSaveTimer.Stop();colorSaveTimer.Start(); }
        private async Task SaveColors()
        {
            if (!colorsDirty) return;
            if (!connected || scanIdentity == null || rows.Count==0) { colorsDirty=false; return; }
            var identity=scanIdentity; var snapshot=rows.Select(r=>r.Copy()).ToList();
            await worker.Run(()=>{engine.SaveProjectColors(identity,snapshot);return true;});colorsDirty=false;
        }
        private async Task LegendAction(bool pick)
        {
            RequireRows(); var options=vm.Options.Copy();var snapshot=rows.Select(r=>r.Copy()).ToList();
            await Work(async(token,progress)=>
            {
                bool pinned=window.Topmost;
                try { if(pick){window.Topmost=false;window.WindowState=WindowState.Minimized;Status("Pick the top-left point in Tekla; Esc cancels.");}
                    lastRun=await worker.Run(()=>engine.UpdateLegend(options,snapshot,pick,token));Status("Legend updated and saved; part colors unchanged.");
                }
                finally { if(pick){window.WindowState=WindowState.Normal;window.Topmost=pinned;window.Activate();} }
            });
        }
        private void RequireRows()
        {
            if(!grid.CommitEdit(DataGridEditingUnit.Cell,true)||!grid.CommitEdit(DataGridEditingUnit.Row,true))
                throw new InvalidOperationException("Finish editing the current cell with a valid value before continuing.");
            KeyboardCommit();
            if(rows.Count==0)throw new InvalidOperationException("Scan the model or open drawing first.");
            if(scanIdentity!=vm.Options.ScanIdentity)throw new InvalidOperationException("The grouping changed or a preset was loaded without scanning. Scan that grouping before Apply. Changing only the captured drawing list keeps the current color table.");
        }
        private void KeyboardCommit(){System.Windows.Input.Keyboard.ClearFocus();}
        private bool Faces()=>Find<ComboBox>("QuickTarget").SelectedIndex==1;
        private List<ColorGroup> Displayed()=>view.Cast<ColorGroup>().ToList();
        private List<ColorGroup> SelectedOrAll()=>grid.SelectedItems.Count>0?grid.SelectedItems.Cast<ColorGroup>().ToList():Displayed();
        private void Counts()=>Find<TextBlock>("GroupCount").Text=$"{Displayed().Count} / {rows.Count} groups";
        private string ScopeLabel()=>vm.Options.Scope==ApplyScope.OpenDrawing?"Open drawing":vm.Options.Scope==ApplyScope.SelectedDrawings?"Captured drawings":"All drawings";
        private void RefreshScopeLabels()
        {
            Find<Button>("Scan").Content=vm.Options.ScanFrom==ScanSource.SelectedDrawings?"Scan captured drawings":vm.Options.ScanFrom==ScanSource.OpenDrawing?"Scan open drawing":"Scan model";
            Find<Button>("Apply").Content="Apply ("+ScopeLabel()+")";
        }
        private void ModeChanged(){Find<StackPanel>("UdaPanel").Visibility=vm.Options.Mode==GroupMode.UDA?Visibility.Visible:Visibility.Collapsed;Find<TextBlock>("Subtitle").Text="Color Drawings by "+(vm.Options.Mode==GroupMode.Profile?"Profile Section":vm.Options.Mode.ToString());}
        private void Status(string text)=>Find<TextBlock>("Status").Text=text;
        private void Click(string name,Func<Task> action)=>Find<Button>(name).Click+=async(s,e)=>{try{await action();}catch(Exception ex){Program.Log(ex);MessageBox.Show(window,ex.Message,"Daywalker Color Studio",MessageBoxButton.OK,MessageBoxImage.Error);}};
        private async Task Work(Func<CancellationToken,IProgress<string>,Task> action,bool connecting=false)
        {
            if(busy)return;if(!connecting&&!connected)throw new InvalidOperationException("No Tekla connection. Open Tekla 2026 and restart this tool.");
            busy=true;cancellation=new CancellationTokenSource();Find<Grid>("Editor").IsEnabled=false;Find<ProgressBar>("Progress").Visibility=Visibility.Visible;Find<Button>("Cancel").Visibility=Visibility.Visible;
            try{await action(cancellation.Token,new Progress<string>(Status));}
            catch(OperationCanceledException){Status("Cancelled. Changes to completed drawings remain saved; the current drawing was rolled back.");}
            catch(Exception ex){closing=false;Program.Log(ex);Status("Operation failed: "+ex.Message);MessageBox.Show(window,ex.Message,"Daywalker Color Studio",MessageBoxButton.OK,MessageBoxImage.Error);}
            finally{busy=false;cancellation.Dispose();cancellation=null;Find<Grid>("Editor").IsEnabled=true;Find<ProgressBar>("Progress").Visibility=Visibility.Collapsed;Find<Button>("Cancel").Visibility=Visibility.Collapsed;if(closing)window.Close();}
        }
        public void Dispose(){colorSaveTimer.Stop();worker.Dispose();}
    }
}
