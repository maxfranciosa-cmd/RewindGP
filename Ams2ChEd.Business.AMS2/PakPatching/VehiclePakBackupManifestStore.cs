using System.Security.Cryptography;
using System.Text;
using Ams2ChEd.Business.AMS2.Helpers;

namespace Ams2ChEd.Business.AMS2.PakPatching
{
    /// <summary>
    /// Backs up pak files before they're first patched, and restores them on request. Backups
    /// are keyed per-install (a short hash of the normalized install folder path) under
    /// <see cref="StoragePaths.VehiclePakBackupsFolder"/>, so restoring always targets whichever
    /// install folder the caller currently has configured - not necessarily the one recorded at
    /// backup time (a player could repoint the app at a different AMS2 install in between).
    /// </summary>
    public class VehiclePakBackupManifestStore
    {
        public VehiclePakBackupManifest Load(string ams2InstallFolder)
        {
            string manifestPath = GetManifestPath(ams2InstallFolder);
            if (!File.Exists(manifestPath))
                return new VehiclePakBackupManifest { InstallFolder = ams2InstallFolder };

            return VehiclePakBackupManifestSerializer.Parse(File.ReadAllText(manifestPath));
        }

        public bool HasAnyBackup(string ams2InstallFolder) => Load(ams2InstallFolder).Entries.Count > 0;

        /// <summary>
        /// Backs up the file at <paramref name="absolutePakPath"/> before it's patched. An existing
        /// backup is kept while the file is still that original, or that original with only our
        /// patch on top (<see cref="BffPakComparer"/>). Otherwise the game replaced the file since
        /// the backup was made (an AMS2 update rewrites the paks), so the file on disk is the new
        /// original and the backup is taken again. Returns true if a backup was made.
        /// </summary>
        public bool EnsureBackedUp(string ams2InstallFolder, string absolutePakPath)
        {
            string relativePath = Path.GetRelativePath(ams2InstallFolder, absolutePakPath);
            var manifest = Load(ams2InstallFolder);
            string backupsFolder = GetBackupFilesFolder(ams2InstallFolder);

            var existing = FindEntry(manifest, relativePath);
            if (existing != null)
            {
                string existingBackupPath = Path.Combine(backupsFolder, existing.BackupFileName);
                if (File.Exists(existingBackupPath) && IsBackupStillCurrent(existing, existingBackupPath, absolutePakPath))
                    return false;

                manifest.Entries.Remove(existing);
            }

            Directory.CreateDirectory(backupsFolder);

            string backupFileName = SanitizeFileName(relativePath) + ".bak";
            string backupPath = Path.Combine(backupsFolder, backupFileName);

            File.Copy(absolutePakPath, backupPath, overwrite: true);

            manifest.InstallFolder = ams2InstallFolder;
            manifest.Entries.Add(new VehiclePakBackupEntry
            {
                RelativePakPath = relativePath,
                BackupFileName = backupFileName,
                BackedUpAtUtc = DateTime.UtcNow,
                OriginalSha256 = ComputeSha256(absolutePakPath),
            });

            Save(ams2InstallFolder, manifest);
            return true;
        }

        /// <summary>True while <paramref name="currentPakPath"/> is the backed-up original, or that original with only our patch on top.</summary>
        private static bool IsBackupStillCurrent(VehiclePakBackupEntry entry, string backupPath, string currentPakPath) =>
            string.Equals(ComputeSha256(currentPakPath), entry.OriginalSha256, StringComparison.OrdinalIgnoreCase)
            || BffPakComparer.DiffersOnlyInRcfEntries(backupPath, currentPakPath);

        private static VehiclePakBackupEntry? FindEntry(VehiclePakBackupManifest manifest, string relativePath) =>
            manifest.Entries.FirstOrDefault(e => string.Equals(e.RelativePakPath, relativePath, StringComparison.OrdinalIgnoreCase));

        /// <summary>Returns the backup file path for an already-backed-up pak (relative to <paramref name="ams2InstallFolder"/>), or null if it was never backed up. Used to roll back a partially-committed patch attempt.</summary>
        public string? TryGetBackupPath(string ams2InstallFolder, string absolutePakPath)
        {
            string relativePath = Path.GetRelativePath(ams2InstallFolder, absolutePakPath);
            var entry = Load(ams2InstallFolder).Entries
                .FirstOrDefault(e => string.Equals(e.RelativePakPath, relativePath, StringComparison.OrdinalIgnoreCase));

            return entry is null ? null : Path.Combine(GetBackupFilesFolder(ams2InstallFolder), entry.BackupFileName);
        }

        /// <summary>
        /// Restores every backed-up pak for this install back over the current file, then clears the
        /// manifest. Best-effort per file (a missing backup file is skipped, not fatal) - the caller
        /// decides whether a partial restore still counts as success. A pak the game has replaced
        /// since its backup (an AMS2 update), or removed, is left as it is and its backup dropped:
        /// it no longer carries our patch, and copying the backup over it would put back the
        /// previous game version's file.
        /// </summary>
        public (int restored, int missing) RestoreAll(string ams2InstallFolder)
        {
            var manifest = Load(ams2InstallFolder);
            if (manifest.Entries.Count == 0)
                return (0, 0);

            int restored = 0, missing = 0;
            foreach (var entry in manifest.Entries)
            {
                string targetPath = Path.Combine(ams2InstallFolder, entry.RelativePakPath);
                string backupPath = Path.Combine(GetBackupFilesFolder(ams2InstallFolder), entry.BackupFileName);

                if (!File.Exists(backupPath))
                {
                    missing++;
                    continue;
                }

                if (!File.Exists(targetPath) || !IsBackupStillCurrent(entry, backupPath, targetPath))
                {
                    File.Delete(backupPath);
                    continue;
                }

                File.Copy(backupPath, targetPath, overwrite: true);
                File.Delete(backupPath);
                restored++;
            }

            Save(ams2InstallFolder, new VehiclePakBackupManifest { InstallFolder = ams2InstallFolder });
            return (restored, missing);
        }

        private static void Save(string ams2InstallFolder, VehiclePakBackupManifest manifest)
        {
            string manifestPath = GetManifestPath(ams2InstallFolder);
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            File.WriteAllText(manifestPath, VehiclePakBackupManifestSerializer.Serialize(manifest));
        }

        private static string GetManifestPath(string ams2InstallFolder) =>
            Path.Combine(StoragePaths.VehiclePakBackupsFolder, InstallHash(ams2InstallFolder), "manifest.json");

        private static string GetBackupFilesFolder(string ams2InstallFolder) =>
            Path.Combine(StoragePaths.VehiclePakBackupsFolder, InstallHash(ams2InstallFolder), "files");

        private static string InstallHash(string ams2InstallFolder)
        {
            string normalized = ams2InstallFolder.Trim().TrimEnd('\\', '/').ToLowerInvariant();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
            return Convert.ToHexString(hash)[..16];
        }

        private static string SanitizeFileName(string relativePath) =>
            string.Concat(relativePath.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '\\' or '/' ? '_' : c));

        private static string ComputeSha256(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
    }
}
