// Copyright NEXTGGTECH. Apache License 2.0.

using System.Text.Json;
using System.Text.Json.Serialization;
using ASLM.Models;
using Microsoft.Extensions.Logging;
using CategoryMap = System.Collections.Generic.Dictionary<string, System.Collections.Generic.Dictionary<string, ASLM.Models.DownloadCatalogResourceState>>;
using ResourceMap = System.Collections.Generic.Dictionary<string, ASLM.Models.DownloadCatalogResourceState>;

namespace ASLM.Services.Downloads
{
    /// <summary>
    /// Persists the installation state of each download provider and category.
    /// </summary>
    public class DownloadStateStore
    {
        // Fields

        /// <summary>
        /// Absolute path of the catalog installation state file.
        /// </summary>
        private readonly string _filePath;

        /// <summary>
        /// Logger for state load and save failures.
        /// </summary>
        private readonly ILogger<DownloadStateStore> _logger;

        /// <summary>
        /// Serializes disk commits while allowing readers to see the last committed snapshot.
        /// </summary>
        private readonly SemaphoreSlim _writes = new(1, 1);

        /// <summary>
        /// Guards publication and initial loading of the state.
        /// </summary>
        private readonly object _lock = new();

        /// <summary>
        /// Records the latest accepted inventory or manual write for each provider.
        /// </summary>
        private readonly Dictionary<string, DateTimeOffset> _latestChanges = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// JSON settings for compact state entries with readable scope nesting.
        /// </summary>
        private readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>
        /// Holds the last committed state, loaded on first use.
        /// </summary>
        private DownloadCatalogStateFile? _state;


        // Initialization and state access

        /// <summary>
        /// Resolves the shared state file under the application's data root.
        /// </summary>
        public DownloadStateStore(ILogger<DownloadStateStore> logger)
        {
            _logger = logger;
            _filePath = Path.Combine(AppRoot.Directory, "Data", "App", "ASLM_Downloads.json");
        }

        /// <summary>
        /// Looks up a resource in its provider category, including older entries without a category.
        /// </summary>
        internal DownloadCatalogResourceState? GetResourceState(string moduleId, string categoryId, string resourceKey)
        {
            var categories = GetState().Resources.GetValueOrDefault(moduleId);
            return categories?.GetValueOrDefault(categoryId)?.GetValueOrDefault(resourceKey)
                ?? categories?.GetValueOrDefault(string.Empty)?.GetValueOrDefault(resourceKey);
        }

        /// <summary>
        /// Finds an installed state among the sources that actually offer a merged resource.
        /// </summary>
        internal DownloadCatalogResourceState? GetResourceState(
            IEnumerable<DownloadCatalogItemSource> sources, string resourceKey) =>
            sources.Select(source => GetResourceState(source.ModuleId, source.CategoryId, resourceKey))
                .FirstOrDefault(state => state?.Installed == true);


        // State writes

        /// <summary>
        /// Records a successful user-initiated installation under its resolved module category.
        /// </summary>
        internal Task MarkInstalledAsync(string moduleId, string categoryId, string resourceKey, string version) =>
            MarkAsync(moduleId, categoryId, resourceKey, new DownloadCatalogResourceState
            {
                Installed = true,
                InstalledVersion = string.IsNullOrWhiteSpace(version) ? null : version,
                LastInstalledUtc = DateTime.UtcNow.ToString("o")
            });

        /// <summary>
        /// Clears the selected category's installation mark after a successful removal.
        /// </summary>
        internal Task MarkUninstalledAsync(string moduleId, string categoryId, string resourceKey) =>
            MarkAsync(moduleId, categoryId, resourceKey, new DownloadCatalogResourceState());

        /// <summary>
        /// Commits a user operation while preserving the other categories of its provider.
        /// </summary>
        private async Task MarkAsync(string moduleId, string categoryId, string resourceKey,
            DownloadCatalogResourceState state)
        {
            await _writes.WaitAsync().ConfigureAwait(false);
            try
            {
                var categories = CopyCategories(moduleId);
                GetOrAddCategory(categories, categoryId)[resourceKey] = state;
                if (categoryId.Length != 0 && categories.TryGetValue(string.Empty, out var previous))
                    previous.Remove(resourceKey);
                _latestChanges[moduleId] = DateTimeOffset.UtcNow;
                await SaveAsync(moduleId, categories).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The physical operation succeeded even when its state could not be persisted.
                _logger.LogError(ex, "Failed to save download state for {ModuleId}.", moduleId);
            }
            finally { _writes.Release(); }
        }

        /// <summary>
        /// Applies the observed installs and removals for the reported categories without running their actions.
        /// </summary>
        internal async Task<DownloadInventoryChange?> ReconcileAsync(string moduleId,
            IReadOnlyDictionary<string, HashSet<string>> inventory, bool complete, DateTimeOffset observedAtUtc,
            CancellationToken ct)
        {
            await _writes.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // Reject a snapshot superseded by a real operation or a more recent observation.
                if (_latestChanges.TryGetValue(moduleId, out var latest) && latest >= observedAtUtc)
                    return null;

                var categories = CopyCategories(moduleId);
                var legacy = categories.GetValueOrDefault(string.Empty);
                var added = 0;
                var removed = 0;
                var migrated = false;
                foreach (var (categoryId, observed) in inventory)
                {
                    var resources = GetOrAddCategory(categories, categoryId);
                    foreach (var key in observed)
                    {
                        if (resources.GetValueOrDefault(key)?.Installed == true)
                        {
                            migrated |= legacy?.Remove(key) == true;
                            continue;
                        }
                        if (legacy?.Remove(key, out var old) == true && old.Installed)
                        {
                            resources[key] = old;
                            migrated = true;
                            continue;
                        }

                        resources[key] = new DownloadCatalogResourceState
                        {
                            Installed = true,
                            LastInstalledUtc = observedAtUtc.UtcDateTime.ToString("o")
                        };
                        added++;
                    }

                    // Clear only marks missing from this provider category's successful observation.
                    foreach (var key in resources.Where(pair => pair.Value.Installed && !observed.Contains(pair.Key))
                        .Select(static pair => pair.Key).ToArray())
                    {
                        resources.Remove(key);
                        removed++;
                    }
                }

                // Only a complete inventory can identify absent records whose legacy category is unknown.
                if (complete && legacy != null)
                {
                    removed += legacy.Values.Count(static state => state.Installed);
                    migrated |= categories.Remove(string.Empty);
                }

                var change = new DownloadInventoryChange(added, removed, migrated);
                ct.ThrowIfCancellationRequested();
                if (change.Changed || (!File.Exists(_filePath) && inventory.Values.Any(category => category.Count != 0)))
                    await SaveAsync(moduleId, categories).ConfigureAwait(false);
                _latestChanges[moduleId] = observedAtUtc;
                return change;
            }
            finally { _writes.Release(); }
        }


