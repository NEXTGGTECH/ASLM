// Copyright NEXTGGTECH. Apache License 2.0.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace ASLM.Services.Modules
{
    /// <summary>
    /// Adds packaged modules to a profile without modifying any existing module directory.
    /// </summary>
    internal static class ModuleSeedImporter
    {
        /// <summary>
        /// The name of the profile directory that holds module manifests and their files.
        /// </summary>
        internal const string ModulesFolderName = "Modules";


        // Import

        /// <summary>
        /// Adds one complete directory per missing manifest id, recording each addition for the caller's rollback.
        /// </summary>
        internal static void AddMissingModules(
            string sourceRoot, string profileRoot, Action<string> log, ICollection<string>? addedDirectories = null)
        {
            var seeds = ModuleManifestDiscovery.EnumerateInstalledManifests(sourceRoot)
                .OrderBy(Path.GetDirectoryName, StringComparer.Ordinal).ToArray();
            if (seeds.Length == 0) return;

            // Hold the profile lock across discovery and publication so two importers cannot add the same id.
            var modulesRoot = Path.Combine(profileRoot, ModulesFolderName);
            using var importLock = OpenImportLock(profileRoot);
            if (Directory.CreateDirectory(modulesRoot).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"The profile modules directory is a link: '{modulesRoot}'.");

            var existingIds = ModuleManifestDiscovery.EnumerateInstalledManifests(modulesRoot)
                .Select(path => ReadId(path, log))
                .OfType<string>()
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Copy complete entries into the profile. A seed remains a catalog entry with its original manifest.
            foreach (var manifest in seeds)
            {
                var sourceDirectory = Path.GetDirectoryName(manifest)!;
                var id = ReadId(manifest, log);
                if (id == null || existingIds.Contains(id)) continue;

                var destination = FindAvailableDirectory(modulesRoot, Path.GetFileName(sourceDirectory));
                PublishDirectory(sourceDirectory, destination, log);
                addedDirectories?.Add(destination);
                existingIds.Add(id);
                log($"Added bundled module '{id}' to '{destination}'.");
            }
        }

        /// <summary>
        /// Seeds a profile at startup and reports inaccessible templates without preventing startup.
        /// </summary>
        internal static void SeedProfile(string sourceRoot, string profileRoot, Action<string> log)
        {
            try
            {
                AddMissingModules(sourceRoot, profileRoot, log);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log($"Could not import bundled modules: {ex.Message}");
            }
        }

        /// <summary>
        /// Opens a lock shared by the patcher and startup seeders. The file stays in place so every process locks
        /// the same file.
        /// </summary>
        private static FileStream OpenImportLock(string profileRoot)
        {
            var updateDirectory = Path.Combine(profileRoot, ".aslm-update");
            Directory.CreateDirectory(updateDirectory);
            var path = Path.Combine(updateDirectory, "module-seeds.lock");
            var wait = Stopwatch.StartNew();

            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) when (wait.Elapsed < TimeSpan.FromSeconds(2))
                {
                    // Another importer may still be publishing. Retry briefly before reporting a persistent error.
                    Thread.Sleep(50);
                }
            }
        }

        /// <summary>
        /// Reads just the manifest identity, including legacy property casing, without resolving module runtime data.
        /// </summary>
        private static string? ReadId(string path, Action<string> log)
        {
            string? id = null;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (property.Name.Equals("id", StringComparison.OrdinalIgnoreCase))
                            id = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                    }
                }
            }
            catch (JsonException ex)
            {
                // Invalid JSON cannot identify a module. Its directory still counts as occupied.
                log($"Ignoring invalid module manifest '{path}': {ex.Message}");
                return null;
            }

            if (!string.IsNullOrWhiteSpace(id)) return id;
            log($"Ignoring module manifest without a string id: '{path}'.");
            return null;
        }


        // Directory publication

        /// <summary>
        /// Uses the seed's own name when available, or finds a free sibling even if a file occupies the preferred name.
        /// </summary>
        private static string FindAvailableDirectory(string modulesRoot, string name)
        {
            var destination = Path.Combine(modulesRoot, name);
            for (var suffix = 2; EntryExists(destination); suffix++)
                destination = Path.Combine(modulesRoot, $"{name}-{suffix.ToString(CultureInfo.InvariantCulture)}");

            return destination;
        }

        /// <summary>
        /// Treats files, directories and dangling links as occupied names.
        /// </summary>
        private static bool EntryExists(string path)
        {
            try
            {
                _ = File.GetAttributes(path);
                return true;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Only a missing entry leaves this name available.
                return false;
            }
        }

        /// <summary>
        /// Stages a complete seed on the destination volume and publishes it without replacing anything.
        /// </summary>
        private static void PublishDirectory(string source, string destination, Action<string> log)
        {
            var workDirectory = Path.Combine(Path.GetDirectoryName(destination)!, $".aslm-seed-{Guid.NewGuid():N}");
            var stagedDirectory = Path.Combine(workDirectory, "content");
            try
            {
                // Keep the staged manifest below the discovery depth until the whole directory is ready.
                CopySeedDirectory(new DirectoryInfo(source), stagedDirectory);
                Directory.Move(stagedDirectory, destination);
            }
            finally
            {
                try
                {
                    if (Directory.Exists(workDirectory)) Directory.Delete(workDirectory, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The leftover staging folder is outside module discovery and cannot hide the original error.
                    log($"Could not clean module seed staging directory '{workDirectory}': {ex.Message}");
                }
            }
        }

        /// <summary>
        /// Copies the packaged module tree without following links to anything outside it.
        /// </summary>
        private static void CopySeedDirectory(DirectoryInfo source, string destination)
        {
            if (source.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Bundled module directory is a link: '{source.FullName}'.");

            Directory.CreateDirectory(destination);
            foreach (var entry in source.EnumerateFileSystemInfos())
            {
                var path = Path.Combine(destination, entry.Name);
                if (entry is DirectoryInfo directory)
                {
                    CopySeedDirectory(directory, path);
                    continue;
                }

                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"Bundled module file is a link: '{entry.FullName}'.");

                File.Copy(entry.FullName, path, overwrite: false);
                if (OperatingSystem.IsWindows())
                    File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
                else
                    File.SetUnixFileMode(path, File.GetUnixFileMode(entry.FullName));
            }
        }
    }
}
