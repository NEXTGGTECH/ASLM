// Copyright NEXTGGTECH. Apache License 2.0.

using Foundation;
using Microsoft.Maui.Handlers;
using Microsoft.Maui.Platform;
using WebKit;

namespace ASLM.Services.Internal
{
    /// <summary>
    /// Sends external new-window requests to the system browser while retaining MAUI navigation handling.
    /// </summary>
    internal sealed class MacWebViewHandler : WebViewHandler
    {
        /// <summary>
        /// Strong reference to the navigation delegate, which WebKit holds weakly.
        /// </summary>
        private PopupNavigationDelegate? _navigationDelegate;

        /// <summary>
        /// Installs the delegate before WebKit can load a popup request in the current view.
        /// </summary>
        protected override void ConnectHandler(WKWebView platformView)
        {
            base.ConnectHandler(platformView);
            _navigationDelegate = new PopupNavigationDelegate(this);
            platformView.NavigationDelegate = _navigationDelegate;
        }

        /// <summary>
        /// Detaches the delegate and releases it with the handler.
        /// </summary>
        protected override void DisconnectHandler(WKWebView platformView)
        {
            platformView.WeakNavigationDelegate = null;
            _navigationDelegate?.Dispose();
            _navigationDelegate = null;
            base.DisconnectHandler(platformView);
        }

        /// <summary>
        /// Extends MAUI's navigation delegate so the existing document lifecycle and navigation state are preserved.
        /// </summary>
        private sealed class PopupNavigationDelegate(IWebViewHandler handler) : MauiWebViewNavigationDelegate(handler)
        {
            /// <summary>
            /// Cancels new-window requests with external web addresses before MAUI can reuse the current WebView.
            /// </summary>
            [Export("webView:decidePolicyForNavigationAction:decisionHandler:")]
            public override void DecidePolicy(WKWebView webView, WKNavigationAction navigationAction,
                Action<WKNavigationActionPolicy> decisionHandler)
            {
                if (navigationAction.TargetFrame is null &&
                    WebViewExternalLinks.TryGetExternalUri(navigationAction.Request.Url?.AbsoluteString, out var uri))
                {
                    decisionHandler(WKNavigationActionPolicy.Cancel);
                    _ = WebViewExternalLinks.OpenAsync(uri);
                    return;
                }

                base.DecidePolicy(webView, navigationAction, decisionHandler);
            }
        }
    }
}
