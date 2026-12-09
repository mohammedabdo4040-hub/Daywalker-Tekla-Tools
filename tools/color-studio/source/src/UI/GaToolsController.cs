using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using OpenDcs.Core;
using OpenDcs.Tekla;

namespace OpenDcs.UI
{
    /// <summary>GA Tools window: an independent add-on with its own Tekla thread and engine.</summary>
    public sealed class GaToolsController : IDisposable
    {
        private static GaToolsController open;
        private readonly Window window;
        private readonly StaRunner worker = new StaRunner();
        private readonly GaEngine engine = new GaEngine();
        private readonly ObservableCollection<GaGroup> rows = new ObservableCollection<GaGroup>();
        private readonly ObservableCollection<ExclusionRule> rules = new ObservableCollection<ExclusionRule>();
        private readonly ObservableCollection<GaDrawingInfo> gaDrawings = new ObservableCollection<GaDrawingInfo>();
        private ICollectionView drawingView;
        private readonly ObservableCollection<GaMarkRule> markRules = new ObservableCollection<GaMarkRule>();
        private readonly DataGrid grid;
        private readonly ICollectionView view;
        private CancellationTokenSource cancellation;
        private bool busy, connected;
        private T Find<T>(string name) where T : FrameworkElement => (T)window.FindName(name);

        /// <summary>Opens the GA Tools window (one at a time) next to the main window.</summary>
        public static void Show(Window owner)
        {
            if (open != null) { open.window.Activate(); return; }
            Window w;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("OpenDcs.UI.GaToolsWindow.xaml"))
            { if (stream == null) throw new InvalidOperationException("GA Tools window resource is missing."); w = (Window)XamlReader.Load(stream); }
            // Not owned by the main window: each window can be minimized or closed on its own
            // (the program keeps running while either window is open).
            w.Tag = owner.Tag; w.Icon = owner.Icon;
            open = new GaToolsController(w);
            w.Closed += (s, e) => { open?.Dispose(); open = null; };
            w.Show();
        }

        /// <summary>GA Studio: the GA window as the program's own main window (dark by default, own icon).</summary>
        public static Window CreateStandalone()
        {
            Window w;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("OpenDcs.UI.GaToolsWindow.xaml"))
            { if (stream == null) throw new InvalidOperationException("GA window resource is missing."); w = (Window)XamlReader.Load(stream); }
            w.Tag = true; Theme.Apply(true);
            try
            {
                using (var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("Daywalker.Brand.GaIcon.png"))
                    if (icon != null) w.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(icon, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            }
            catch (Exception ex) { Program.Log(ex); }
            if (w.FindName("GaDark") is CheckBox dark) { dark.Visibility = Visibility.Visible; RoutedEventHandler h = (s, e) => Theme.Apply(dark.IsChecked == true); dark.Checked += h; dark.Unchecked += h; }
            open = new GaToolsController(w);
            w.Closed += (s, e) => { open?.Dispose(); open = null; };
            return w;
        }

        /// <summary>Keeps an open GA Tools window in step with the main window's Dark switch.</summary>
        public static void SyncTheme(object tag) { if (open != null) open.window.Tag = tag; }

