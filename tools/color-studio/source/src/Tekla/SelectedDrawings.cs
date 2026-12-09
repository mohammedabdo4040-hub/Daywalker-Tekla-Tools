using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenDcs.Core;
using D = Tekla.Structures.Drawing;

namespace OpenDcs.Tekla
{
    public sealed partial class Engine
    {
        public SelectionSummary CaptureSelectedDrawings()
        {
            Connect();
            // Explicit refresh invalidates the previous list, including when refresh fails.
            capturedSelection = null;
            var keys = new List<string>(); var marks = new List<string>();
            var selected = drawings.GetDrawingSelector().GetSelected();
            while (selected.MoveNext())
            {
                var drawing = selected.Current;
                if (drawing == null) continue;
                if (!Matches(drawing, DrawingKind.All)) continue;
                string key = Key(drawing);
                if (!keys.Contains(key)) { keys.Add(key); marks.Add(drawing.Mark + " " + drawing.Name); }
            }
            if (keys.Count == 0)
                throw new InvalidOperationException("No supported DRAWING rows were returned by Tekla. In Document Manager select GA, Assembly, Cast Unit or Single Part drawing rows with Ctrl/Shift (not model objects or PDF/DWG file rows), keep the list open, and click Capture selected drawings again. Nothing will be applied.");
            capturedSelection = new CapturedSelection { ModelPath = modelPath, Keys = keys };
            capturedSelection.Validate(modelPath);
            return new SelectionSummary { Count = keys.Count, Marks = marks };
        }
        public void ClearCapturedDrawings() { capturedSelection = null; }
        private List<D.Drawing> SelectedTargets(DrawingKind kind)
        {
            if (capturedSelection == null) throw new InvalidOperationException("Capture selected drawings from Document Manager first. No drawing needs to be open.");
            capturedSelection.Validate(modelPath);
            var all = new Dictionary<string,D.Drawing>(); var e = drawings.GetDrawings();
            while(e.MoveNext()) if(e.Current != null) all[Key(e.Current)] = e.Current;
            var keys = capturedSelection.MatchingKeys(all.Keys, all.Where(pair=>Matches(pair.Value,kind)).Select(pair=>pair.Key));
            return keys.Select(key=>all[key]).ToList();
        }
        private D.Drawing ActivateTarget(D.Drawing target, bool visible)
        {
            var current = drawings.GetActiveDrawing();
            if (current != null && Key(current) == Key(target)) return current;
            if (current != null)
            {
                Check(drawings.SaveActiveDrawing(), "Could not save the current drawing before switching.");
                Check(drawings.CloseActiveDrawing(true), "Could not close the current drawing before switching.");
            }
            // Background activation returned success on some Tekla 2026 installations
            // while GetActiveDrawing remained null. Open visibly so the drawing API
            // has an editor to read and write; close it automatically after processing.
            Check(drawings.SetActiveDrawing(target, true), "Tekla could not open drawing " + target.Mark);
            D.Drawing opened = null;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                opened = drawings.GetActiveDrawing();
                if (opened != null && Key(opened) == Key(target)) break;
                if (opened != null && Key(opened) != Key(target)) break;
                System.Threading.Thread.Sleep(100);
            }
            if (opened == null || Key(opened) != Key(target))
            {
                var actual = opened == null ? "none" : opened.Mark + " [" + Key(opened) + "]";
                throw new InvalidOperationException("Tekla opened a different drawing. Requested " + target.Mark + " [" + Key(target) + "]; active: " + actual + ". No colors were applied to that other drawing.");
            }
            // Use the fresh active database wrapper, not the Document Manager enumerator object.
            return opened;
        }
        private static string DescribeDrawingFailure(Exception error)
        {
            if (error is D.CannotPerformOperationDrawingNotUpToDateException)
                return "Drawing needs updating in Tekla before it can be opened. Update it in Document Manager, then retry. It was not force-opened.";
            return error.GetType().Name + ": " + error.Message;
        }
        private List<PartData> ScanCaptured(Options options, CancellationToken token, IProgress<string> progress)
        {
            var targets = SelectedTargets(options.DrawingType); var original = drawings.GetActiveDrawing();
            var parts = new List<PartData>(); var failed = new List<string>(); int index = 0;
            // A batch scan may need to switch editors. Preserve existing edits first.
            if (original != null) Check(drawings.SaveActiveDrawing(), "Could not save the open drawing before scanning the captured list.");
            try
            {
                foreach (var target in targets)
                {
                    token.ThrowIfCancellationRequested(); progress.Report("Scanning captured drawing " + (++index) + "/" + targets.Count + ": " + target.Mark);
                    if (target.IsLocked) { failed.Add(target.Mark + ": locked"); continue; }
                    try
                    {
                        var active = ActivateTarget(target, false);
                        foreach (var p in Parts(active, options.Views))
                        {
                            token.ThrowIfCancellationRequested(); var data = ReadPart(p, options); if(data!=null) parts.Add(data);
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { failed.Add(target.Mark + ": " + DescribeDrawingFailure(ex)); }
                    finally
                    {
                        var active=drawings.GetActiveDrawing();
                        if (active != null && Key(active) == Key(target)) Check(drawings.CloseActiveDrawing(true), "Could not close scanned drawing " + target.Mark);
                    }
                }
            }
            finally
            {
                var active = drawings.GetActiveDrawing();
                if (original != null && (active == null || Key(active) != Key(original))) ActivateTarget(original, true);
                else if(original==null && active!=null) Check(drawings.CloseActiveDrawing(true), "Could not return to the model after scanning.");
            }
            if (failed.Count > 0)
                throw new InvalidOperationException("Captured-drawing scan is incomplete; the existing color table was kept. Resolve these drawings and scan again, or use Whole Model scan to prepare colors and let Apply report unavailable drawings:\n" + string.Join("\n",failed));
            if (parts.Count == 0) throw new InvalidOperationException("No model parts found in the captured drawings for the current View Scope. Check All views and the drawing type filter.");
            return parts;
        }
    }
}
