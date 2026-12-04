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
        private static volatile bool _isMaintenanceInProgress;

        /// <summary>
        /// True while a manual backup or restore operation is running so background timers skip DB work.
        /// </summary>
        public static bool IsMaintenanceInProgress => _isMaintenanceInProgress;

        /// <summary>
        /// Creates a transactionally consistent Firebird archive (.fbk) via the Firebird Services API
        /// while connections remain open. If the database server is local and cannot write directly
        /// to <paramref name="destinationPath"/> (for example, restricted user profile folders), stages
        /// the backup inside the database directory and moves it cleanly.
        /// </summary>
        public static async Task CreateBackupAsync(
            string destinationPath,
            string? connectionString = null,
            IProgress<string>? progress = null)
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
            _isMaintenanceInProgress = true;
            try
            {
                progress?.Report("Creating Firebird backup archive...");
                await Task.Run(() => RunOnlineBackup(connStr, destinationPath, progress)).ConfigureAwait(false);
                progress?.Report("Backup completed.");
            }
            finally
            {
                _isMaintenanceInProgress = false;
                BackupLock.Release();
            }
        }

        /// <summary>
        /// Restores either a Firebird gbak archive (.fbk) or a legacy raw .fdb/.bak database file.
        /// For local servers, gbak backups are restored first into a staged temporary .fdb file and
        /// verified before shutting down active Firebird handles and atomically replacing the live DB.
        /// Keeps at most the latest 2 pre-restore safety copies.
        /// </summary>
        public static async Task RestoreBackupAsync(
            string sourcePath,
            string? connectionString = null,
            IProgress<string>? progress = null,
            Func<Task>? beforeSwapAsync = null)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                throw new FileNotFoundException("Backup file not found.", sourcePath);

            string connStr = connectionString ?? DatabaseService.ConnStr;
            if (string.IsNullOrWhiteSpace(connStr))
                throw new InvalidOperationException("Database connection string is not configured.");

            await BackupLock.WaitAsync().ConfigureAwait(false);
            _isMaintenanceInProgress = true;
            try
            {
                var builder = new FbConnectionStringBuilder(connStr);
                string dbPath = builder.Database ?? "";
                bool isLocal = IsLocalDataSource(builder.DataSource);
                bool isLegacyRawDb = IsRawFirebirdDatabaseFile(sourcePath);

                if (isLegacyRawDb)
                {
                    if (string.IsNullOrWhiteSpace(dbPath) || !isLocal)
                        throw new InvalidOperationException("Legacy raw .fdb/.bak copies can only be restored against a local Firebird server.");

                    await RestoreRawDatabaseLocalAsync(sourcePath, connStr, dbPath, progress, beforeSwapAsync).ConfigureAwait(false);
                }
                else if (isLocal && !string.IsNullOrWhiteSpace(dbPath))
                {
                    await RestoreArchiveLocalTwoPhaseAsync(sourcePath, connStr, builder, dbPath, progress, beforeSwapAsync).ConfigureAwait(false);
                }
                else
                {
                    await RestoreArchiveRemoteAsync(sourcePath, connStr, builder, dbPath, progress, beforeSwapAsync).ConfigureAwait(false);
                }

                PrunePreRestoreBackups(dbPath, keepCount: 2);
                progress?.Report("Restore completed.");
            }
            finally
            {
                _isMaintenanceInProgress = false;
                BackupLock.Release();
            }
        }

        private static async Task RestoreArchiveLocalTwoPhaseAsync(
            string sourcePath,
            string connStr,
            FbConnectionStringBuilder builder,
            string dbPath,
            IProgress<string>? progress,
            Func<Task>? beforeSwapAsync)
        {
            string dbDir = Path.GetDirectoryName(dbPath)
                ?? throw new InvalidOperationException("Target database directory is invalid.");
            Directory.CreateDirectory(dbDir);

            string stagedDbPath = Path.Combine(dbDir, $".ditiria_restoring_{Guid.NewGuid():N}.fdb");
            string stagedConnStr = BuildDatabaseConnectionString(builder, stagedDbPath);

            try
            {
                // Phase 1: Restore into an isolated temporary .fdb file and verify it BEFORE touching the live DB.
                progress?.Report("Restoring backup into staging database...");
                await Task.Run(() => RunStagedCreateRestore(stagedConnStr, sourcePath, dbDir)).ConfigureAwait(false);

                progress?.Report("Verifying restored database integrity...");
                await Task.Run(() => VerifyDatabaseOpens(stagedConnStr, stagedDbPath)).ConfigureAwait(false);

                // Phase 2: Pause background services, release Firebird file locks, back up live DB, and swap.
                progress?.Report("Closing active database connections...");
                if (beforeSwapAsync != null)
                {
                    try { await beforeSwapAsync().ConfigureAwait(false); } catch { }
                }

                FbConnection.ClearAllPools();
                await Task.Delay(300).ConfigureAwait(false);

                if (File.Exists(dbPath))
                {
                    TryShutdownDatabase(connStr);
                    FbConnection.ClearAllPools();
                    await Task.Delay(400).ConfigureAwait(false);
                }

                string? safetyPath = TryCreateSafetyCopy(dbPath);
                progress?.Report("Applying restored database...");
                try
                {
                    await MoveFileWithRetryAsync(stagedDbPath, dbPath).ConfigureAwait(false);
                }
                catch (Exception swapEx)
                {
                    AppLogger.Error("Backup", $"Atomic swap to '{dbPath}' failed.", swapEx);
                    if (safetyPath != null && File.Exists(safetyPath) && !File.Exists(dbPath))
                    {
                        try { File.Copy(safetyPath, dbPath, overwrite: true); } catch { }
                    }
                    TryBringDatabaseOnline(connStr);
                    throw;
                }

                // Ensure the newly swapped DB is online.
                TryBringDatabaseOnline(connStr);
            }
            finally
            {
                CleanupTempFile(stagedDbPath);
            }
        }

        private static async Task RestoreRawDatabaseLocalAsync(
            string sourcePath,
            string connStr,
            string dbPath,
            IProgress<string>? progress,
            Func<Task>? beforeSwapAsync)
        {
            string? dbDir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrWhiteSpace(dbDir))
                Directory.CreateDirectory(dbDir);

            progress?.Report("Closing active database connections...");
            if (beforeSwapAsync != null)
            {
                try { await beforeSwapAsync().ConfigureAwait(false); } catch { }
            }

            FbConnection.ClearAllPools();
            await Task.Delay(300).ConfigureAwait(false);

            if (File.Exists(dbPath))
            {
                TryShutdownDatabase(connStr);
                FbConnection.ClearAllPools();
                await Task.Delay(400).ConfigureAwait(false);
            }

            string? safetyPath = TryCreateSafetyCopy(dbPath);
            progress?.Report("Copying database file...");
            try
            {
                await CopyFileWithRetryAsync(sourcePath, dbPath).ConfigureAwait(false);
                TryBringDatabaseOnline(connStr);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Backup", $"Raw restore failed from '{sourcePath}'.", ex);
                if (safetyPath != null && File.Exists(safetyPath))
                {
                    try
                    {
                        FbConnection.ClearAllPools();
                        await CopyFileWithRetryAsync(safetyPath, dbPath).ConfigureAwait(false);
                        TryBringDatabaseOnline(connStr);
                    }
                    catch (Exception rollbackEx)
                    {
                        AppLogger.Error("Backup", "Failed to revert database from pre-restore safety copy.", rollbackEx);
                    }
                }
                throw;
            }
        }

        private static async Task RestoreArchiveRemoteAsync(
            string sourcePath,
            string connStr,
            FbConnectionStringBuilder builder,
            string dbPath,
            IProgress<string>? progress,
            Func<Task>? beforeSwapAsync)
        {
            progress?.Report("Closing active database connections...");
            if (beforeSwapAsync != null)
            {
                try { await beforeSwapAsync().ConfigureAwait(false); } catch { }
            }

            FbConnection.ClearAllPools();
            await Task.Delay(300).ConfigureAwait(false);

            TryShutdownDatabase(connStr);
            FbConnection.ClearAllPools();
            await Task.Delay(400).ConfigureAwait(false);

            progress?.Report("Restoring backup on server...");
            try
            {
                await Task.Run(() => ExecuteFbRestoreReplace(connStr, sourcePath)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error("Backup", $"Remote restore failed from '{sourcePath}'.", ex);
                throw;
            }
            finally
            {
                TryBringDatabaseOnline(connStr);
            }
        }

        private static void RunStagedCreateRestore(string stagedConnStr, string sourcePath, string dbDir)
        {
            try
            {
                ExecuteFbRestoreCreate(stagedConnStr, sourcePath);
                return;
            }
            catch (Exception ex) when (!string.Equals(Path.GetDirectoryName(sourcePath), dbDir, StringComparison.OrdinalIgnoreCase))
            {
                AppLogger.Warn("Backup", $"Direct staged FbRestore from '{sourcePath}' failed ({ex.Message}); copying archive into database folder.");
                CleanupTempFile(new FbConnectionStringBuilder(stagedConnStr).Database);
            }

            string tempFbk = Path.Combine(dbDir, $".ditiria_restore_{Guid.NewGuid():N}.fbk");
            try
            {
                File.Copy(sourcePath, tempFbk, overwrite: true);
                ExecuteFbRestoreCreate(stagedConnStr, tempFbk);
            }
            finally
            {
                CleanupTempFile(tempFbk);
            }
        }

        private static void VerifyDatabaseOpens(string stagedConnStr, string stagedDbPath)
        {
            if (!File.Exists(stagedDbPath) || new FileInfo(stagedDbPath).Length < 16 * 1024)
                throw new InvalidDataException("Restored database file is missing or incomplete.");

            using var conn = new FbConnection(stagedConnStr);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT FIRST 1 1 FROM RDB$DATABASE";
            _ = cmd.ExecuteScalar();
            conn.Close();
            FbConnection.ClearPool(conn);
        }

        private static string? TryCreateSafetyCopy(string dbPath)
        {
            if (string.IsNullOrWhiteSpace(dbPath) || !File.Exists(dbPath))
                return null;

            string safetyPath = dbPath + $".pre_restore_{DateTime.Now:yyyyMMdd_HHmmss}.bak";
            try
            {
                File.Copy(dbPath, safetyPath, overwrite: true);
                return safetyPath;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Backup", $"Could not write pre-restore safety copy: {ex.Message}");
                return null;
            }
        }

        private static void PrunePreRestoreBackups(string dbPath, int keepCount)
        {
            try
            {
                string? dir = Path.GetDirectoryName(dbPath);
                string fileName = Path.GetFileName(dbPath);
                if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(fileName) || !Directory.Exists(dir))
                    return;

                var oldFiles = new DirectoryInfo(dir)
                    .GetFiles($"{fileName}.pre_restore_*.bak")
                    .OrderByDescending(f => f.CreationTimeUtc)
                    .Skip(keepCount)
                    .ToList();

                foreach (var f in oldFiles)
                {
                    try { f.Delete(); } catch { }
                }
            }
            catch { }
        }

        private static void TryShutdownDatabase(string connStr)
        {
            try
            {
                var cfg = new FbConfiguration(connStr);
                cfg.DatabaseShutdown2(FbShutdownOnlineMode.Full, FbShutdownType.ForceShutdown, 0);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("Backup", $"DatabaseShutdown2 warning: {ex.Message}");
                try
                {
                    var cfg = new FbConfiguration(connStr);
                    cfg.DatabaseShutdown(FbShutdownMode.Forced, 0);
                }
                catch { }
            }
        }

        private static void TryBringDatabaseOnline(string connStr)
        {
            try
            {
                var cfg = new FbConfiguration(connStr);
                cfg.DatabaseOnline2(FbShutdownOnlineMode.Normal);
            }
            catch
            {
                try
                {
                    var cfg = new FbConfiguration(connStr);
                    cfg.DatabaseOnline();
                }
                catch { }
            }
        }

        private static string BuildDatabaseConnectionString(FbConnectionStringBuilder sourceBuilder, string databasePath)
        {
            var copy = new FbConnectionStringBuilder(sourceBuilder.ConnectionString)
            {
                Database = databasePath,
                Pooling = false
            };
            return copy.ConnectionString;
        }

        private static async Task MoveFileWithRetryAsync(string source, string destination)
        {
            Exception? lastEx = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    File.Move(source, destination, overwrite: true);
                    return;
                }
                catch (IOException ex)
                {
                    lastEx = ex;
                    FbConnection.ClearAllPools();
                    await Task.Delay(300).ConfigureAwait(false);
                }
            }
            throw lastEx ?? new IOException($"Failed to move '{source}' to '{destination}'.");
        }

        private static async Task CopyFileWithRetryAsync(string source, string destination)
        {
            Exception? lastEx = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    File.Copy(source, destination, overwrite: true);
                    return;
                }
                catch (IOException ex)
                {
                    lastEx = ex;
                    FbConnection.ClearAllPools();
                    await Task.Delay(300).ConfigureAwait(false);
                }
            }
            throw lastEx ?? new IOException($"Failed to copy '{source}' to '{destination}'.");
        }

        private static void CleanupTempFile(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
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

        private static void RunOnlineBackup(string connStr, string destinationPath, IProgress<string>? progress = null)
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
                progress?.Report("Finalizing backup file...");
            }

            string tempFbk = Path.Combine(dbDir!, $".ditiria_staging_{Guid.NewGuid():N}.fbk");
            try
            {
                ExecuteFbBackup(connStr, tempFbk);
                File.Move(tempFbk, destinationPath, overwrite: true);
            }
            finally
            {
                CleanupTempFile(tempFbk);
            }
        }

        private static void ExecuteFbBackup(string connStr, string targetFbk)
        {
            if (File.Exists(targetFbk))
                File.Delete(targetFbk);

            var backup = new FbBackup(connStr)
            {
                Options = FbBackupFlags.NoGarbageCollect,
                Verbose = true
            };
            // Subscribing to ServiceOutput with Verbose=true forces FbService.Execute() to drain
            // server output until Firebird finishes writing and closing the .fbk file.
            backup.ServiceOutput += (_, _) => { };
            backup.BackupFiles.Add(new FbBackupFile(targetFbk, null));
            backup.Execute();

            if (!File.Exists(targetFbk) || new FileInfo(targetFbk).Length == 0)
                throw new InvalidOperationException($"Firebird backup completed without writing '{targetFbk}'.");
        }

        private static void ExecuteFbRestoreCreate(string connStr, string sourceFbk)
        {
            var restore = new FbRestore(connStr)
            {
                Options = FbRestoreFlags.Create,
                Verbose = true
            };
            restore.ServiceOutput += (_, _) => { };
            restore.BackupFiles.Add(new FbBackupFile(sourceFbk, null));
            restore.Execute();
        }

        private static void ExecuteFbRestoreReplace(string connStr, string sourceFbk)
        {
            var restore = new FbRestore(connStr)
            {
                Options = FbRestoreFlags.Replace,
                Verbose = true
            };
            restore.ServiceOutput += (_, _) => { };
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
