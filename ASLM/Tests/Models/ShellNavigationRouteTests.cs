// Copyright NEXTGGTECH. Apache License 2.0.

using ASLM.Models;

namespace ASLM.Tests.Models
{
    /// <summary>
    /// Verifies the persisted shell-route contract independently from MAUI controls and runtime ports.
    /// </summary>
    public sealed class ShellNavigationRouteTests
    {
        /// <summary>
        /// Verifies startup restores supported routes when enabled and opens Modules otherwise.
        /// </summary>
        [Theory]
        [InlineData(true, "home", "modules")]
        [InlineData(true, null, "modules")]
        [InlineData(true, "unknown", "modules")]
        [InlineData(true, "consoles", "consoles")]
        [InlineData(true, "modules", "modules")]
        [InlineData(true, "aslm-api", "aslm-api")]
        [InlineData(true, "module::aslm-chat", "module::aslm-chat")]
        [InlineData(false, "consoles", "modules")]
        [InlineData(false, "module::aslm-chat", "modules")]
        public void Initial_page_respects_last_page_preference(bool restoreLastPage, string? lastPage, string expected)
        {
            var navigation = new AppNavigationConfig
            {
                RestoreLastPage = restoreLastPage,
                LastPage = lastPage!
            };

            navigation.GetInitialPage().Should().Be(expected);
        }

        /// <summary>
        /// Verifies that normalization trims the route, matches the fixed pages case-insensitively, returns their
        /// canonical spelling, keeps well-formed module routes with a lower-case prefix, and maps everything else
        /// to Modules.
        /// </summary>
        [Theory]
        [InlineData(null, ShellNavigationRoute.Modules)]
        [InlineData("", ShellNavigationRoute.Modules)]
        [InlineData("unknown", ShellNavigationRoute.Modules)]
        [InlineData(" HOME ", ShellNavigationRoute.Modules)]
        [InlineData("Consoles", ShellNavigationRoute.Consoles)]
        [InlineData("modules", ShellNavigationRoute.Modules)]
        [InlineData("ASLM-API", ShellNavigationRoute.AslmApi)]
        [InlineData(" MODULE::aslm-chat ", "module::aslm-chat")]
        public void Normalize_returns_canonical_supported_route(string? route, string expected)
        {
            ShellNavigationRoute.Normalize(route).Should().Be(expected);
        }

        /// <summary>
        /// Verifies that a module route created from a padded id can be parsed back to the trimmed id and contains
        /// no local address, so persisted routes never depend on a port.
        /// </summary>
        [Fact]
        public void Module_route_preserves_identifier_without_local_url_or_port()
        {
            var route = ShellNavigationRoute.ForModule(" aslm-chat ");

            ShellNavigationRoute.TryGetModuleId(route, out var moduleId).Should().BeTrue();
            moduleId.Should().Be("aslm-chat");
            route.Should().NotContain("localhost");
            route.Should().NotContain("127.0.0.1");
        }

        /// <summary>
        /// Verifies that a blank module id falls back to Modules in both route creation and normalization.
        /// </summary>
        [Fact]
        public void Invalid_module_route_falls_back_to_modules()
        {
            ShellNavigationRoute.Normalize("module::   ").Should().Be(ShellNavigationRoute.Modules);
            ShellNavigationRoute.ForModule("   ").Should().Be(ShellNavigationRoute.Modules);
        }
    }
}
