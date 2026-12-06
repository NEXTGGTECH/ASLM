// Copyright NEXTGGTECH. Apache License 2.0.

using ASLM.Services.Modules;
using Foundation;

namespace ASLM
{
    /// <summary>
    /// Seeds the per-user ASLM data root from the templates bundled under <c>Resources/seed</c>.
    /// </summary>
    /// <remarks>
    /// The macOS application bundle carries the same catalogs as the Windows payload. Startup copies missing
    /// templates into <see cref="AppRoot.Directory"/> so existing engine and module state survives app updates.
    /// </remarks>
    public static class MacAppDataSeeder
    {
        // Fields and constants

        /// <summary>
        /// Name of the bundle resource folder that holds the template files.
        /// </summary>
        private const string SeedFolderName = "seed";

        /// <summary>
        /// Top-level data folders that always exist in the data root, even when the bundle has no template for them.
        /// </summary>
        private static readonly string[] RootFolders = ["Data", "Engines", "Models", ModuleSeedImporter.ModulesFolderName];


        // Seeding

        /// <summary>
        /// Creates the data root and copies missing template files from the app bundle.
        /// </summary>
        public static void EnsureSeeded()
        {
            var rootDir = AppRoot.Directory;

            // Create the standard folder layout so later code can rely on it.
            foreach (var folder in RootFolders)
            {
                Directory.CreateDirectory(Path.Combine(rootDir, folder));
            }

            // Locate the bundled templates; a bundle without a seed folder has nothing to copy.
            var resourcePath = NSBundle.MainBundle.ResourcePath;
            if (string.IsNullOrEmpty(resourcePath))
            {
                return;
            }

            var seedDir = Path.Combine(resourcePath, SeedFolderName);
            if (!Directory.Exists(seedDir))
            {
                return;
            }

            // Module folders are imported together by id. Other templates retain their file-by-file seeding.
            foreach (var directory in Directory.EnumerateDirectories(seedDir))
            {
                if (Path.GetFileName(directory) == ModuleSeedImporter.ModulesFolderName)
                {
                    ModuleSeedImporter.SeedProfile(directory, rootDir, Console.Error.WriteLine);
                    continue;
                }

                CopyMissingFiles(directory, seedDir, rootDir);
            }

            CopyMissingFiles(seedDir, seedDir, rootDir, SearchOption.TopDirectoryOnly);
        }

        /// <summary>
        /// Mirrors template files into the profile while preserving every existing destination file.
        /// </summary>
        private static void CopyMissingFiles(
            string sourceDirectory, string seedRoot, string profileRoot, SearchOption search = SearchOption.AllDirectories)
        {
            foreach (var sourceFile in Directory.EnumerateFiles(sourceDirectory, "*", search))
            {
                var targetFile = Path.Combine(profileRoot, Path.GetRelativePath(seedRoot, sourceFile));
                if (File.Exists(targetFile)) continue;

                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                File.Copy(sourceFile, targetFile);
            }
        }
    }
}
