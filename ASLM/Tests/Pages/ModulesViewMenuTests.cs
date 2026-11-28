// Copyright NEXTGGTECH. Apache License 2.0.

using ASLM.Pages;
using Microsoft.Maui.Graphics;

namespace ASLM.Tests.Pages
{
    /// <summary>
    /// Covers dashboard popup placement independently of card dimensions and native collection clipping.
    /// </summary>
    public sealed class ModulesViewMenuTests
    {
        /// <summary>
        /// Verifies that a menu of any of the tested heights keeps its full desired size, opens below the button,
        /// and is right-aligned to it when the dashboard has room, so additional actions are never shrunk or clipped.
        /// </summary>
        [Theory]
        [InlineData(130)]
        [InlineData(170)]
        [InlineData(250)]
        public void Menu_uses_the_full_content_height_when_the_dashboard_has_room(double height)
        {
            var anchor = new Rect(400, 40, 24, 24);
            var desired = new Size(200, height);

            var bounds = ModulesView.CalculateModuleMenuBounds(anchor, new Size(800, 600), desired);

            bounds.Size.Should().Be(desired);
            bounds.Top.Should().BeGreaterThan(anchor.Bottom);
            bounds.Right.Should().Be(anchor.Right);
        }

        /// <summary>
        /// Verifies that a button near the bottom edge opens the menu above itself at the full desired size, still
        /// inside the dashboard, so the last action is not dropped.
        /// </summary>
        [Fact]
        public void Menu_opens_above_a_button_near_the_bottom_of_the_dashboard()
        {
            var anchor = new Rect(400, 560, 24, 24);
            var desired = new Size(200, 170);

            var bounds = ModulesView.CalculateModuleMenuBounds(anchor, new Size(800, 600), desired);

            bounds.Size.Should().Be(desired);
            bounds.Bottom.Should().BeLessThan(anchor.Top);
            bounds.Top.Should().BeGreaterThanOrEqualTo(0);
        }

        /// <summary>
        /// Verifies that the menu uses the available height when it can fit only by overlapping the anchor
        /// and reducing the vertical margins.
        /// </summary>
        [Fact]
        public void Menu_keeps_all_its_rows_when_the_dashboard_is_short()
        {
            var viewport = new Size(300, 206);
            var anchor = new Rect(260, 90, 24, 24);
            var desired = new Size(200, 202);

            var bounds = ModulesView.CalculateModuleMenuBounds(anchor, viewport, desired);

            bounds.Size.Should().Be(desired);
            bounds.Top.Should().BeGreaterThanOrEqualTo(0).And.BeLessThan(anchor.Top);
            bounds.Bottom.Should().BeGreaterThan(anchor.Bottom).And.BeLessThanOrEqualTo(viewport.Height);
        }
    }
}
