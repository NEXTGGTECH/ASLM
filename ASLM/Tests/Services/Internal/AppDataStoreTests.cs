// Copyright NEXTGGTECH. Apache License 2.0.

using ASLM.Models;
using ASLM.Tests.TestSupport;

namespace ASLM.Tests.Services.Internal
{
    /// <summary>
    /// Verifies loading, normalizing and saving of the persisted application data, including legacy files,
    /// invalid JSON, available update candidates and the persisted UI language.
    /// </summary>
    public sealed class AppDataStoreTests
    {
        // Defaults and round trip

        /// <summary>
        /// Verifies that missing application data is recreated with defaults.
        /// </summary>
        [Fact]
        public async Task LoadAsync_creates_defaults_when_file_missing()
        {
            var layout = new AslmFileSystemLayout();
            layout.ResetDataAppDirectory();
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());

            await store.LoadAsync();

            store.IsFirstRun.Should().BeTrue();
            store.Data.Api.SidebarVisible.Should().BeTrue();
            store.Data.Navigation.RestoreLastPage.Should().BeTrue();
            store.Data.Navigation.LastPage.Should().Be(ShellNavigationRoute.Modules);
            store.Data.Personalization.Appearance.Should().Be("System");
            store.Data.Personalization.Language.Should().Be(AppLocalizationService.GetDefaultLanguage());
            File.Exists(layout.AppDataFilePath).Should().BeTrue("LoadAsync persists defaults when the file is missing");
        }

        /// <summary>
        /// Verifies that ordinary application data survives a save and reload.
        /// </summary>
        [Fact]
        public async Task SaveAsync_and_LoadAsync_round_trip()
        {
            var layout = new AslmFileSystemLayout();
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            await store.LoadAsync();

            store.Data.FirstRunCompleted = true;
            store.Data.User.Name = "RoundTrip";
            store.Data.Navigation.RestoreLastPage = false;
            store.Data.Navigation.LastPage = ShellNavigationRoute.ForModule("aslm-chat");
            store.Data.Navigation.SidebarExpanded = true;
            await store.SaveAsync();

            var reloaded = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            await reloaded.LoadAsync();

            reloaded.IsFirstRun.Should().BeFalse();
            reloaded.Data.User.Name.Should().Be("RoundTrip");
            reloaded.Data.Navigation.RestoreLastPage.Should().BeFalse();
            reloaded.Data.Navigation.LastPage.Should().Be("module::aslm-chat");
            reloaded.Data.Navigation.SidebarExpanded.Should().BeTrue();
            File.Exists(layout.AppDataFilePath).Should().BeTrue();
        }


        // Legacy and unknown values

        /// <summary>
        /// Verifies that the legacy server preference migrates only to page visibility and is omitted on save.
        /// </summary>
        [Theory]
        [InlineData("""{"serverEnabled":false}""", false)]
        [InlineData("""{"serverEnabled":true,"sidebarVisible":false}""", false)]
        [InlineData("""{"sidebarVisible":true,"serverEnabled":false}""", true)]
        public async Task LoadAsync_migrates_legacy_api_page_visibility(string apiSettings, bool sidebarVisible)
        {
            var layout = new AslmFileSystemLayout();
            layout.WriteAppDataJson($$"""{"api":{{apiSettings}}}""");
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());

            await store.LoadAsync();
            store.Data.Api.SidebarVisible.Should().Be(sidebarVisible);
            await store.SaveAsync();