        // Loading and saving

        /// <summary>
        /// Loads either state format once, keeping legacy records under their known provider.
        /// </summary>
        private DownloadCatalogStateFile GetState()
        {
            lock (_lock)
            {
                if (_state != null) return _state;
                var state = new DownloadCatalogStateFile();
                try
                {
                    if (File.Exists(_filePath))
                    {
                        using var json = JsonDocument.Parse(File.ReadAllText(_filePath));
                        if (json.RootElement.ValueKind == JsonValueKind.Object &&
                            json.RootElement.TryGetProperty("resources", out var resources) &&
                            resources.ValueKind == JsonValueKind.Object)
                            ReadResources(state, resources);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
                {
                    _logger.LogError(ex, "Failed to read download state from {FilePath}.", _filePath);
                }
                return _state = state;
            }
        }

        /// <summary>
        /// Reads nested categories alongside legacy flat records that have no category.
        /// </summary>
        private void ReadResources(DownloadCatalogStateFile state, JsonElement resources)
        {
            foreach (var entry in resources.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                if (entry.Value.TryGetProperty("installed", out var flag) &&
                    flag.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    var provider = entry.Value.TryGetProperty("providerModuleId", out var owner) &&
                        owner.ValueKind == JsonValueKind.String ? owner.GetString()?.Trim() ?? string.Empty : string.Empty;
                    if (!string.IsNullOrWhiteSpace(entry.Name) &&
                        entry.Value.Deserialize<DownloadCatalogResourceState>(_jsonOptions) is { } legacy)
                    {
                        legacy.Normalize();
                        GetOrAddCategory(GetOrAddModule(state, provider), string.Empty).TryAdd(entry.Name.Trim(), legacy);
                    }
                    continue;
                }

                var categories = GetOrAddModule(state, entry.Name.Trim());
                foreach (var category in entry.Value.EnumerateObject())
                {
                    if (category.Value.ValueKind != JsonValueKind.Object) continue;
                    var records = GetOrAddCategory(categories, category.Name.Trim());
                    foreach (var resource in category.Value.EnumerateObject())
                    {
                        if (string.IsNullOrWhiteSpace(resource.Name) ||
                            resource.Value.ValueKind != JsonValueKind.Object) continue;
                        if (resource.Value.Deserialize<DownloadCatalogResourceState>(_jsonOptions) is not { } record) continue;
                        record.Normalize();
                        records[resource.Name.Trim()] = record;
                    }
                }
            }
        }

        /// <summary>
        /// Copies the dictionaries being edited while sharing immutable published record values.
        /// </summary>
        private CategoryMap CopyCategories(string moduleId)
        {
            var current = GetState().Resources.GetValueOrDefault(moduleId);
            return current?.ToDictionary(pair => pair.Key, pair => new ResourceMap(pair.Value,
                StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase)
                ?? new CategoryMap(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Replaces the file atomically and publishes the committed per-module snapshot to readers.
        /// </summary>
        private async Task SaveAsync(string moduleId, CategoryMap categories)
        {
            var snapshot = new DownloadCatalogStateFile
            {
                Resources = new(GetState().Resources, StringComparer.OrdinalIgnoreCase)
                {
                    [moduleId] = categories
                }
            };
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temporary = _filePath + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(snapshot, _jsonOptions))
                    .ConfigureAwait(false);
                File.Move(temporary, _filePath, overwrite: true);
                lock (_lock) _state = snapshot;
            }
            finally { File.Delete(temporary); }
        }

        /// <summary>
        /// Gets the deserialized module scope with case-insensitive category keys.
        /// </summary>
        private static CategoryMap GetOrAddModule(DownloadCatalogStateFile state, string moduleId)
        {
            if (!state.Resources.TryGetValue(moduleId, out var categories))
                state.Resources.Add(moduleId, categories = new(StringComparer.OrdinalIgnoreCase));
            return categories;
        }

        /// <summary>
        /// Gets the category scope with case-insensitive resource keys.
        /// </summary>
        private static ResourceMap GetOrAddCategory(CategoryMap categories, string categoryId)
        {
            if (!categories.TryGetValue(categoryId, out var resources))
                categories.Add(categoryId, resources = new(StringComparer.OrdinalIgnoreCase));
            return resources;
        }
    }

    /// <summary>
    /// Summarizes one successful reconciliation of the installed download state.
    /// </summary>
    internal sealed record DownloadInventoryChange(int Added, int Removed, bool Migrated)
    {
        /// <summary>
        /// Gets whether the reconciliation changed any stored state.
        /// </summary>
        public bool Changed => Added != 0 || Removed != 0 || Migrated;
    }
}
