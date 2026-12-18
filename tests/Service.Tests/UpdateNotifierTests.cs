using System;
using System.Collections.Generic;
using PluginManager.Service.Catalog;
using PluginManager.Service.Updates;
using PluginManager.Service.Vspc;
using Xunit;

namespace PluginManager.Service.Tests;

public class UpdateNotifierTests
{
    private const string ReportBuilderId = "11111111111111111111111111111111";
    private const string OtherId = "22222222222222222222222222222222";

    private static CatalogPlugin Plugin(string id, string name, string? latest) => new(
        id, name.Replace(" ", string.Empty), name, "", "", "VeeamHub/x", "https://github.com/VeeamHub/x", null, null, 33261,
        Array.Empty<string>(), latest, Array.Empty<PluginRelease>(), null);

    private static string Dashed(string id) => Guid.ParseExact(id, "N").ToString("D");

    private static AvailableUpdate Update(string id, string name, string installed, string latest) => new(id, name, installed, latest);

    [Fact]
    public void FindUpdates_ListsOnlyInstalledPluginsWithANewerRelease()
    {
        var catalog = new[]
        {
            Plugin(ReportBuilderId, "Report Builder", "1.2.0"),
            Plugin(OtherId, "Other", "2.0.0"),
            Plugin("33333333333333333333333333333333", "Not Installed", "1.0.0"),
            Plugin("44444444444444444444444444444444", "No Releases", null),
        };
        var installed = new[]
        {
            new InstalledPluginInfo(Dashed(ReportBuilderId).ToUpperInvariant(), "Report Builder", "1.1.9"),
            new InstalledPluginInfo(Dashed(OtherId), "Other", "2.0.0"),
            new InstalledPluginInfo(Dashed("44444444444444444444444444444444"), "No Releases", "1.0.0"),
            new InstalledPluginInfo(Dashed("55555555555555555555555555555555"), "Not In Catalog", "1.0.0"),
        };

        var update = Assert.Single(UpdateNotifier.FindUpdates(catalog, installed));

        Assert.Equal(ReportBuilderId, update.PluginId);
        Assert.Equal("1.1.9", update.InstalledVersion);
        Assert.Equal("1.2.0", update.LatestVersion);
    }

    [Fact]
    public void FindUpdates_IgnoresInstalledVersionsNewerThanTheCatalog()
    {
        Assert.Empty(UpdateNotifier.FindUpdates(
            new[] { Plugin(ReportBuilderId, "Report Builder", "1.2.0") },
            new[] { new InstalledPluginInfo(Dashed(ReportBuilderId), null, "1.3.0-beta.1") }));
    }

    [Fact]
    public void Plan_NotifiesOncePerNewVersion()
    {
        var rb = Update(ReportBuilderId, "Report Builder", "1.1.9", "1.2.0");
        var state = new UpdateNotificationState { NotificationUid = "n1" };

        var (first, notify) = UpdateNotifier.Plan(state, new[] { rb });
        Assert.True(notify);
        Assert.Equal(new[] { rb.Key }, first.Notified);
        Assert.Equal("n1", first.NotificationUid);

        var (second, again) = UpdateNotifier.Plan(first, new[] { rb });
        Assert.False(again);
        Assert.Equal(new[] { rb.Key }, second.Notified);

        // A newer version of the same plugin is announced.
        var newer = Update(ReportBuilderId, "Report Builder", "1.1.9", "1.3.0");
        Assert.True(UpdateNotifier.Plan(second, new[] { newer }).Notify);
    }

    [Fact]
    public void Plan_ForgetsInstalledUpdates_SoTheyCanBeAnnouncedAgain()
    {
        var rb = Update(ReportBuilderId, "Report Builder", "1.1.9", "1.2.0");
        var other = Update(OtherId, "Other", "1.0.0", "2.0.0");
        var state = new UpdateNotificationState { Notified = new List<string> { rb.Key, other.Key } };

        // Report Builder was updated; nothing new appeared, so no notification.
        var (next, notify) = UpdateNotifier.Plan(state, new[] { other });
        Assert.False(notify);
        Assert.Equal(new[] { other.Key }, next.Notified);

        Assert.False(UpdateNotifier.Plan(next, Array.Empty<AvailableUpdate>()).Notify);
    }

    [Fact]
    public void Compose_DescribesOneOrSeveralUpdates()
    {
        var rb = Update(ReportBuilderId, "Report Builder", "1.1.9", "1.2.0");
        var other = Update(OtherId, "Other", "1.0.0", "2.0.0");

        var (title, content) = UpdateNotifier.Compose(new[] { rb });
        Assert.Equal("Plugin update available", title);
        Assert.Equal("Version 1.2.0 of Report Builder is available (installed: 1.1.9). To install it, open Plugin Manager.", content);

        (title, content) = UpdateNotifier.Compose(new[] { other, rb });
        Assert.Equal("Plugin updates available", title);
        Assert.Equal("Updates are available for 2 plugins: Other 2.0.0 (installed: 1.0.0), Report Builder 1.2.0 (installed: 1.1.9). To install them, open Plugin Manager.", content);
    }
}
