using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FirebirdSql.Data.FirebirdClient;
using FirebirdSql.Data.Services;

namespace Nexus.Services
{
    /// <summary>
    /// Handles online Firebird backups (<see cref="FbBackup"/>) and restores (<see cref="FbRestore"/>),
    /// with seamless fallback for legacy file-copied raw .fdb backups.
    /// </summary>
    public static class BackupService
    {
        private static readonly SemaphoreSlim BackupLock = new(1, 1);

        /// <summary>
        /// Creates a transactionally consistent Firebird archive (.fbk) via the Firebird Services API
        /// while connections remain open. If the database server is local and cannot write directly
        /// to <paramref name="destinationPath"/> (for example, restricted user profile folders), stages
        /// the backup inside the database directory and moves it cleanly.
        /// </summary>
        public static async Task CreateBackupAsync(string destinationPath, string? connectionString = null)
        {
            if (string.IsNullOrWhiteSpace(destinationPath))
                throw new ArgumentException("Destination backup path is required.", nameof(destinationPath));

            string connStr = connectionString ?? DatabaseService.ConnStr;
            if (string.IsNullOrWhiteSpace(connStr))
                throw new InvalidOperationException("Database connection string is not configured.");

            string? destDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(destDir))
                Directory.CreateDirectory(destDir);

