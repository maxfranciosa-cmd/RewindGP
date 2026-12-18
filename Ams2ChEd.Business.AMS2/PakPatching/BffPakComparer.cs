namespace Ams2ChEd.Business.AMS2.PakPatching
{
    /// <summary>
    /// Tells whether a pak on disk is still the backed-up original with only our livery-slot
    /// patch on top, or whether the game replaced it since (an AMS2 update rewrites the paks).
    /// The slot patcher only ever changes .rcf entries, and the repacker copies every other
    /// entry verbatim (same CRC and sizes), so a file whose non-.rcf entries all match the
    /// backup is ours. An update that changed nothing but .rcf entries would pass as ours too;
    /// the content of the rest of the pak is all this can go by.
    /// </summary>
    public static class BffPakComparer
    {
        public static bool DiffersOnlyInRcfEntries(string backupPakPath, string currentPakPath)
        {
            try
            {
                return DiffersOnlyInRcfEntries(
                    BffPakReader.Read(backupPakPath).Entries,
                    BffPakReader.Read(currentPakPath).Entries);
            }
            catch (Exception)
            {
                // Unreadable either side: it can't be shown to be our patch.
                return false;
            }
        }

        public static bool DiffersOnlyInRcfEntries(IReadOnlyList<BffTocEntry> backupEntries, IReadOnlyList<BffTocEntry> currentEntries)
        {
            if (backupEntries.Count != currentEntries.Count)
                return false;

            var backupByUid = new Dictionary<ulong, BffTocEntry>();
            foreach (var entry in backupEntries)
            {
                if (!backupByUid.TryAdd(entry.Uid, entry))
                    return false;
            }

            foreach (var current in currentEntries)
            {
                if (!backupByUid.TryGetValue(current.Uid, out var backup))
                    return false;

                if (IsRcf(current) && IsRcf(backup))
                    continue;

                if (current.Crc != backup.Crc
                    || current.PakSize != backup.PakSize
                    || current.OriginalSize != backup.OriginalSize
                    || current.CompressionType != backup.CompressionType)
                    return false;
            }

            return true;
        }

        private static bool IsRcf(BffTocEntry entry) =>
            entry.Extension.Trim().StartsWith("rcf", StringComparison.OrdinalIgnoreCase);
    }
}