        private GaToolsController(Window window)
        {
            this.window = window;
            grid = Find<DataGrid>("Groups"); grid.ItemsSource = rows; view = CollectionViewSource.GetDefaultView(rows);
            view.Filter = item => Matches((GaGroup)item, Find<TextBox>("Filter").Text);
            Find<TextBox>("Filter").TextChanged += (s, e) => view.Refresh();
            Find<ListBox>("ExclusionList").ItemsSource = rules;
            try { Find<Image>("GaLogo").Source = BrandAssets.Logo(); } catch (Exception ex) { Program.Log(ex); }
            Find<ComboBox>("GroupBy").SelectionChanged += (s, e) => Regroup();
            Find<ListBox>("RuleList").ItemsSource = markRules;
            Find<ListBox>("RuleList").SelectionChanged += (s, e) => { if (Find<ListBox>("RuleList").SelectedItem is GaMarkRule r) LoadRule(r); };
            Click("RuleAdd", () => { markRules.Add(RuleFromEditor()); Status(markRules.Count + " rule(s). Rules apply to Create marks, Restyle and Batch."); return Task.CompletedTask; });
            Click("RuleUpdate", () =>
            {
                int i = Find<ListBox>("RuleList").SelectedIndex; if (i < 0) throw new InvalidOperationException("Select a rule in the list first.");
                markRules[i] = RuleFromEditor(); Find<ListBox>("RuleList").SelectedIndex = i; return Task.CompletedTask;
            });
            Click("RuleRemove", () => { int i = Find<ListBox>("RuleList").SelectedIndex; if (i >= 0) markRules.RemoveAt(i); return Task.CompletedTask; });
            Click("RuleUp", () => { int i = Find<ListBox>("RuleList").SelectedIndex; if (i > 0) { markRules.Move(i, i - 1); Find<ListBox>("RuleList").SelectedIndex = i - 1; } return Task.CompletedTask; });
            Click("RuleDown", () => { int i = Find<ListBox>("RuleList").SelectedIndex; if (i >= 0 && i < markRules.Count - 1) { markRules.Move(i, i + 1); Find<ListBox>("RuleList").SelectedIndex = i + 1; } return Task.CompletedTask; });
            void Arr(string button, GaArrange action) => Click(button, async () =>
            {
                double step = Number("ArrStep", 0.1, 200);
                await Work(async (t, p) => { var r = await worker.Run(() => engine.ArrangeMarks(action, step, t)); Report(r, "Arrange marks"); });
            });
            Arr("ArrRow", GaArrange.AlignRow); Arr("ArrCol", GaArrange.AlignColumn); Arr("ArrDist", GaArrange.Distribute);
            Arr("ArrMember", GaArrange.ToMember); Arr("ArrHoriz", GaArrange.Horizontal); Arr("ArrVert", GaArrange.Vertical);
            Arr("ArrAlongPlus", GaArrange.AlongPlus); Arr("ArrAlongMinus", GaArrange.AlongMinus); Arr("ArrSidePlus", GaArrange.SidePlus); Arr("ArrSideMinus", GaArrange.SideMinus);
            Find<ListBox>("DrawingList").ItemsSource = gaDrawings; drawingView = CollectionViewSource.GetDefaultView(gaDrawings);
            drawingView.Filter = o => { var d = (GaDrawingInfo)o; var f = Find<TextBox>("DrawingFilter").Text.Trim(); return f.Length == 0 || d.Label.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0; };
            Find<TextBox>("DrawingFilter").TextChanged += (s, e) => drawingView.Refresh();
            Click("ListDrawings", async () => await Work(async (t, p) =>
            {
                var list = await worker.Run(() => engine.ListGaDrawings());
                var ticked = new HashSet<string>(gaDrawings.Where(d => d.Include).Select(d => d.Key));
                gaDrawings.Clear(); foreach (var d in list) { d.Include = ticked.Contains(d.Key); d.PropertyChanged += (s2, e2) => CountDrawings(); gaDrawings.Add(d); }
                CountDrawings(); Status(list.Count + " GA drawings in the model. Tick the ones to process.");
            }));
            Click("DrawingsAll", () => { foreach (var d in drawingView.Cast<GaDrawingInfo>()) d.Include = !d.Locked; CountDrawings(); return Task.CompletedTask; });
            Click("DrawingsNone", () => { foreach (var d in gaDrawings) d.Include = false; CountDrawings(); return Task.CompletedTask; });

            Click("ReadDrawing", async () => await Work(async (token, progress) =>
            {
                var classify = new GaClassifyOptions { BehindCoverage = Percent("Coverage") / 100.0 };
                bool selectedOnly = Find<ComboBox>("ViewScope").SelectedIndex == 1, assemblies = Find<ComboBox>("ReadScope").SelectedIndex == 0;
                var items = await worker.Run(() => engine.Read(selectedOnly, assemblies, classify, token, progress));
                Find<TextBlock>("DrawingLabel").Text = engine.DrawingLabel;
                Regroup();
                int visible = items.Count(i => i.State == GaState.Visible), behind = items.Count(i => i.State == GaState.Behind), cut = items.Count(i => i.State == GaState.Cut);
                Status((assemblies ? "Assemblies: " : "") + $"read {items.Count} {(assemblies ? "assembly" : "part")} instances in {items.Select(i => i.ViewId).Distinct().Count()} views: {visible} visible, {behind} behind, {cut} cut, {items.Count(i => i.Excluded)} excluded.");
                ShowWarnings(engine.Warnings);
            }));
            Click("IncludeAll", () => { foreach (var r in Displayed()) r.Include = !r.Excluded; return Task.CompletedTask; });
            Click("IncludeNone", () => { foreach (var r in rows) r.Include = false; return Task.CompletedTask; });
            Click("IncludeSelected", () =>
            {
                var selected = Selected(); if (selected.Count == 0) throw new InvalidOperationException("Select one or more rows first (Ctrl / Shift).");
                foreach (var r in rows) r.Include = selected.Contains(r) && !r.Excluded;
                Status(selected.Count + " row(s) ticked. Clean-up and marks now act on these only."); return Task.CompletedTask;
            });
            Click("IncludeFiltered", () =>
            {
                var f = Find<TextBox>("Filter").Text.Trim(); if (f.Length == 0) throw new InvalidOperationException("Type in the search box first (e.g. IPE, HEA, RAFTER).");
                int n = 0; foreach (var r in rows) { r.Include = !r.Excluded && Matches(r, f); if (r.Include) n++; }
                Status(n + " row(s) matching '" + f + "' ticked, all others unticked."); return Task.CompletedTask;
            });
            Click("IncludeVisible", () =>
            {
                int n = 0; foreach (var r in rows) if (r.Include && r.Visible == 0) { r.Include = false; n++; }
                Status(n + " row(s) with no visible instance unticked."); return Task.CompletedTask;
            });
            Click("SelectDrawing", async () =>
            {
                var keys = KeysOf(SelectedOrIncluded()); var by = By();
                await Work(async (t, p) => { int n = await worker.Run(() => engine.SelectInDrawing(keys, by, false)); Status(n + " drawing parts selected in Tekla."); });
            });
            Click("SelectModel", async () =>
            {
                var keys = KeysOf(SelectedOrIncluded()); var by = By();
                await Work(async (t, p) => { int n = await worker.Run(() => engine.SelectInModel(keys, by)); Status(n + " model parts selected in the Tekla model."); });
            });

            Click("AddExclusion", async () =>
            {
                var pattern = Find<TextBox>("ExclusionPattern").Text.Trim();
                if (pattern.Length == 0) throw new InvalidOperationException("Type a profile, name or assembly to exclude, e.g. D20 or *ANCHOR*.");
                var field = (ExclusionField)Find<ComboBox>("ExclusionField").SelectedIndex;
                await SaveRules(rules.Concat(new[] { new ExclusionRule { Field = field, Pattern = pattern } }));
                Find<TextBox>("ExclusionPattern").Text = "";
            });
            Click("RemoveExclusion", async () =>
            {
                var list = Find<ListBox>("ExclusionList");
                var remove = list.SelectedItems.Cast<ExclusionRule>().ToList();
                if (remove.Count == 0) throw new InvalidOperationException("Select a rule in the list first.");
                await SaveRules(rules.Where(r => !remove.Contains(r)));
            });
            Click("ExcludeRows", async () =>
            {
                var selected = Selected(); if (selected.Count == 0) throw new InvalidOperationException("Select the rows to exclude first (e.g. the D20 anchor bolts).");
                var field = FieldFor(By());
                if (field == null) throw new InvalidOperationException("Part position rows cannot become rules. Switch Group by to Profile, Name or Assembly position, or add a rule by hand.");
                if (MessageBox.Show(window, "Exclude " + selected.Count + " group(s)?\n\n" + string.Join("\n", selected.Take(12).Select(r => r.Key)) + (selected.Count > 12 ? "\n…" : "")
                    + "\n\nThey will be skipped by coloring, marks and hiding until you remove the rule.", "Exclude parts", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                await SaveRules(rules.Concat(selected.Select(r => new ExclusionRule { Field = field.Value, Pattern = r.Key })));
            });

            Click("ApplyVisibility", async () =>
            {
                RequireRead(); var keys = KeysOf(Included()); var by = By(); var o = VisibilityOptions();
                if (!o.HideBehind && !o.HideCut && !o.HideOutside && !o.HideExcluded && !o.CenterLinesOff && !o.ReferenceLinesOff)
                    throw new InvalidOperationException("Tick at least one clean-up option.");
                await Work(async (t, p) => { var r = await worker.Run(() => engine.ApplyVisibility(keys, by, o, t, p)); Regroup(); Report(r, "Views cleaned up"); });
            });
            Click("CreateMarks", async () =>
            {
                RequireRead(); var keys = KeysOf(Included()); var by = By(); var o = MarkOptions();
                await Work(async (t, p) => { var r = await worker.Run(() => engine.CreateMarks(keys, by, o, t, p)); Regroup(); Report(r, "Marks"); });
            });
            Click("RestyleMarks", async () =>
            {
                RequireRead(); var keys = KeysOf(Included()); var by = By(); var o = MarkOptions(); bool move = Checked("RestyleMove");
                if (!o.Style.Enabled && !move && o.Content == GaMarkContent.File) throw new InvalidOperationException("Tick 'Apply this style', choose a Mark text, or tick '+ re-place' first.");
                await Work(async (t, p) => { var r = await worker.Run(() => engine.RestyleMarks(keys, by, o, move, t, p)); Report(r, "Restyle marks"); });
            });
            Click("AddLevels", async () =>
            {
                RequireRead(); var keys = KeysOf(Included()); var by = By(); var o = LevelOptions();
                await Work(async (t, p) => { var r = await worker.Run(() => engine.AddLevels(keys, by, o, t, p)); Report(r, "Levels"); });
            });
            Click("AddTable", async () =>
            {
                RequireRead();
                var o = new GaTableOptions { Title = Find<TextBox>("TableTitle").Text.Trim(), TextHeight = Number("TableHeight", 1, 20), MainPartsOnly = Checked("TableMainOnly") };
                Status("Pick the top-left corner of the table in the drawing (Esc cancels)…");
                await Work(async (t, p) => { var r = await worker.Run(() => engine.AddTable(o, t)); Report(r, "Mark table"); });
            });
            Click("RunCheck", async () =>
            {
                RequireRead();
                var issues = await worker.Run(() => engine.Check());
                Find<ListBox>("IssueList").ItemsSource = issues;
                Find<TextBlock>("CheckSummary").Text = issues.Count == 0 ? "No problems found. Ready to issue." :
                    string.Join("  ·  ", issues.GroupBy(i => i.Kind).Select(g => g.Count() + " " + g.First().Text.ToLowerInvariant()));
                Status(issues.Count == 0 ? "Check: no problems found." : "Check: " + issues.Count + " item(s) to review.");
            });
            Click("SelectIssue", async () =>
            {
                var list = Find<ListBox>("IssueList"); var chosen = list.SelectedItems.Cast<GaIssue>().ToList();
                if (chosen.Count == 0 && list.ItemsSource is IEnumerable<GaIssue> all) chosen = all.ToList();
                if (chosen.Count == 0) throw new InvalidOperationException("Run Check drawing first.");
                var ids = chosen.SelectMany(i => i.DrawingIds).ToList();
                await Work(async (t, p) => { int n = await worker.Run(() => engine.SelectDrawingObjects(ids)); Status(n + " parts selected in the drawing."); });
            });
            Click("SavePreset", async () =>
            {
                var preset = CurrentPreset(); preset.Name = Find<TextBox>("PresetName").Text;
                await Work(async (t, p) => { await worker.Run(() => { engine.SavePreset(preset); return true; }); await RefreshPresets(preset.Name); Status("Preset '" + preset.Name + "' saved with the model."); });
            });
            Click("LoadPreset", async () =>
            {
                var name = Find<ComboBox>("PresetList").SelectedItem as string; if (string.IsNullOrEmpty(name)) throw new InvalidOperationException("Choose a preset first.");
                await Work(async (t, p) => { var preset = await worker.Run(() => engine.LoadPreset(name)); ApplyPreset(preset); Status("Preset '" + name + "' loaded."); });
            });
            Click("RunBatch", async () =>
            {
                var preset = CurrentPreset(); preset.RunCleanup = Checked("BatchCleanup"); preset.RunMarks = Checked("BatchMarks"); preset.RunLevels = Checked("BatchLevels"); preset.RunRestyle = Checked("BatchRestyle");
                if (!preset.RunCleanup && !preset.RunMarks && !preset.RunLevels && !preset.RunRestyle) throw new InvalidOperationException("Tick at least one of Clean-up, Marks, Level texts, Restyle.");
                var keys = new HashSet<string>(gaDrawings.Where(d => d.Include).Select(d => d.Key));
                string what = keys.Count > 0 ? keys.Count + " ticked GA drawing(s)" : "the drawings selected in Document Manager";
                if (MessageBox.Show(window, "Process, SAVE and close " + what + " in the background with the current settings?\n\nThe drawings are not shown on screen. Use Undo GA changes inside a drawing to revert it.",
                    "Run on drawings", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                await Work(async (t, p) => { var r = await worker.Run(() => engine.RunBatch(preset, keys, t, p)); rows.Clear(); Find<TextBlock>("DrawingLabel").Text = "Batch finished"; Report(r, "Batch"); });
            });
            Click("UndoGa", async () =>
            {
                if (MessageBox.Show(window, "Show the parts GA Tools hid, restore center/reference lines and delete the marks GA Tools created in the open drawing?",
                    "Undo GA changes", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                await Work(async (t, p) => { var r = await worker.Run(() => engine.Undo(t)); Regroup(); Report(r, "Undo"); });
            });
            Find<Button>("Cancel").Click += (s, e) => cancellation?.Cancel();
            window.Loaded += async (s, e) => await Work(async (t, p) =>
            {
                await worker.Run(() => engine.Connect()); connected = true;
                var loaded = await worker.Run(() => engine.GetExclusions());
                rules.Clear(); foreach (var r in loaded) rules.Add(r);
                // Frame and color choices come from the installed Tekla, so every option it has is offered.
                var frames = await worker.Run(() => GaEngine.FrameTypeNames()); var colors = await worker.Run(() => GaEngine.ColorNames());
                Fill("FrameType", frames, null); Fill("TextColor", colors, null); Fill("FrameColor", colors, null); Fill("RuleFrame", frames, null);
                await RefreshPresets(null);
                Status("Connected. Open the GA drawing in Tekla and press Read open drawing.");
            }, true);
            window.Closing += (s, e) => { if (busy) { e.Cancel = true; cancellation?.Cancel(); Status("Cancelling before closing…"); } };
        }


        private static readonly double[] AlongSteps = { 0.15, 1 / 3.0, 0.5, 2 / 3.0, 0.85 };
        private GaMarkRule RuleFromEditor()
        {
            var pattern = Find<TextBox>("RulePattern").Text.Trim();
            if (pattern.Length == 0) throw new InvalidOperationException("Type a pattern, e.g. B*  C*  IPE*  *RAFTER*.");
            int Sel(string n) => Find<ComboBox>(n).SelectedIndex;
            var r = new GaMarkRule { Field = (ExclusionField)Math.Max(0, Sel("RuleField")), Pattern = pattern, Skip = Checked("RuleSkip") };
            int text = Sel("RuleText"); if (text > 0) r.Content = text == 1 ? GaMarkContent.AssemblyAndProfile : text == 2 ? GaMarkContent.AssemblyOverProfile : text == 3 ? GaMarkContent.AssemblyOnly : GaMarkContent.File;
            var h = Find<TextBox>("RuleHeight").Text.Trim(); if (h.Length > 0) r.TextHeight = Number("RuleHeight", 0.5, 50);
            r.FrameType = Pick("RuleFrame");
            int dir = Sel("RuleDir"); if (dir > 0) r.Angle = (GaAngleMode)(dir - 1);
            if (dir == 4) r.FixedAngle = Number("RuleAngle", -360, 360);
            int al = Sel("RuleAlong"); if (al > 0) r.Along = AlongSteps[al - 1];
            int sd = Sel("RuleSide"); if (sd > 0) r.Side = sd == 1 ? 0 : sd == 2 ? 1 : -1;
            int ld = Sel("RuleLeader"); if (ld > 0) r.Leader = ld == 1;
            return r;
        }
        private void LoadRule(GaMarkRule r)
        {
            Find<ComboBox>("RuleField").SelectedIndex = (int)r.Field; Find<TextBox>("RulePattern").Text = r.Pattern ?? ""; Find<CheckBox>("RuleSkip").IsChecked = r.Skip;
            Find<ComboBox>("RuleText").SelectedIndex = !r.Content.HasValue ? 0 : r.Content == GaMarkContent.AssemblyAndProfile ? 1 : r.Content == GaMarkContent.AssemblyOverProfile ? 2 : r.Content == GaMarkContent.AssemblyOnly ? 3 : 4;
            Find<TextBox>("RuleHeight").Text = r.TextHeight.HasValue ? r.TextHeight.Value.ToString("0.##", CultureInfo.CurrentCulture) : "";
            Choose("RuleFrame", r.FrameType);
            Find<ComboBox>("RuleDir").SelectedIndex = r.Angle.HasValue ? (int)r.Angle.Value + 1 : 0;
            Find<TextBox>("RuleAngle").Text = r.FixedAngle.HasValue ? r.FixedAngle.Value.ToString("0.##", CultureInfo.CurrentCulture) : "";
            Find<ComboBox>("RuleAlong").SelectedIndex = r.Along.HasValue ? 1 + Array.FindIndex(AlongSteps, a => Math.Abs(a - r.Along.Value) < 0.01) : 0;
            Find<ComboBox>("RuleSide").SelectedIndex = !r.Side.HasValue ? 0 : r.Side == 0 ? 1 : r.Side > 0 ? 2 : 3;
            Find<ComboBox>("RuleLeader").SelectedIndex = !r.Leader.HasValue ? 0 : r.Leader.Value ? 1 : 2;
        }

        private void CountDrawings()
        {
            int n = gaDrawings.Count(d => d.Include);
            Find<TextBlock>("DrawingCount").Text = gaDrawings.Count == 0 ? "" : n + " of " + gaDrawings.Count + " drawings ticked" + (n == 0 ? " (Run then uses the Document Manager selection)" : "");
        }

        private const string Keep = "(keep)";
        private void Fill(string name, List<string> values, string preferred)
        {
            var list = new List<string> { Keep }; list.AddRange(values);
            var combo = Find<ComboBox>(name); combo.ItemsSource = list; combo.SelectedItem = preferred != null && list.Contains(preferred) ? preferred : Keep;
        }
        private string Pick(string name) { var v = Find<ComboBox>(name).SelectedItem as string; return v == null || v == Keep ? "" : v; }
        private void Choose(string name, string value)
        {
            var combo = Find<ComboBox>(name); var list = combo.ItemsSource as List<string>;
            combo.SelectedItem = list != null && !string.IsNullOrEmpty(value) && list.Contains(value) ? value : Keep;
        }
        private async Task RefreshPresets(string select)
        {
            var names = await worker.Run(() => engine.PresetNames());
            var combo = Find<ComboBox>("PresetList"); combo.ItemsSource = names;
            if (select != null && names.Contains(select)) combo.SelectedItem = select; else if (names.Count > 0) combo.SelectedIndex = 0;
        }
        private double Number(string name, double min, double max)
        {
            if (!double.TryParse(Find<TextBox>(name).Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) && !double.TryParse(Find<TextBox>(name).Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v < min || v > max)
                throw new InvalidOperationException("Enter a number from " + min + " to " + max + " (" + name + ").");
            return v;
        }
        private GaVisibilityOptions VisibilityOptions() => new GaVisibilityOptions
        {
            HideBehind = Checked("HideBehind"), HideCut = Checked("HideCut"), HideOutside = Checked("HideOutside"),
            HideExcluded = Checked("HideExcluded"), CenterLinesOff = Checked("CenterOff"), ReferenceLinesOff = Checked("ReferenceOff")
        };
        private GaMarkOptions MarkOptions() => new GaMarkOptions
        {
            AttributesFile = Find<TextBox>("MarkFile").Text.Trim(), Placement = Checked("LeaderLine") ? GaPlacement.Leader : GaPlacement.AlongAxis,
            Angle = (GaAngleMode)Math.Max(0, Find<ComboBox>("Direction").SelectedIndex), FixedAngle = Number("DirAngle", -360, 360), Rules = markRules.ToList(),
            Side = Find<ComboBox>("Side").SelectedIndex == 1 ? 1 : Find<ComboBox>("Side").SelectedIndex == 2 ? -1 : 0, LeaderOffset = Number("MarkOffset", 0, 100),
            Existing = Find<ComboBox>("ExistingPolicy").SelectedIndex == 1 ? GaExisting.Replace : GaExisting.Skip,
            Content = (GaMarkContent)Math.Max(0, Find<ComboBox>("MarkContent").SelectedIndex),
            Along = new[] { 0.15, 1 / 3.0, 0.5, 2 / 3.0, 0.85 }[Math.Max(0, Math.Min(4, Find<ComboBox>("AlongPos").SelectedIndex))], Stagger = Checked("StaggerMarks"),
            MainPartsOnly = Checked("MainOnly"), SkipPlates = Checked("SkipPlates"), DeleteMarksOfHiddenParts = Checked("DeleteHiddenMarks"), AvoidOverlaps = Checked("AvoidOverlaps"),
            Style = new GaMarkStyle
            {
                Enabled = Checked("StyleEnabled"), TextHeight = Number("TextHeight", 0, 50), Font = Find<TextBox>("FontName").Text.Trim(), Bold = Checked("BoldText"),
                TextColor = Pick("TextColor"), FrameType = Pick("FrameType"), FrameColor = Pick("FrameColor")
            }
        };
        private GaLevelOptions LevelOptions() => new GaLevelOptions
        {
            Prefix = Find<TextBox>("LevelPrefix").Text, TextHeight = Number("LevelHeight", 1, 20), Offset = Number("LevelOffset", 0, 100),
            MinLength = Number("LevelMinLength", 0, 1000), MainPartsOnly = Checked("LevelMainOnly"), OncePerLevel = Checked("LevelOnce")
        };
        private GaPreset CurrentPreset() => new GaPreset
        {
            SelectedViewsOnly = Find<ComboBox>("ViewScope").SelectedIndex == 1, AssembliesOnly = Find<ComboBox>("ReadScope").SelectedIndex == 0, BehindCoveragePercent = Number("Coverage", 10, 100),
            Visibility = VisibilityOptions(), Marks = MarkOptions(), Levels = LevelOptions(),
            RunCleanup = Checked("BatchCleanup"), RunMarks = Checked("BatchMarks"), RunLevels = Checked("BatchLevels"), RunRestyle = Checked("BatchRestyle")
        };
        private void ApplyPreset(GaPreset p)
        {
            void Tick(string n, bool v) => Find<CheckBox>(n).IsChecked = v;
            void Text(string n, double v) => Find<TextBox>(n).Text = v.ToString("0.##", CultureInfo.CurrentCulture);
            Find<ComboBox>("ViewScope").SelectedIndex = p.SelectedViewsOnly ? 1 : 0; Find<ComboBox>("ReadScope").SelectedIndex = p.AssembliesOnly ? 0 : 1; Text("Coverage", p.BehindCoveragePercent);
            var v = p.Visibility ?? new GaVisibilityOptions();
            Tick("HideBehind", v.HideBehind); Tick("HideCut", v.HideCut); Tick("HideOutside", v.HideOutside); Tick("HideExcluded", v.HideExcluded); Tick("CenterOff", v.CenterLinesOff); Tick("ReferenceOff", v.ReferenceLinesOff);
            var m = p.Marks ?? new GaMarkOptions(); var st = m.Style ?? new GaMarkStyle();
            Find<TextBox>("MarkFile").Text = m.AttributesFile ?? "standard"; Find<ComboBox>("MarkContent").SelectedIndex = (int)m.Content; Tick("LeaderLine", m.Placement == GaPlacement.Leader); Find<ComboBox>("Direction").SelectedIndex = m.Placement == GaPlacement.Horizontal ? 1 : (int)m.Angle; Text("DirAngle", m.FixedAngle);
            markRules.Clear(); foreach (var r in m.Rules ?? new List<GaMarkRule>()) markRules.Add(r);
            Find<ComboBox>("Side").SelectedIndex = m.Side > 0 ? 1 : m.Side < 0 ? 2 : 0; Text("MarkOffset", m.LeaderOffset);
            Find<ComboBox>("ExistingPolicy").SelectedIndex = m.Existing == GaExisting.Replace ? 1 : 0;
            Tick("MainOnly", m.MainPartsOnly); Tick("StaggerMarks", m.Stagger); Find<ComboBox>("AlongPos").SelectedIndex = m.Along < 0.25 ? 0 : m.Along < 0.42 ? 1 : m.Along < 0.58 ? 2 : m.Along < 0.75 ? 3 : 4; Tick("SkipPlates", m.SkipPlates); Tick("DeleteHiddenMarks", m.DeleteMarksOfHiddenParts); Tick("AvoidOverlaps", m.AvoidOverlaps);
            Tick("StyleEnabled", st.Enabled); Text("TextHeight", st.TextHeight); Find<TextBox>("FontName").Text = st.Font ?? ""; Tick("BoldText", st.Bold);
            Choose("TextColor", st.TextColor); Choose("FrameType", st.FrameType); Choose("FrameColor", st.FrameColor);
            var l = p.Levels ?? new GaLevelOptions();
            Find<TextBox>("LevelPrefix").Text = l.Prefix ?? ""; Text("LevelHeight", l.TextHeight); Text("LevelOffset", l.Offset); Text("LevelMinLength", l.MinLength);
            Tick("LevelMainOnly", l.MainPartsOnly); Tick("LevelOnce", l.OncePerLevel);
            Tick("BatchCleanup", p.RunCleanup); Tick("BatchMarks", p.RunMarks); Tick("BatchLevels", p.RunLevels); Tick("BatchRestyle", p.RunRestyle);
            Find<TextBox>("PresetName").Text = p.Name ?? "";
        }

        private async Task SaveRules(IEnumerable<ExclusionRule> next)
        {
            var list = Exclusions.Normalize(next);
            await Work(async (t, p) => { await worker.Run(() => { engine.SaveExclusions(list); return true; }); });
            rules.Clear(); foreach (var r in list) rules.Add(r);
            foreach (var item in engine.Items) item.Excluded = Exclusions.IsExcluded(list, item.Facts);
            Regroup();
            Status(list.Count + " exclusion rule(s) saved with the model. Excluded parts are skipped by coloring, marks and hiding.");
        }

        private void Regroup()
        {
            var by = By(); var ticked = new HashSet<string>(rows.Where(r => !r.Include).Select(r => r.Key), StringComparer.OrdinalIgnoreCase);
            var built = GaGroup.Build(engine.Items, by);
            rows.Clear();
            foreach (var g in built) { if (ticked.Contains(g.Key)) g.Include = false; rows.Add(g); }
            int items = engine.Items.Count;
            Find<TextBlock>("Summary").Text = items == 0 ? "Read a drawing to start" : $"{rows.Count} groups · {rows.Count(r => r.Include)} ticked · {items} instances";
        }

        /// <summary>Search over assembly / group key, profile and name; commas = any of several words.</summary>
        private static bool Matches(GaGroup g, string filter)
        {
            var words = (filter ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim()).Where(w => w.Length > 0).ToList();
            if (words.Count == 0) return true;
            string hay = (g.Key ?? "") + " | " + (g.Profiles ?? "") + " | " + (g.Names ?? "");
            return words.Any(w => hay.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
        }
        private GaGroupBy By() => (GaGroupBy)Math.Max(0, Find<ComboBox>("GroupBy").SelectedIndex);
        private static ExclusionField? FieldFor(GaGroupBy by)
        {
            switch (by)
            {
                case GaGroupBy.Profile: return ExclusionField.Profile;
                case GaGroupBy.Name: return ExclusionField.Name;
                case GaGroupBy.Assembly: return ExclusionField.Assembly;
                case GaGroupBy.Class: return ExclusionField.Class;
                case GaGroupBy.Material: return ExclusionField.Material;
                default: return null;
            }
        }
        private List<GaGroup> Displayed() => view.Cast<GaGroup>().ToList();
        private List<GaGroup> Selected() => grid.SelectedItems.Cast<GaGroup>().ToList();
        private List<GaGroup> Included() { var list = rows.Where(r => r.Include && !r.Excluded).ToList(); if (list.Count == 0) throw new InvalidOperationException("No rows are ticked in the Include column."); return list; }
        private List<GaGroup> SelectedOrIncluded() { RequireRead(); var s = Selected(); return s.Count > 0 ? s : Included(); }
        private static ISet<string> KeysOf(IEnumerable<GaGroup> groups) => new HashSet<string>(groups.Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
        private void RequireRead() { if (engine.Items.Count == 0) throw new InvalidOperationException("Press Read open drawing first."); }
        private bool Checked(string name) => Find<CheckBox>(name).IsChecked == true;
        private double Percent(string name)
        {
            if (!double.TryParse(Find<TextBox>(name).Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var v) || v < 10 || v > 100)
                throw new InvalidOperationException("Behind coverage must be a percentage from 10 to 100.");
            return v;
        }
        private void Report(RunResult r, string title)
        {
            Status(title + ": " + (r.Messages.FirstOrDefault() ?? r.ToString()));
            if (r.Failed > 0 || r.Messages.Count > 1)
                MessageBox.Show(window, string.Join("\n", r.Messages), title, MessageBoxButton.OK, r.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        private void ShowWarnings(List<string> warnings)
        {
            if (warnings.Count == 0) return;
            MessageBox.Show(window, string.Join("\n\n", warnings.Distinct()), "GA Tools — notes", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        private void Status(string text) => Find<TextBlock>("Status").Text = text;
        private void Click(string name, Func<Task> action) => Find<Button>(name).Click += async (s, e) =>
        {
            try { await action(); }
            catch (Exception ex) { Program.Log(ex); MessageBox.Show(window, ex.Message, "GA Tools", MessageBoxButton.OK, MessageBoxImage.Error); }
        };
        private async Task Work(Func<CancellationToken, IProgress<string>, Task> action, bool connecting = false)
        {
            if (busy) return;
            if (!connecting && !connected) throw new InvalidOperationException("No Tekla connection. Open Tekla 2026 and reopen GA Tools.");
            busy = true; cancellation = new CancellationTokenSource();
            Find<Grid>("Editor").IsEnabled = false; Find<ProgressBar>("Progress").Visibility = Visibility.Visible; Find<Button>("Cancel").Visibility = Visibility.Visible;
            try { await action(cancellation.Token, new Progress<string>(Status)); }
            catch (OperationCanceledException) { Status("Cancelled. Changes already committed to the drawing stay; use Undo GA changes if needed."); }
            catch (Exception ex) { Program.Log(ex); Status("Operation failed: " + ex.Message); MessageBox.Show(window, ex.Message, "GA Tools", MessageBoxButton.OK, MessageBoxImage.Error); }
            finally
            {
                busy = false; cancellation.Dispose(); cancellation = null;
                Find<Grid>("Editor").IsEnabled = true; Find<ProgressBar>("Progress").Visibility = Visibility.Collapsed; Find<Button>("Cancel").Visibility = Visibility.Collapsed;
            }
        }
        public void Dispose() => worker.Dispose();
    }
}
