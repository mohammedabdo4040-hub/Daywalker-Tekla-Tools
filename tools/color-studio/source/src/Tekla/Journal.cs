using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using OpenDcs.Core;

namespace OpenDcs.Tekla
{
    public sealed class DrawingUndo
    {
        public string OperationId, Kind;
        public bool Complete;
        public List<PartColorState> Before = new List<PartColorState>();
        public List<PartColorState> After = new List<PartColorState>();
        public List<int> BeforeLegend = new List<int>(), AfterLegend = new List<int>(), ShownBefore = new List<int>();
    }
    public sealed class DrawingJournal
    {
        public int Version = 1;
        public string ModelPath, DrawingKey, DrawingMark;
        public Dictionary<int, PartColorState> Originals = new Dictionary<int, PartColorState>();
        public List<int> LegendIds = new List<int>();
        public DrawingUndo Undo;
    }
    public sealed class JournalStore
    {
        private readonly string folder, model;
        public readonly List<string> ArchivedConflicts = new List<string>();
        public JournalStore(string modelPath)
        {
            model = Path.GetFullPath(modelPath);
            folder = Path.Combine(model, "OpenDCS2026", "color-backups");
        }
        private string PathFor(string key)
        {
            foreach (char c in key) if (!char.IsLetterOrDigit(c) && c != '-') throw new InvalidDataException("Invalid drawing key.");
            return Path.Combine(folder, key + ".json");
        }
        public DrawingJournal Read(string key, string mark, bool startNewOnConflict = false)
        {
            string path = PathFor(key);
            if (!File.Exists(path)) return new DrawingJournal { ModelPath = model, DrawingKey = key, DrawingMark = mark };
            DrawingJournal j = null;
            string reason = null;
            try { j = JsonFiles.Read<DrawingJournal>(path); }
            catch (Exception ex) when (ex is JsonException || ex is InvalidDataException)
            { reason = "unreadable backup (" + ex.GetType().Name + ")"; }
            if (reason == null && (j == null || j.Version != 1 || j.DrawingKey != key
                || !SameModel(j.ModelPath, model) || j.Originals == null || j.LegendIds == null))
                reason = "record identity or format does not match this model/drawing";
            if (reason != null)
            {
                if (!startNewOnConflict)
                    throw new InvalidDataException("A previous color backup conflicts with this drawing: " + reason + ". Its file was preserved at " + path + ". Apply your new colors to archive the old backup and start a new baseline. Undo/Reset/inspection will not replace backup files.");
                // Never delete the old record. The user chose to replace the former
                // color baseline. Move it atomically, then create a NEW baseline from
                // the colors actually present at the moment of the next Apply.
                var archived = Archive(path);
                ArchivedConflicts.Add(mark + ": previous backup archived at " + archived + " (" + reason + "). New colors start from the current drawing state.");
                return new DrawingJournal { ModelPath = model, DrawingKey = key, DrawingMark = mark };
            }
            return j;
        }
        private static bool SameModel(string saved, string current)
        {
            if (string.IsNullOrWhiteSpace(saved)) return false;
            try { return string.Equals(Path.GetFullPath(saved).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(current).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }
        private string Archive(string path)
        {
            var directory = Path.Combine(folder, "archived-previous-color-schemes");
            Directory.CreateDirectory(directory);
            // Unique destination in the same model volume; File.Move never overwrites.
            string destination = Path.Combine(directory, System.DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "_" + Path.GetFileNameWithoutExtension(path) + "_" + Guid.NewGuid().ToString("N") + ".json");
            File.Move(path, destination);
            return destination;
        }
        public void Write(DrawingJournal journal) => JsonFiles.Write(PathFor(journal.DrawingKey), journal);
    }
}
