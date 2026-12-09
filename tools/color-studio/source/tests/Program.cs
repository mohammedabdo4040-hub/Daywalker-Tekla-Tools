using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenDcs.Core;
using Newtonsoft.Json.Linq;

internal static class Program
{
    private static int passed, failed;
    private static void Main()
    {
        string folder=Path.Combine(Path.GetTempPath(),"OpenDcsChecks-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try
        {
            Test("Default opacity is 50 for each new group",()=>Equal(50.0,new ColorGroup().Opacity));
            Test("Opacity can be increased to 100",()=>{var g=new ColorGroup{Opacity=100};Equal(100.0,g.Opacity);});
            Test("100 percent preserves the requested face RGB",()=>Equal("#285CAA",Palette.FaceTint("#285CAA",100)));
            Test("50 percent produces the vivid OKLab tint (0.6)",()=>Equal("#73A9F1",Palette.FaceTint("#005CBB",50)));
            Test("0 percent tint endpoint is white",()=>Equal("#FFFFFF",Palette.FaceTint("#A01237",0)));
            Test("Invalid tint percentage is rejected",()=>Throws(()=>Palette.FaceTint("#000000",double.NaN)));
            var parts=new[]{new PartData{Id="p1",Profile="IPE200",Material="S275",Class="3",Phase="1",Assembly="A1",Uda="Zone A",Weight=12},
                new PartData{Id="p1",Profile="IPE200",Material="S275",Class="3",Phase="1",Assembly="A1",Uda="Zone A",Weight=12},
                new PartData{Id="p2",Profile="ipe200",Material="S355",Class="4",Phase="2",Assembly="A2",Uda="Zone B",Weight=15}};
            Test("The same model part in multiple views is counted once",()=>Equal(2,Grouping.Build(parts,GroupMode.Profile).Single().Count));
            Test("Repeated views do not inflate total weight",()=>Equal(27.0,Grouping.Build(parts,GroupMode.Profile).Single().Weight));
            Test("Mixed class groups are explicitly marked",()=>Equal(null,Grouping.Build(parts,GroupMode.Profile).Single().ModelClass));
            foreach(var mode in new[]{GroupMode.Phase,GroupMode.Material,GroupMode.Class,GroupMode.Assembly,GroupMode.UDA})
                Test(mode+" uses its own grouping source",()=>Equal(2,Grouping.Build(parts,mode).Count));
            Test("Unset UDA becomes one visible group",()=>Equal("(not set)",new PartData().Key(GroupMode.UDA)));
            Test("UDA mode rejects an empty name",()=>Throws(()=>new Options{Mode=GroupMode.UDA}.Validate()));
            Test("Unknown scope is rejected",()=>Throws(()=>new Options{Scope=(ApplyScope)900}.Validate()));
            var group=new ColorGroup{Key="IPE200",Opacity=100,FaceEnabled=true,Line=new ColorSpec{Hex="#112233"},Face=new ColorSpec{Hex="#445566"},SkipLegend=true};
            Test("Independent snapshot does not change when UI row changes",()=>{var copy=group.Copy();group.Line.Hex="#FFFFFF";Equal("#112233",copy.Line.Hex);});
            string presetPath=Path.Combine(folder,"test.dcs");
            JsonFiles.Write(presetPath,new Preset{Groups=new List<ColorGroup>{group}});
            Test("Preset round-trip retains 100% and face settings",()=>{var g=Preset.Load(presetPath).Groups.Single();Equal(100.0,g.Opacity);Equal(true,g.FaceEnabled);Equal(true,g.SkipLegend);Equal("#445566",g.Face.Hex);});
            Test("Preset round-trip retains the default 50%",()=>{JsonFiles.Write(presetPath,new Preset{Groups=new List<ColorGroup>{new ColorGroup{Key="HEA180"}}});Equal(50.0,Preset.Load(presetPath).Groups.Single().Opacity);});
            Test("An unidentified .dcs schema is not silently accepted",()=>{File.WriteAllText(presetPath,"{\"Groups\":[]}");Throws(()=>Preset.Load(presetPath));});
            Test("Duplicate preset group keys are rejected",()=>{JsonFiles.Write(presetPath,new Preset{Groups=new List<ColorGroup>{new ColorGroup{Key="PL10"},new ColorGroup{Key="pl10"}}});Throws(()=>Preset.Load(presetPath));});
            Test("Out-of-range preset opacity is rejected before row mutation",()=>{JsonFiles.Write(presetPath,new Preset{Groups=new List<ColorGroup>{new ColorGroup{Key="PL10"}}});var j=JObject.Parse(File.ReadAllText(presetPath));j["Groups"][0]["Opacity"]=140;File.WriteAllText(presetPath,j.ToString());Throws(()=>Preset.Load(presetPath));});
            Test("Truncated preset is rejected",()=>{File.WriteAllText(presetPath,"{\"Format\":");Throws(()=>Preset.Load(presetPath));});
            Test("Atomic write replaces the intended file and leaves no temp files",()=>{JsonFiles.Write(presetPath,new{Value=1});JsonFiles.Write(presetPath,new{Value=2});Equal(2,(int)JObject.Parse(File.ReadAllText(presetPath))["Value"]);Equal(0,Directory.GetFiles(folder,"*.tmp").Length);});
            Test("Report escapes model and UDA names",()=>{string p=Path.Combine(folder,"report.html");Report.WriteHtml(p,"<script>alert(1)</script>",new Options(),new[]{new ColorGroup{Key="<b>unsafe</b>",Count=1,Weight=4.5}},null);string h=File.ReadAllText(p);Equal(false,h.Contains("<script>"));Equal(true,h.Contains("&lt;script&gt;"));Equal(true,h.Contains("4.50"));});
            Test("Legend keeps every row and aligns a three-item screenshot case",()=>{
                var p=LegendLayout.Build(420,297,new LegendMeasure(30,4),new[]{new LegendMeasure(40,3),new LegendMeasure(24,3),new LegendMeasure(24,3)},3.6,2.25);
                Equal(3,p.Cells.Count);Equal(1,p.Columns.Count);Equal(true,p.Cells[0].Top < p.Columns[0].Top-4);
                Equal(true,p.Cells[1].Top < p.Cells[0].Top-p.Cells[0].Height);
            });
            Test("Wrapped legend labels increase row spacing",()=>{
                var p=LegendLayout.Build(210,297,new LegendMeasure(30,4),new[]{new LegendMeasure(80,12),new LegendMeasure(24,3)},3.6,2.25);
                Equal(12.0,p.Cells[0].Height);Equal(true,p.Cells[1].Top <= p.Cells[0].Top-14.25);
            });
            Test("Long legends flow into measured-width columns inside paper",()=>{
                var p=LegendLayout.Build(420,297,new LegendMeasure(30,4),Enumerable.Range(0,90).Select(i=>new LegendMeasure(35+i%3*10,3)).ToArray(),3.6,2.25);
                Equal(90,p.Cells.Count);Equal(true,p.Columns.Count>1);
                Equal(90,p.Cells.Select(c=>c.Row).Distinct().Count());
                foreach(var c in p.Columns){Equal(true,c.X+c.Width<=410);Equal(true,c.Top-c.Height>=10);}
                for(int i=1;i<p.Columns.Count;i++)Equal(true,p.Columns[i].X>p.Columns[i-1].X+p.Columns[i-1].Width);
            });
            Test("Moving an existing legend preserves its valid anchor",()=>{
                var p=LegendLayout.Build(420,297,new LegendMeasure(30,4),new[]{new LegendMeasure(40,3)},3.6,2.25,120,190);
                Equal(120.0,p.Columns[0].X);Equal(190.0,p.Columns[0].Top);
            });
            Test("A moved legend outside paper relocates inside margins",()=>{
                var p=LegendLayout.Build(210,297,new LegendMeasure(30,4),new[]{new LegendMeasure(40,3)},3.6,2.25,205,20);
                Equal(10.0,p.Columns[0].X);Equal(287.0,p.Columns[0].Top);
            });
            Test("Impossible legend sizes fail rather than crop labels",()=>Throws(()=>LegendLayout.Build(60,40,new LegendMeasure(30,4),new[]{new LegendMeasure(80,30)},4,2)));
            Test("Invalid native text measurements are rejected",()=>Throws(()=>LegendLayout.Build(420,297,new LegendMeasure(30,4),new[]{new LegendMeasure(double.NaN,3)},4,2)));
            Test("Black outlines retain the face color in legend",()=>Equal("#80AEDD",LegendStyle.DisplayColor(new ColorGroup{Line=new ColorSpec{Hex="#000000",Native="Black"},Face=new ColorSpec{Hex="#005CBB"},FaceEnabled=true,Opacity=50}).Hex));
            Test("100% native face color remains native in legend",()=>Equal("Red",LegendStyle.DisplayColor(new ColorGroup{Face=new ColorSpec{Hex="#FF0000",Native="Red"},FaceEnabled=true,Opacity=100}).Native));
            Test("Zero-opacity faces with disabled line types do not create misleading legend rows",()=>Equal(false,LegendStyle.HasColor(new ColorGroup{FaceEnabled=true,Opacity=0},new Options{Visible=false,Hidden=false,Section=false})));
            Test("Skipped legend rows remain excluded",()=>Equal(false,LegendStyle.HasColor(new ColorGroup{SkipLegend=true},new Options())));
            Test("A crowded default palette separates near-duplicate reds",()=>{
                var r=Enumerable.Range(0,12).Select(i=>new ColorGroup{Key="M"+i.ToString("D2"),Number=i+1}).ToList();
                Palette.SeparateDefaults(r,GroupMode.Material);
                Equal(12,r.Select(g=>g.Line.Hex).Distinct().Count());
                Equal(true,Palette.Distance(r[0].Line.Hex,r[10].Line.Hex)>22);
            });
            Test("Palette defaults are reproducible for the same groups",()=>{
                var a=Grouping.Build(parts,GroupMode.Material);var b=Grouping.Build(parts.Reverse(),GroupMode.Material);
                Equal(string.Join(",",a.Select(g=>g.Line.Hex)),string.Join(",",b.Select(g=>g.Line.Hex)));
            });
            Test("Independent line and face colors are retained in copies",()=>{
                var a=new ColorGroup{Line=new ColorSpec{Hex="#113377"},Face=new ColorSpec{Hex="#EE9900"}};var b=a.Copy();
                b.Line.Hex="#000000";Equal("#113377",a.Line.Hex);Equal("#EE9900",b.Face.Hex);
            });
            Test("Swatch text chooses readable contrast for blue and yellow",()=>{
                Equal("#FFFFFF",Palette.ContrastText("#2864DC"));Equal("#000000",Palette.ContrastText("#FFD600"));
            });
            Test("200 automatic groups do not recycle identical colors",()=>{
                var r=Enumerable.Range(0,200).Select(i=>new ColorGroup{Key="M"+i.ToString("D3"),Number=i+1}).ToList();
                var watch=System.Diagnostics.Stopwatch.StartNew();Palette.SeparateDefaults(r,GroupMode.Material);
                Equal(200,r.Select(g=>g.Line.Hex).Distinct().Count());
                Console.WriteLine("Palette 200 groups: "+watch.ElapsedMilliseconds+" ms (logic only).");
            });
            Test("Report includes independent face fill, opacity, and skip state",()=>{
                var g=new ColorGroup{Key="A",FaceEnabled=true,Face=new ColorSpec{Hex="#005CBB"},Opacity=50,Skip=true};
                string p=Path.Combine(folder,"colors.html");Report.WriteHtml(p,"Model",new Options(),new[]{g},null);string h=File.ReadAllText(p);
                Equal(true,h.Contains("#80AEDD"));Equal(true,h.Contains("50%"));Equal(true,h.Contains("Skipped"));Equal(true,h.Contains("<svg"));
            });
            var pdfProfiles = new[] { "CHS114.3*3.6", "CHS114.3*4", "CHS139.7*5", "CHS168.3*5", "CHS323.9*6.5", "CHS60.3*3", "CHS88.9*3.2", "HEA240", "HEA280", "HEA300" };
            var pdfParts = pdfProfiles.Select((p,i) => new PartData { Id = "pdf" + i, Profile = p }).ToArray();
            Test("PDF profiles sort by family, diameter, then thickness", () => {
                Equal("CHS60.3*3|CHS88.9*3.2|CHS114.3*3.6|CHS114.3*4|CHS139.7*5|CHS168.3*5|CHS323.9*6.5|HEA240|HEA280|HEA300",
                    string.Join("|", Grouping.Build(pdfParts, GroupMode.Profile).Select(r => r.Key)));
            });
            Test("Decimal thicknesses sort numerically without changing names", () => {
                var names = new[] { "CHS60.3*10", "CHS60.3*3.25", "CHS60.3*3.6", "CHS60.3*3" };
                Equal("CHS60.3*3|CHS60.3*3.25|CHS60.3*3.6|CHS60.3*10", string.Join("|", names.OrderBy(x => x, GroupOrder.Comparer(GroupMode.Profile))));
            });
            Test("Profile ordering does not depend on Windows decimal locale", () => {
                var previous = System.Globalization.CultureInfo.CurrentCulture;
                try { System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                    Equal(true, GroupOrder.Comparer(GroupMode.Profile).Compare("CHS60,3*3,6", "CHS60,3*10") < 0);
                    Equal(true, GroupOrder.Comparer(GroupMode.Profile).Compare("RHS80*100*5", "RHS100*80*5") < 0);
                } finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
            });
            Test("Non-profile group ordering remains unchanged", () => {
                Equal(true, GroupOrder.Comparer(GroupMode.Assembly).Compare("A10", "A2") < 0);
                Equal(true, GroupOrder.Comparer(GroupMode.Profile).Compare("HEA100", "HEA80") > 0);
            });
            Test("Profile counts and weights survive numeric ordering", () => {
                var result = Grouping.Build(new[] { new PartData { Id="one", Profile="CHS60.3*3", Weight=2 }, new PartData { Id="one", Profile="CHS60.3*3", Weight=2 }, new PartData { Id="two", Profile="CHS114.3*4", Weight=7 } }, GroupMode.Profile);
                Equal(2, result.Sum(r=>r.Count)); Equal(9.0,result.Sum(r=>r.Weight)); Equal("1,2",string.Join(",",result.Select(r=>r.Number)));
            });
            Test("Print palette gives the PDF groups distinct colors with white contrast >= 4.5", () => {
                var result = Grouping.Build(pdfParts, GroupMode.Profile); PrintPalette.Assign(result,result,false);
                Equal(10,result.Select(r=>r.Line.Hex).Distinct().Count());
                foreach(var row in result) Equal(true,Palette.WhiteContrast(row.Line.Hex)>=4.5);
                foreach(var a in result) foreach(var b in result) if(a!=b) Equal(true,Palette.Distance(a.Line.Hex,b.Line.Hex)>22);
            });
            Test("Print assignment leaves unselected rows and the opposite channel intact", () => {
                var a = new ColorGroup { Key="A",Face=new ColorSpec { Hex="#ABCDEF" },LineEnabled=false,FaceEnabled=true,Opacity=37,Skip=true,SkipLegend=true };
                var b = new ColorGroup { Key="B",Line=new ColorSpec { Hex="#C62828",Native="Red" } };
                PrintPalette.Assign(new[]{a},new[]{a,b},false);
                Equal("#C62828",b.Line.Hex); Equal("Red",b.Line.Native); Equal("#ABCDEF",a.Face.Hex);
                Equal(false,a.LineEnabled); Equal(true,a.FaceEnabled); Equal(37.0,a.Opacity); Equal(true,a.Skip); Equal(true,a.SkipLegend);
                Equal(false,a.Line.Hex==b.Line.Hex); Equal(null,a.Line.Native);
            });
            Test("Face print colors retain black outlines and opacity", () => {
                var a = new ColorGroup { Key="A",Line=new ColorSpec { Hex="#000000",Native="Black" },Opacity=50 };
                PrintPalette.Assign(new[]{a},new[]{a},true);
                Equal("Black",a.Line.Native); Equal("#000000",a.Line.Hex); Equal(50.0,a.Opacity); Equal(false,a.FaceEnabled);
                Equal(true,Palette.WhiteContrast(a.Face.Hex)>=4.5);
            });
            Test("Print palette is reproducible across row order and repeated assignment", () => {
                var a=Grouping.Build(pdfParts,GroupMode.Profile); var b=a.Select(r=>r.Copy()).Reverse().ToList();
                PrintPalette.Assign(a,a,false); PrintPalette.Assign(b,b,false);
                string before=string.Join(",",a.OrderBy(r=>r.Key).Select(r=>r.Line.Hex));
                Equal(before,string.Join(",",b.OrderBy(r=>r.Key).Select(r=>r.Line.Hex)));
                PrintPalette.Assign(a,a,false);Equal(before,string.Join(",",a.OrderBy(r=>r.Key).Select(r=>r.Line.Hex)));
            });
            Test("200 print groups have unique sufficiently dark colors", () => {
                var result=Enumerable.Range(0,200).Select(i=>new ColorGroup{Key="G"+i}).ToList();
                PrintPalette.Assign(result,result,false);Equal(200,result.Select(r=>r.Line.Hex).Distinct().Count());
                foreach(var row in result) Equal(true,Palette.WhiteContrast(row.Line.Hex)>=4.5);
            });
            Test("Print palette rejects excessive selections without partial mutation", () => {
                var result=Enumerable.Range(0,4000).Select(i=>new ColorGroup{Key="G"+i,Line=new ColorSpec{Hex="#123456"}}).ToList();
                Throws(()=>PrintPalette.Assign(result,result,false));Equal(true,result.All(r=>r.Line.Hex=="#123456"));
            });
            Test("Print colors round-trip through existing preset format", () => {
                var result=Grouping.Build(pdfParts,GroupMode.Profile);PrintPalette.Assign(result,result,false);
                JsonFiles.Write(presetPath,new Preset{Groups=result});
                Equal(string.Join(",",result.Select(r=>r.Line.Hex)),string.Join(",",Preset.Load(presetPath).Groups.Select(r=>r.Line.Hex)));
            });
            Test("Report uses numeric profile order even with an old preset order", () => {
                string p=Path.Combine(folder,"ordered.html");
                Report.WriteHtml(p,"PDF model",new Options{Mode=GroupMode.Profile},pdfProfiles.Select(k=>new ColorGroup{Key=k}),null);
                string h=File.ReadAllText(p);Equal(true,h.IndexOf("CHS60.3*3")<h.IndexOf("CHS114.3*3.6"));
            });
            Test("Project colors persist across save/restart with counts from the new scan",()=>{
                var pc=new ProjectColors();pc.Remember("Profile:",new[]{new ColorGroup{Key="IPE200",Line=new ColorSpec{Hex="#123456"},FaceEnabled=true,Opacity=75}});
                var path=Path.Combine(folder,"project.json");JsonFiles.Write(path,pc);pc=JsonFiles.Read<ProjectColors>(path);
                var next=new List<ColorGroup>{new ColorGroup{Key="ipe200",Count=19,Weight=123}};pc.Restore("Profile:",next);
                Equal("#123456",next[0].Line.Hex);Equal(75.0,next[0].Opacity);Equal(19,next[0].Count);Equal(123.0,next[0].Weight);
            });
            Test("An absent project group survives partial rescans",()=>{
                var pc=new ProjectColors();pc.Remember("Profile:",new[]{new ColorGroup{Key="A",Opacity=65},new ColorGroup{Key="B",Opacity=80}});
                pc.Remember("Profile:",new[]{new ColorGroup{Key="A",Opacity=35}});var next=new List<ColorGroup>{new ColorGroup{Key="B"}};pc.Restore("Profile:",next);Equal(80.0,next[0].Opacity);
            });
            Test("Project styles are isolated by grouping and exact UDA name",()=>{
                var pc=new ProjectColors();pc.Remember("UDA:ZONE",new[]{new ColorGroup{Key="1",Opacity=80}});
                var next=new List<ColorGroup>{new ColorGroup{Key="1"}};pc.Restore("UDA:STAGE",next);Equal(50.0,next[0].Opacity);pc.Restore("Phase:",next);Equal(50.0,next[0].Opacity);
            });
            Test("New project group gets a distinct color without recoloring the saved group",()=>{
                var pc=new ProjectColors();pc.Remember("Class:",new[]{new ColorGroup{Key="old",Line=new ColorSpec{Hex="#123456"}}});
                var next=new List<ColorGroup>{new ColorGroup{Key="old"},new ColorGroup{Key="new",Line=new ColorSpec{Hex="#123456"}}};pc.Restore("Class:",next);
                Equal("#123456",next[0].Line.Hex);Equal(true,Palette.Distance(next[0].Line.Hex,next[1].Line.Hex)>22);
            });
            Test("Duplicate persisted project keys are rejected",()=>{var pc=new ProjectColors();pc.Schemes["Profile:"]=new List<ColorGroup>{new ColorGroup{Key="A"},new ColorGroup{Key="a"}};Throws(()=>pc.Validate());});
            Test("Explicit legend location never silently falls back",()=>{
                Throws(()=>LegendLayout.Build(210,297,new LegendMeasure(25,4),new[]{new LegendMeasure(30,3)},4,2,195,250,true));
                var valid=LegendLayout.Build(210,297,new LegendMeasure(25,4),new[]{new LegendMeasure(30,3)},4,2,25,220,true);Equal(25.0,valid.Columns[0].X);Equal(220.0,valid.Columns[0].Top);
            });
            Test("Workflow templates preserve scope, drawing type and view limits",()=>{
                var initial=new Options{Scope=ApplyScope.SelectedDrawings,DrawingType=DrawingKind.GA,Views=ViewScope.ThreeDOnly,ScanFrom=ScanSource.OpenDrawing};
                for(int i=0;i<3;i++){var template=WorkflowTemplates.Create(i,initial);Equal(initial.Scope,template.Scope);Equal(initial.DrawingType,template.DrawingType);Equal(initial.Views,template.Views);Equal(initial.ScanFrom,template.ScanFrom);Equal(true,template.AddLegend);}
            });
            Test("Workflow templates select fabrication, erection and material grouping",()=>{
                Equal(GroupMode.Profile,WorkflowTemplates.Create(0,new Options()).Mode);Equal(GroupMode.Phase,WorkflowTemplates.Create(1,new Options()).Mode);Equal(GroupMode.Material,WorkflowTemplates.Create(2,new Options()).Mode);Throws(()=>WorkflowTemplates.Create(3,new Options()));
            });
            Test("Template face settings keep requested 50 percent default",()=>{var list=new List<ColorGroup>{new ColorGroup{Key="A"}};WorkflowTemplates.Style(list,1);Equal(50.0,list[0].Opacity);Equal(true,list[0].FaceEnabled);WorkflowTemplates.Style(list,0);Equal(false,list[0].FaceEnabled);});
            Test("Pattern density is bounded and increases with requested percentage",()=>{Equal(1.0,FillSettings.HatchScale(50));Equal(true,FillSettings.HatchScale(25)>FillSettings.HatchScale(75));Equal(10.0,FillSettings.HatchScale(.01));Throws(()=>FillSettings.HatchScale(0));Throws(()=>FillSettings.HatchScale(100));Throws(()=>FillSettings.HatchScale(double.NaN));});
            Test("Open hatch legend uses untinted hatch line RGB",()=>{var g=new ColorGroup{FaceEnabled=true,Face=new ColorSpec{Hex="#005CBB"},Opacity=50};Equal("#005CBB",LegendStyle.DisplayColor(g,FillMode.OpenHatch).Hex);Equal("#80AEDD",LegendStyle.DisplayColor(g,FillMode.WhiteTint).Hex);});
            Test("Fill mode and changed-only setting round-trip through presets",()=>{JsonFiles.Write(presetPath,new Preset{Options=new Options{FillMode=FillMode.OpenHatch,ChangesOnly=false}});var preset=Preset.Load(presetPath);Equal(FillMode.OpenHatch,preset.Options.FillMode);Equal(false,preset.Options.ChangesOnly);});
            Test("Invalid fill mode is rejected",()=>Throws(()=>new Options{FillMode=(FillMode)50}.Validate()));
            Test("Pattern report discloses density and HTML-escapes operation errors",()=>{var run=new RunResult();run.Messages.Add("<script>bad</script>");var p=Path.Combine(folder,"pattern.html");Report.WriteHtml(p,"Model",new Options{FillMode=FillMode.OpenHatch},new[]{new ColorGroup{Key="A",FaceEnabled=true}},run);var html=File.ReadAllText(p);Equal(true,html.Contains("approximate pattern density"));Equal(false,html.Contains("<script>bad"));});
            Test("Undo detects a later manual color edit",()=>Equal(false,UndoPolicy.CanRestore(true,"original","applied","manually-edited")));
            Test("Undo retries accept both applied and already-restored states",()=>{Equal(true,UndoPolicy.CanRestore(true,"original","applied","original"));Equal(true,UndoPolicy.CanRestore(true,"original","applied","applied"));});
            Test("Interrupted operation can recover a partially applied state",()=>Equal(true,UndoPolicy.CanRestore(false,"original",null,"partially-applied")));
            Test("Captured selection keeps only chosen drawings when live selection changes",()=>{
                var selection=new CapturedSelection{ModelPath="C:/Model",Keys=new List<string>{"d2","d1"}};
                Equal("d2,d1",string.Join(",",selection.MatchingKeys(new[]{"d1","d2","d3"},new[]{"d1","d2","d3"})));
            });
            Test("Captured selection never broadens to all available drawings",()=>{
                var selection=new CapturedSelection{ModelPath="C:/Model",Keys=new List<string>{"d2"}};
                Equal("d2",string.Join(",",selection.MatchingKeys(new[]{"d1","d2","d3"},new[]{"d1","d2","d3"})));
            });
            Test("Empty captured selection is rejected",()=>Throws(()=>new CapturedSelection{ModelPath="C:/Model"}.Validate("C:/Model")));
            Test("Captured drawings cannot cross model boundaries",()=>Throws(()=>new CapturedSelection{ModelPath="C:/ModelA",Keys=new List<string>{"d1"}}.Validate("C:/ModelB")));
            Test("Missing captured drawing requires recapture instead of silent partial apply",()=>Throws(()=>new CapturedSelection{ModelPath="C:/Model",Keys=new List<string>{"d1","deleted"}}.MatchingKeys(new[]{"d1"},new[]{"d1"})));
            Test("Drawing type filter narrows captured selection",()=>{
                var selection=new CapturedSelection{ModelPath="C:/Model",Keys=new List<string>{"GA1","A1"}};
                Equal("GA1",string.Join(",",selection.MatchingKeys(new[]{"GA1","A1"},new[]{"GA1"})));
            });
            Test("Type filter excluding the captured set gives an explicit failure",()=>Throws(()=>new CapturedSelection{ModelPath="C:/Model",Keys=new List<string>{"A1"}}.MatchingKeys(new[]{"A1","GA1"},new[]{"GA1"})));
            Test("Duplicate captured identifiers are rejected",()=>Throws(()=>new CapturedSelection{ModelPath="C:/Model",Keys=new List<string>{"d1","d1"}}.Validate("C:/Model")));
            Test("Selected-drawing scan round-trips without renumbering old source enums",()=>{
                Equal(0,(int)ScanSource.WholeModel);Equal(1,(int)ScanSource.OpenDrawing);
                var option=new Options{ScanFrom=ScanSource.SelectedDrawings,Scope=ApplyScope.SelectedDrawings};option.Validate();
                JsonFiles.Write(presetPath,new Preset{Options=option});Equal(ScanSource.SelectedDrawings,Preset.Load(presetPath).Options.ScanFrom);
            });
            Console.WriteLine($"RESULT: {passed} passed, {failed} failed. These checks do not run Tekla or WPF.");
        }
        finally{Directory.Delete(folder,true);}
        Environment.ExitCode=failed==0?0:1;
    }
    private static void Test(string name,Action action){try{action();passed++;Console.WriteLine("PASS "+name);}catch(Exception ex){failed++;Console.WriteLine("FAIL "+name+": "+ex.Message);}}
    private static void Equal(object expected,object actual){if(!Equals(expected,actual))throw new Exception($"Expected '{expected}', actual '{actual}'.");}
    private static void Throws(Action action){try{action();}catch{return;}throw new Exception("Expected rejection.");}
}
