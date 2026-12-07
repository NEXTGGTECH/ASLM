// Copyright NEXTGGTECH. Apache License 2.0.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Maui.ApplicationModel;

namespace ASLM.Services.Internal
{
    /// <summary>
    /// Routes external web links from embedded browser windows to the user's default browser.
    /// </summary>
    internal static class WebViewExternalLinks
    {
        /// <summary>
        /// Identifies web addresses that can leave the embedded browser, excluding local module pages.
        /// </summary>
        internal static bool TryGetExternalUri(string? url, [NotNullWhen(true)] out Uri? uri) =>
            Uri.TryCreate(url, UriKind.Absolute, out uri) &&
            uri.Scheme is "http" or "https" && !uri.IsLoopback;

        /// <summary>
        /// Opens a link after the native popup request has been canceled and handles launcher failures.
        /// </summary>
        internal static async Task OpenAsync(Uri uri)
        {
            try
            {
                if (!await Browser.Default.OpenAsync(uri, BrowserLaunchMode.External))
                    Debug.WriteLine("Could not open the system browser for a WebView link.");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Could not open the system browser for a WebView link: {ex.Message}");
            }
        }
    }
}
