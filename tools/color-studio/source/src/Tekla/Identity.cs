using D = Tekla.Structures.Drawing;

namespace OpenDcs.Tekla
{
    internal static class Identity
    {
        // The 2026 public DatabaseObject surface hides Identifier. This SDK helper
        // is publicly callable but resides in DrawingInternal: a documented
        // compatibility dependency for this 2026-only build, not reflection.
        public static global::Tekla.Structures.Identifier Identifier(D.DatabaseObject item)
            => global::Tekla.Structures.DrawingInternal.DatabaseObjectExtensions.GetIdentifier(item);
        public static int ObjectId(D.DatabaseObject item) => Identifier(item).ID;
    }
}