            var saved = await File.ReadAllTextAsync(layout.AppDataFilePath);
            saved.Should().NotContain("serverEnabled").And.Contain("sidebarVisible");
            await store.LoadAsync();
            store.Data.Api.SidebarVisible.Should().Be(sidebarVisible);
        }

        /// <summary>
        /// Verifies that data written before navigation persistence existed receives safe enabled defaults.
        /// </summary>
        [Fact]
        public async Task LoadAsync_adds_navigation_defaults_to_legacy_data()
        {
            var layout = new AslmFileSystemLayout();
            layout.WriteAppDataJson("""
                {
                  "firstRunCompleted": true,
                  "user": {
                    "name": "Legacy"
                  }
                }
                """);
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());

            await store.LoadAsync();

            store.Data.Navigation.RestoreLastPage.Should().BeTrue();
            store.Data.Navigation.LastPage.Should().Be(ShellNavigationRoute.Modules);
            store.Data.Personalization.Appearance.Should().Be("System");
        }

        /// <summary>
        /// Verifies that an unsupported persisted appearance falls back to the system theme.
        /// </summary>
        [Fact]
        public async Task LoadAsync_normalizes_unknown_appearance_to_system_theme()
        {
            var layout = new AslmFileSystemLayout();
            layout.WriteAppDataJson("""
                { "personalization": { "appearance": "Unknown" } }
                """);
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());

            await store.LoadAsync();

            store.Data.Personalization.Appearance.Should().Be("System");
        }

        /// <summary>
        /// Verifies that legacy profiles retain their navigation preferences and drop the retired setting on save.
        /// </summary>
        [Theory]
        [InlineData(false, "home", ShellNavigationRoute.Modules)]
        [InlineData(true, "module::aslm-chat", "module::aslm-chat")]
        public async Task Loads_and_saves_navigation_from_a_profile_with_home_visibility(
            bool disableHome, string lastPage, string expectedPage)
        {
            var layout = new AslmFileSystemLayout();
            layout.WriteAppDataJson($$"""
                {
                    "navigation": {
                        "restoreLastPage": true,
                        "sidebarExpanded": true,
                        "disableHomePage": {{(disableHome ? "true" : "false")}},
                        "lastPage": "{{lastPage}}"
                    }
                }
                """);
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());

            await store.LoadAsync();

            store.Data.Navigation.RestoreLastPage.Should().BeTrue();
            store.Data.Navigation.SidebarExpanded.Should().BeTrue();
            store.Data.Navigation.GetInitialPage().Should().Be(expectedPage);
            store.Data.Navigation.LastPage.Should().Be(expectedPage);

            await store.SaveAsync();

            var saved = await File.ReadAllTextAsync(layout.AppDataFilePath);
            saved.Should().NotContain("disableHomePage");
        }


        // Persistence edge cases

        /// <summary>
        /// Verifies that an hourly check result remains actionable after ASLM restarts inside the same window.
        /// </summary>
        [Fact]
        public async Task SaveAsync_and_LoadAsync_preserve_available_update_candidates()
        {
            var layout = new AslmFileSystemLayout();
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            await store.LoadAsync();
            store.Data.Updates.AvailableAppUpdate = new PersistedUpdateCandidate
            {
                TargetKind = "app",
                TargetId = "aslm",
                Name = "ASLM",
                RemoteVersion = "v9.0.0",
                ReleaseTag = "v9.0.0",
                DownloadUrl = "https://example.invalid/aslm.zip"
            };

            await store.SaveAsync();

            var reloaded = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            await reloaded.LoadAsync();

            reloaded.Data.Updates.AvailableAppUpdate.Should().NotBeNull();
            reloaded.Data.Updates.AvailableAppUpdate!.ReleaseTag.Should().Be("v9.0.0");
            reloaded.Data.Updates.AvailableAppUpdate.DownloadUrl.Should().Be("https://example.invalid/aslm.zip");
        }

        /// <summary>
        /// Verifies that invalid persisted JSON falls back to safe defaults.
        /// </summary>
        [Fact]
        public async Task LoadAsync_recreates_defaults_on_invalid_json()
        {
            var layout = new AslmFileSystemLayout();
            layout.WriteAppDataJson("{ not valid json");

            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            await store.LoadAsync();

            store.Data.User.Name.Should().BeEmpty();
            store.IsFirstRun.Should().BeTrue();
        }


        // Language

        /// <summary>
        /// Verifies that an absent, null or empty language setting resolves to the system default language and that
        /// the resolved value is persisted and read back unchanged.
        /// </summary>
        [Theory]
        [InlineData("{}")]
        [InlineData("{\"personalization\":null}")]
        [InlineData("{\"personalization\":{}}")]
        [InlineData("{\"personalization\":{\"language\":null}}")]
        [InlineData("{\"personalization\":{\"language\":\"\"}}")]
        public async Task Missing_language_uses_system_default_and_survives_save(string json)
        {
            var layout = new AslmFileSystemLayout();
            layout.WriteAppDataJson(json);
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            var expected = AppLocalizationService.GetDefaultLanguage();

            await store.LoadAsync();
            store.Data.Personalization.Language.Should().Be(expected);
            await store.SaveAsync();

            var reloaded = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            await reloaded.LoadAsync();
            reloaded.Data.Personalization.Language.Should().Be(expected);
        }

        /// <summary>
        /// Verifies that a language picked before the setup is finished survives a restart while the application
        /// still counts as a first run.
        /// </summary>
        [Theory]
        [InlineData("en")]
        [InlineData("ar")]
        [InlineData("pt-BR")]
        [InlineData("zh-Hant")]
        public async Task Language_selected_before_setup_survives_restart_without_completing_setup(string language)
        {
            var layout = new AslmFileSystemLayout();
            layout.WriteAppDataJson("{}");
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            await store.LoadAsync();

            store.Data.Personalization.Language = language;
            await store.SaveAsync();

            var reloaded = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());
            await reloaded.LoadAsync();

            reloaded.IsFirstRun.Should().BeTrue();
            new AppLocalizationService(reloaded).GetCurrentLanguage().Should().Be(language);
        }

        /// <summary>
        /// Verifies that a saved language is canonicalized by case (unsupported values fall back to English) and that
        /// it wins over the system default language.
        /// </summary>
        [Theory]
        [InlineData("en", "en")]
        [InlineData("de", "de")]
        [InlineData("PT-br", "pt-BR")]
        [InlineData("zh-hant", "zh-Hant")]
        [InlineData("unsupported", "en")]
        public async Task Saved_language_takes_precedence_over_system_default(string savedLanguage, string expected)
        {
            var layout = new AslmFileSystemLayout();
            layout.WriteAppDataJson($$"""
                { "firstRunCompleted": true, "personalization": { "language": "{{savedLanguage}}" } }
                """);
            var store = new AppDataStore(TestLoggerFactory.Create<AppDataStore>());

            await store.LoadAsync();

            store.Data.Personalization.Language.Should().Be(expected);
            new AppLocalizationService(store).GetCurrentLanguage().Should().Be(expected);
        }
    }
}
