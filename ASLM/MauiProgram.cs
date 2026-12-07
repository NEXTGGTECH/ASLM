// Copyright NEXTGGTECH. Apache License 2.0.

using ASLM.Pages;
using Microsoft.Extensions.Logging;
#if LINUX
using Microsoft.Maui.Platforms.Linux.Gtk4.Hosting;
using Microsoft.Maui.Platforms.Linux.Gtk4.Essentials.Hosting;
#endif
#if WINDOWS
using Microsoft.Maui.Handlers;
#endif

namespace ASLM
{
    /// <summary>
    /// Configures the MAUI host, services, and page registrations.
    /// </summary>
    public static class MauiProgram
    {
        // App builder

        /// <summary>
        /// Creates the configured MAUI application instance: platform host, handlers, fonts, the dependency
        /// injection container with all services and pages, and the localization entry point.
        /// </summary>
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();

            // Select the platform host: the GTK4 head on Linux, the standard MAUI host elsewhere.
#if LINUX
            App.ConfigureLinuxLifetime();
            LinuxLayoutManager.Configure();
            ASLM.Services.Controls.LinuxGestureManager.Configure();
            ASLM.Services.Controls.LinuxControlStyles.Configure();
            builder.UseMauiAppLinuxGtk4<App>();
            builder.AddLinuxGtk4Essentials();
#else
            builder.UseMauiApp<App>();
#endif

            // Register custom control handlers (per platform) and the bundled fonts.
            builder.ConfigureMauiHandlers(handlers =>
                {
                    handlers.AddHandler<ConsoleOutputView, ConsoleOutputViewHandler>();
#if MACCATALYST
                    handlers.AddHandler<DialogHostView, DialogHostHandler>();
                    handlers.AddHandler<WebView, MacWebViewHandler>();
#endif
#if WINDOWS
                    handlers.AddHandler<WebView, WebViewClipboardHandler>();
#elif LINUX
                    handlers.AddHandler<WebView, ASLM.Services.Controls.LinuxWebViewHandler>();
                    handlers.AddHandler<Border, ASLM.Services.Controls.LinuxBorderHandler>();
                    handlers.AddHandler<Editor, ASLM.Services.Controls.LinuxEditorHandler>();
                    handlers.AddHandler<Picker, ASLM.Services.Controls.LinuxPickerHandler>();
                    handlers.AddHandler<Button, ASLM.Services.Controls.LinuxButtonHandler>();
                    handlers.AddHandler<CollectionView, ASLM.Services.Controls.LinuxCollectionViewHandler>();
                    handlers.AddHandler<Entry, ASLM.Services.Controls.LinuxEntryHandler>();
                    handlers.AddHandler<Switch, ASLM.Services.Controls.LinuxSwitchHandler>();
                    handlers.AddHandler<Label, ASLM.Services.Controls.LinuxLabelHandler>();
#endif
                })
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                    fonts.AddFont("SegoeUI-Semibold.ttf", "SegoeSemibold");
                    fonts.AddFont("FluentSystemIcons-Regular.ttf", "FluentUI");
                });

#if DEBUG
            // Keep debug logging enabled in development builds.
            builder.Logging.AddDebug();
            builder.Services.AddLogging(configure => configure.AddDebug());
