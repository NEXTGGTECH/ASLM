// Copyright NEXTGGTECH. Apache License 2.0.

using Microsoft.Maui.Platforms.Linux.Gtk4.Handlers;

namespace ASLM.Services.Controls
{
    /// <summary>
    /// Preserves WebKit sandboxing and forwards native navigation decisions to ASLM's navigation policy.
    /// </summary>
    public sealed class LinuxWebViewHandler : WebViewHandler
    {
        // Fields

        /// <summary>
        /// Whether the WebKit bindings were already initialized in this process.
        /// </summary>
        private static bool _initialized;


        // Native view lifecycle

        /// <summary>
        /// Initializes WebKit without the preview backend's automatic sandbox-disable workaround.
        /// </summary>
        protected override WebKit.WebView CreatePlatformView()
        {
            // GTK creates all handlers on one thread. Do not silently relax WebKit security on restricted hosts.
            if (!_initialized)
            {
                WebKit.Module.Initialize();
                _initialized = true;
            }

            return new WebKit.WebView();
        }

        /// <summary>
        /// Observes real navigation, including links and redirects not initiated by MAUI's Source property.
        /// </summary>
        protected override void ConnectHandler(WebKit.WebView platformView)
        {
            // "decide-policy" is emitted for every navigation decision, so links and redirects reach OnDecidePolicy.
            base.ConnectHandler(platformView);
            platformView.OnDecidePolicy += OnDecidePolicy;
        }

        /// <summary>
        /// Removes native callbacks before releasing a browser.
        /// </summary>
        protected override void DisconnectHandler(WebKit.WebView platformView)
        {
            platformView.OnDecidePolicy -= OnDecidePolicy;
            base.DisconnectHandler(platformView);
        }


        // Navigation policy

        /// <summary>
        /// Routes external popups to the system browser and lets the owning page decide other navigations.
        /// </summary>
        private bool OnDecidePolicy(WebKit.WebView sender, WebKit.WebView.DecidePolicySignalArgs args)
        {
            if (args.Decision is not WebKit.NavigationPolicyDecision navigation) return false;

            var url = navigation.GetNavigationAction().GetRequest().GetUri();
            if (args.DecisionType == WebKit.PolicyDecisionType.NewWindowAction &&
                WebViewExternalLinks.TryGetExternalUri(url, out var uri))
            {
                navigation.Ignore();
                _ = WebViewExternalLinks.OpenAsync(uri);
                return true;
            }

            // Cancel other navigation only when the owning MAUI view rejects it.
            if (VirtualView?.Navigating(WebNavigationEvent.NewPage, url) != true) return false;
            navigation.Ignore();
            return true;
        }
    }
}