            await BackupLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await Task.Run(() => RunOnlineBackup(connStr, destinationPath)).ConfigureAwait(false);
            }
            finally
            {
                BackupLock.Release();
            }
        }

        /// <summary>
        /// Restores either a Firebird gbak archive (.fbk) via <see cref="FbRestore"/> or, for
        /// backwards compatibility, a legacy raw .fdb copy saved by earlier Nexus versions.
        /// Takes a local safety copy before overwriting and cleans it up if unneeded.
        /// </summary>
        public static async Task RestoreBackupAsync(string sourcePath, string? connectionString = null)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                throw new FileNotFoundException("Backup file not found.", sourcePath);

            string connStr = connectionString ?? DatabaseService.ConnStr;
            if (string.IsNullOrWhiteSpace(connStr))
                throw new InvalidOperationException("Database connection string is not configured.");

            await BackupLock.WaitAsync().ConfigureAwait(false);
            try
            {
                var builder = new FbConnectionStringBuilder(connStr);
                string dbPath = builder.Database ?? "";
                bool isLegacyRawDb = IsRawFirebirdDatabaseFile(sourcePath);

                string? safetyPath = null;
                if (!string.IsNullOrWhiteSpace(dbPath) && IsLocalDataSource(builder.DataSource) && File.Exists(dbPath))
                {
                    safetyPath = dbPath + $".pre_restore_{DateTime.Now:yyyyMMdd_HHmmss}.bak";
                    try { File.Copy(dbPath, safetyPath, overwrite: true); }
                    catch (Exception ex)
                    {
                        AppLogger.Warn("Backup", $"Could not write pre-restore safety copy: {ex.Message}");
                        safetyPath = null;
                    }
                }

                FbConnection.ClearAllPools();
                await Task.Delay(500).ConfigureAwait(false);

                try
                {
                    if (isLegacyRawDb)
                    {
                        if (string.IsNullOrWhiteSpace(dbPath) || !IsLocalDataSource(builder.DataSource))
                            throw new InvalidOperationException("Legacy raw .fdb copies can only be restored against a local Firebird server.");

                        await Task.Delay(1000).ConfigureAwait(false);
                        await Task.Run(() => File.Copy(sourcePath, dbPath, overwrite: true)).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Run(() => RunOnlineRestore(connStr, sourcePath, builder)).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Backup", $"Restore failed from '{sourcePath}'.", ex);
                    if (safetyPath != null && File.Exists(safetyPath) && !string.IsNullOrWhiteSpace(dbPath))
                    {
                        try
                        {
                            FbConnection.ClearAllPools();
                            await Task.Delay(500).ConfigureAwait(false);
                            File.Copy(safetyPath, dbPath, overwrite: true);
                        }
                        catch (Exception rollbackEx)
                        {
                            AppLogger.Error("Backup", "Failed to revert database from pre-restore safety copy.", rollbackEx);
                        }
                    }
                    throw;
                }
            }
            finally
            {
                BackupLock.Release();
            }
        }

        /// <summary>
        /// Checks whether <paramref name="filePath"/> begins with a Firebird ODS database header page
        /// (<c>pag_type = 0x01</c>, zero SCN/page number on page 0) rather than a gbak backup stream.
        /// </summary>
        public static bool IsRawFirebirdDatabaseFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;

            Span<byte> header = stackalloc byte[16];
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Read(header) < 16)
                return false;

            return header[0] == 0x01
                && header[1] == 0x00
                && header[2] == 0x00
                && header[3] == 0x00
                && header[8] == 0x00
                && header[9] == 0x00
                && header[10] == 0x00
                && header[11] == 0x00
                && header[12] == 0x00
                && header[13] == 0x00
                && header[14] == 0x00
                && header[15] == 0x00;
        }

        private static void RunOnlineBackup(string connStr, string destinationPath)
        {
            var builder = new FbConnectionStringBuilder(connStr);
            string? dbDir = Path.GetDirectoryName(builder.Database ?? "");
            bool canStageLocally = IsLocalDataSource(builder.DataSource) && !string.IsNullOrWhiteSpace(dbDir) && Directory.Exists(dbDir);

            try
            {
                ExecuteFbBackup(connStr, destinationPath);
                return;
            }
            catch (Exception ex) when (canStageLocally)
            {
                AppLogger.Warn("Backup", $"Direct FbBackup to '{destinationPath}' failed ({ex.Message}); staging in database folder.");
            }

            string tempFbk = Path.Combine(dbDir!, $".nexus_staging_{Guid.NewGuid():N}.fbk");
            try
            {
                ExecuteFbBackup(connStr, tempFbk);
                File.Move(tempFbk, destinationPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempFbk))
                {
                    try { File.Delete(tempFbk); } catch { }
                }
            }
        }

        private static void ExecuteFbBackup(string connStr, string targetFbk)
        {
            if (File.Exists(targetFbk))
                File.Delete(targetFbk);

            var backup = new FbBackup(connStr)
            {
                Options = FbBackupFlags.NoGarbageCollect
            };
            backup.BackupFiles.Add(new FbBackupFile(targetFbk, null));
            backup.Execute();
        }

        private static void RunOnlineRestore(string connStr, string sourcePath, FbConnectionStringBuilder builder)
        {
            string? dbDir = Path.GetDirectoryName(builder.Database ?? "");
            bool canStageLocally = IsLocalDataSource(builder.DataSource) && !string.IsNullOrWhiteSpace(dbDir) && Directory.Exists(dbDir);

            try
            {
                ExecuteFbRestore(connStr, sourcePath);
                return;
            }
            catch (Exception ex) when (canStageLocally && !string.Equals(Path.GetDirectoryName(sourcePath), dbDir, StringComparison.OrdinalIgnoreCase))
            {
                AppLogger.Warn("Backup", $"Direct FbRestore from '{sourcePath}' failed ({ex.Message}); staging in database folder.");
            }

            string tempFbk = Path.Combine(dbDir!, $".nexus_restore_{Guid.NewGuid():N}.fbk");
            try
            {
                File.Copy(sourcePath, tempFbk, overwrite: true);
                ExecuteFbRestore(connStr, tempFbk);
            }
            finally
            {
                if (File.Exists(tempFbk))
                {
                    try { File.Delete(tempFbk); } catch { }
                }
            }
        }

        private static void ExecuteFbRestore(string connStr, string sourceFbk)
        {
            var restore = new FbRestore(connStr)
            {
                Options = FbRestoreFlags.Replace
            };
            restore.BackupFiles.Add(new FbBackupFile(sourceFbk, null));
            restore.Execute();
        }

        private static bool IsLocalDataSource(string? dataSource)
        {
            if (string.IsNullOrWhiteSpace(dataSource)) return true;
            string host = dataSource.Trim();
            return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.Equals("127.0.0.1", StringComparison.Ordinal)
                || host.Equals("::1", StringComparison.Ordinal)
                || host.Equals(".", StringComparison.Ordinal)
                || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
