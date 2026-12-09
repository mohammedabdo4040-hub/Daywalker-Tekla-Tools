using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenDcs.Tekla;
using OpenDcs.Core;

namespace OpenDcs.Tekla { public sealed class PartColorState { public int ObjectId; public string ModelId; } }
internal static class JournalChecks
{
    private static void Expect(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Main()
    {
        var root = Path.Combine(Path.GetTempPath(), "DaywalkerJournal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new JournalStore(root);
            var first=store.Read("123", "[A]");
            first.Originals[7]=new PartColorState{ObjectId=7, ModelId="model-part"};
            store.Write(first);
            Expect(store.Read("123","[A]").Originals[7].ModelId == "model-part", "Valid backup must stay intact.");
            var path=Path.Combine(root,"OpenDCS2026","color-backups","123.json");
            var old = JsonFiles.Read<DrawingJournal>(path);old.ModelPath=Path.Combine(root,"other-model");JsonFiles.Write(path,old);
            var bytes=File.ReadAllBytes(path);
            try { store.Read("123","[A]"); throw new Exception("Read-only call accepted conflicting backup."); }
            catch (InvalidDataException) { Expect(bytes.SequenceEqual(File.ReadAllBytes(path)), "Read-only call mutated backup."); }
            var fresh=store.Read("123","[A]", true);
            Expect(fresh.Originals.Count==0 && fresh.ModelPath==Path.GetFullPath(root),"New baseline must reflect current model.");
            Expect(!File.Exists(path),"Old backup should be moved before creating fresh one.");
            Expect(store.ArchivedConflicts.Count==1,"Conflict archive must be reported.");
            var archive=Directory.GetFiles(Path.Combine(root,"OpenDCS2026","color-backups","archived-previous-color-schemes"));
            Expect(archive.Length==1 && bytes.SequenceEqual(File.ReadAllBytes(archive[0])),"Original bytes must survive in archive.");
            store.Write(fresh);
            Expect(store.Read("123","[A]").Originals.Count==0,"Fresh baseline must be valid.");
            var corruptPath=Path.Combine(root,"OpenDCS2026","color-backups","456.json");
            File.WriteAllText(corruptPath,"{invalid json");
            try { store.Read("456","[B]"); throw new Exception("Read-only corrupt backup was accepted."); }
            catch (InvalidDataException) { Expect(File.ReadAllText(corruptPath)=="{invalid json","Corrupt record changed during read-only action."); }
            var next=store.Read("456","[B]",true);Expect(next.DrawingKey=="456", "Corrupt backup must start fresh for intended drawing.");
            Expect(Directory.GetFiles(Path.GetDirectoryName(archive[0])).Length==2, "Both conflict files must be archived.");
            Console.WriteLine("PASS: 7 backup preservation and new-baseline assertions.");
        }
        finally { Directory.Delete(root,true); }
    }
}
