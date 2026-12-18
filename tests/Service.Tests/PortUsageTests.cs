using System;
using PluginManager.Service.Packages;
using Xunit;

namespace PluginManager.Service.Tests;

public class PortUsageTests
{
    private const string Deploy = @"C:\ProgramData\Veeam\Veeam Availability Console\PluginLibrary\deploy";

    private static PortUsage With(params PortListener[] listeners) => new(_ => listeners, ownProcessId: 100);

    [Fact]
    public void FreePortHasNoConflict()
    {
        Assert.Null(With().FindConflict(33261, "ReportBuilder"));
    }

    [Fact]
    public void AnotherPluginOnThePortIsAConflict()
    {
        var conflict = With(new PortListener(6996, "CertificateManager.Service", $@"{Deploy}\certificatemanager\0.6.28\CertificateManager.Service.exe"))
            .FindConflict(33271, "PluginManager");

        Assert.NotNull(conflict);
        Assert.Contains("port 33271", conflict);
        Assert.Contains("certificatemanager 0.6.28", conflict);
        Assert.Contains("process 6996", conflict);
    }

    [Fact]
    public void SamePluginOnThePortIsAnUpdate()
    {
        Assert.Null(With(new PortListener(7000, "ReportBuilder.Service", $@"{Deploy}\reportbuilder\1.0.36\ReportBuilder.Service.exe"))
            .FindConflict(33261, "ReportBuilder"));
    }

    [Fact]
    public void PluginManagerItselfIsNotAConflict()
    {
        Assert.Null(With(new PortListener(100, "PluginManager.Service", null)).FindConflict(34051, "PluginManager"));
    }

    [Fact]
    public void UnidentifiedProgramIsAConflict()
    {
        var conflict = With(new PortListener(4, "System", null)).FindConflict(33261, "ReportBuilder");

        Assert.NotNull(conflict);
        Assert.Contains("System, process 4", conflict);
    }

    [Fact]
    public void OtherProgramIsNamedByPath()
    {
        var conflict = With(new PortListener(812, "nginx", @"C:\nginx\nginx.exe")).FindConflict(33261, "ReportBuilder");

        Assert.Contains(@"C:\nginx\nginx.exe (nginx, process 812)", conflict);
    }

    [Fact]
    public void WhereListenersCantBeReadNothingIsBlocked()
    {
        Assert.Null(new PortUsage(_ => null, 100).FindConflict(33261, "ReportBuilder"));
        Assert.Null(new PortUsage(_ => throw new InvalidOperationException("no access"), 100).FindConflict(33261, "ReportBuilder"));
    }

    [Theory]
    [InlineData(@"C:\ProgramData\Veeam\Veeam Availability Console\PluginLibrary\deploy\reportbuilder\1.0.36\ReportBuilder.Service.exe", "reportbuilder")]
    [InlineData(@"C:\Tools\deploy\x\1\y.exe", null)]
    [InlineData(@"C:\ProgramData\Veeam\PluginLibrary\deploy\reportbuilder", null)]
    [InlineData(null, null)]
    public void DeployFolderIsReadFromVspcPluginPaths(string? path, string? expected)
    {
        Assert.Equal(expected, PortUsage.DeployFolder(path)?.Package);
    }
}