#endif

            // Service registrations: singletons share state for the whole application lifetime
            builder.Services.AddSingleton<AppDataStore>();
            builder.Services.AddSingleton<DialogService>();
            builder.Services.AddSingleton<LegalAcceptanceService>();
            builder.Services.AddSingleton<EngineInstaller>();
            builder.Services.AddSingleton<ModuleEngineReconciler>();
            builder.Services.AddSingleton<ModuleEnvironmentResolver>();
            builder.Services.AddSingleton<ModuleTrustService>();
            builder.Services.AddSingleton<ModuleInstaller>();
            builder.Services.AddSingleton<ModuleConsoleStore>();
            builder.Services.AddSingleton<ProcessSnapshotReader>();
            builder.Services.AddSingleton<ProcessTracker>();
            builder.Services.AddSingleton<ModuleThemePayloadBuilder>();
            builder.Services.AddSingleton<ModuleLocalePayloadBuilder>();
            builder.Services.AddSingleton<AppLocalizationService>();
            builder.Services.AddSingleton<ModuleInteropHostState>();
            builder.Services.AddSingleton<ModuleStartThrottle>();
            builder.Services.AddSingleton<PortRegistry>();
            builder.Services.AddSingleton<ModuleRunner>();
            builder.Services.AddSingleton<ModuleDependencyService>();
            builder.Services.AddSingleton<ModuleDownloadBridge>();
            builder.Services.AddSingleton<DownloadStateStore>();
            builder.Services.AddSingleton<DataPreparationQueue>();
            builder.Services.AddSingleton<DataPreparationService>();
            builder.Services.AddSingleton<ModulePagePreparationQueue>();
            builder.Services.AddSingleton<DownloadCatalog>();
            builder.Services.AddSingleton<DownloadQueue>();
            builder.Services.AddSingleton<DownloadInstaller>();
            builder.Services.AddSingleton<NotificationCenter>();
            builder.Services.AddSingleton<OllamaSettingsStore>();
            builder.Services.AddSingleton<GitHubAccountStore>();
            builder.Services.AddSingleton<GitHubRateLimitStore>();
            builder.Services.AddSingleton<ModuleIconCache>();
            builder.Services.AddSingleton<GitHubUpdateClient>();
            builder.Services.AddSingleton<UpdateManager>();
            builder.Services.AddSingleton<UpdateScheduler>();
            builder.Services.AddSingleton<ModuleLaunchCoordinator>();
            builder.Services.AddSingleton<AslmModuleInteropServer>();
            builder.Services.AddSingleton<AslmMirrorServer>();
            builder.Services.AddSingleton<SettingsService>();
            builder.Services.AddSingleton<CustomThemesStore>();
            builder.Services.AddSingleton<ThemeService>();
            builder.Services.AddSingleton<SunriseService>();

            // Page registrations: transient, so each navigation gets a fresh page
            builder.Services.AddTransient<AppShellPage>();
            builder.Services.AddTransient<SetupWizardPage>();
            builder.Services.AddTransient<LoadingPage>();
            builder.Services.AddTransient<LegalAcceptanceView>();

            // Content view registrations: transient views hosted inside the application shell
            builder.Services.AddTransient<ConsolesView>();
            builder.Services.AddTransient<ModulesView>();
            builder.Services.AddTransient<AslmApiView>();
            builder.Services.AddTransient<NotificationsView>();
            builder.Services.AddTransient<DownloadsView>();
            builder.Services.AddTransient<SettingsView>();
            builder.Services.AddTransient<ModuleInfo>();

#if WINDOWS
            App.ConfigureWindowsLifetime();
            ConfigureWindowsCompactControlSizing();
#endif

            // Build the container, then bind the static string accessor to the localization service.
            var app = builder.Build();
            var localization = app.Services.GetRequiredService<AppLocalizationService>();
            Localization.L.Initialize(localization);

            // Cache maintenance must not delay the first window or initial setup.
            var moduleIcons = app.Services.GetRequiredService<ModuleIconCache>();
            _ = Task.Run(() => moduleIcons.PruneAsync());
            return app;
        }

#if WINDOWS
        // Windows control sizing

        /// <summary>
        /// Removes WinUI default minimum sizes and inner padding so compact checkboxes render centered.
        /// </summary>
        private static void ConfigureWindowsCompactControlSizing()
        {
            CheckBoxHandler.Mapper.AppendToMapping("CompactWindowsCheckBox", (handler, view) =>
            {
                handler.PlatformView.MinWidth = 16;
                handler.PlatformView.MinHeight = 16;
                handler.PlatformView.Padding = new Microsoft.UI.Xaml.Thickness(0);
            });

            SwitchHandler.Mapper.AppendToMapping("CompactWindowsSwitch", (handler, view) =>
            {
                handler.PlatformView.MinWidth = 16;
                handler.PlatformView.MinHeight = 16;
                handler.PlatformView.Padding = new Microsoft.UI.Xaml.Thickness(0);
            });
        }
#endif
    }
}
