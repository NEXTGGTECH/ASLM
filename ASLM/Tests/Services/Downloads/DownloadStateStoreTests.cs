// Copyright NEXTGGTECH. Apache License 2.0.

using ASLM.Tests.TestSupport;

namespace ASLM.Tests.Services.Downloads
{
    /// <summary>
    /// Verifies the persisted installation state of download catalog resources kept by
    /// <see cref="DownloadStateStore"/>.
    /// </summary>
    public sealed class DownloadStateStoreTests
    {
        /// <summary>
        /// Verifies that marking a resource installed records its installed flag and version, and that marking it
        /// uninstalled clears the installed flag.
        /// </summary>
        [Fact]
        public async Task MarkInstalledAsync_and_MarkUninstalledAsync_persist_state()
        {
            using var root = new UniqueAslmRoot();
            var store = new DownloadStateStore(TestLoggerFactory.Create<DownloadStateStore>());

            await store.MarkInstalledAsync("example", "models", "same-key", "1.2.3");

            store.GetResourceState("example", "models", "same-key")!.Installed.Should().BeTrue();
            store.GetResourceState("example", "models", "same-key")!.InstalledVersion.Should().Be("1.2.3");
            store.GetResourceState("example", "other", "same-key").Should().BeNull();
            store.GetResourceState("other", "models", "same-key").Should().BeNull();

            await store.MarkUninstalledAsync("example", "models", "same-key");

            store.GetResourceState("example", "models", "same-key")!.Installed.Should().BeFalse();
        }

        /// <summary>
        /// Verifies that looking up a resource key that was never recorded returns no state.
        /// </summary>
        [Fact]
        public void GetResourceState_returns_null_for_unknown_key()
        {
            using var root = new UniqueAslmRoot();
            var store = new DownloadStateStore(TestLoggerFactory.Create<DownloadStateStore>());

            store.GetResourceState("example", "models", "missing").Should().BeNull();
        }

        /// <summary>
        /// Verifies that inventory reconciliation adopts legacy records with their dates and leaves other providers intact.
        /// </summary>
        [Fact]
        public async Task ReconcileAsync_migrates_legacy_resources_and_clears_only_the_reported_provider()
        {
            using var root = new UniqueAslmRoot();
            var path = root.WriteDataAppFile("ASLM_Downloads.json", """
                {"resources":{
                    "keep":{"installed":true,"providerModuleId":"sample","installedVersion":"1","lastInstalledUtc":"old"},
                    "remove":{"installed":true,"providerModuleId":"sample"},
                    "other":{"installed":true,"providerModuleId":"other-provider"}
                }}
                """);
            var store = new DownloadStateStore(TestLoggerFactory.Create<DownloadStateStore>());
            store.GetResourceState("sample", "first", "keep")!.Installed.Should().BeTrue();
            var inventory = new Dictionary<string, HashSet<string>> { ["first"] = ["keep"], ["second"] = ["new"] };
            var observedAt = DateTimeOffset.UtcNow;

            var result = await store.ReconcileAsync("sample", inventory, true, observedAt, CancellationToken.None);
            result!.Added.Should().Be(1);
            result.Removed.Should().Be(1);
            (await store.ReconcileAsync("sample", inventory, true, observedAt, CancellationToken.None)).Should().BeNull();

            var reopened = new DownloadStateStore(TestLoggerFactory.Create<DownloadStateStore>());
            reopened.GetResourceState("sample", "first", "keep")!.LastInstalledUtc.Should().Be("old");
            reopened.GetResourceState("sample", "first", "remove").Should().BeNull();
            reopened.GetResourceState("sample", "second", "keep").Should().BeNull();
            reopened.GetResourceState("sample", "second", "new")!.Installed.Should().BeTrue();
            reopened.GetResourceState("other-provider", "first", "other")!.Installed.Should().BeTrue();
            File.ReadAllText(path).Should().NotContain("providerModuleId");
        }
    }
}
