using SmartSolar.Modules.Installations;
using SmartSolar.Modules.IotMonitoring;
using SmartSolar.Tests.TestSupport;

namespace SmartSolar.Tests.Unit.IotMonitoring;

/// <summary>
/// Flow 5 monitoring reads (2026-12-14 unit-test expansion): who may read a project's monitoring and device, and the ONLINE / OFFLINE / NO_DATA /
/// UNASSIGNED / DISABLED connection status computed from the last reading and the configured timeout. Test names carry the scenario kind
/// (<c>_N_</c>, <c>_A_</c>, <c>_B_</c>). SQLite + fixed clock; data is SYNTHETIC.
/// </summary>
public sealed class MonitoringReadRulesTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task EnergyMonitoring_A_another_customers_or_an_unknown_project_is_not_found_and_staff_may_read_it()
    {
        await using var ctx = IotTestContext.Create();
        var b = await ctx.BoundAsync(await ctx.AdminAsync(), await ctx.ManagerAsync());
        var stranger = await ctx.UserAsync("Another customer");

        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await ctx.Monitoring().GetAsync(stranger, false, b.Project, None)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await ctx.Monitoring().GetAsync(b.Customer, false, Guid.NewGuid(), None)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await ctx.Monitoring().GetAsync(stranger, true, Guid.NewGuid(), None)).ErrorCode);
        var staff = await ctx.Monitoring().GetAsync(stranger, true, b.Project, None);   // staff read any project
        Assert.True(staff.Succeeded, staff.Message);
        Assert.Equal(b.Project, staff.Value!.ProjectId);
    }

    [Fact]
    public async Task GetProjectDevice_A_another_customers_project_is_not_found_and_a_project_without_a_device_has_no_binding()
    {
        await using var ctx = IotTestContext.Create();
        var b = await ctx.BoundAsync(await ctx.AdminAsync(), await ctx.ManagerAsync());
        var stranger = await ctx.UserAsync("Another customer");
        var unbound = await ctx.ProjectAsync(stranger);
        var telemetry = ctx.Telemetry();

        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await telemetry.GetProjectDeviceAsync(stranger, false, b.Project, None)).ErrorCode);
        Assert.Equal(InstallationErrorCodes.ProjectNotFound, (await telemetry.GetProjectDeviceAsync(b.Customer, false, unbound, None)).ErrorCode);
        Assert.Equal(IotErrorCodes.BindingNotFound, (await telemetry.GetProjectDeviceAsync(stranger, false, unbound, None)).ErrorCode);
        Assert.Equal(b.Code, (await telemetry.GetProjectDeviceAsync(stranger, true, b.Project, None)).Value!.DeviceId);
    }

    // ------------------------------------------------------------------ connection status (pure rule)

    private static IotDevice Device(string status = IotDeviceStatuses.Active) => new() { Id = Guid.NewGuid(), DeviceId = "ESP32-001", DisplayName = "Roof", Status = status };

    private static IotDeviceBinding Binding() => new() { Id = Guid.NewGuid(), Status = IotBindingStatuses.Active, BoundAt = Now.AddHours(-1) };

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 3, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ConnectionStatus_N_a_reading_within_the_timeout_is_online_and_an_older_one_offline()
    {
        var options = new IotMonitoringOptions();
        Assert.Equal(IotConnectionStatuses.Online, IotViewMapping.ConnectionStatus(Device(), Binding(), Now.AddSeconds(-5), Now, options));
        Assert.Equal(IotConnectionStatuses.Offline, IotViewMapping.ConnectionStatus(Device(), Binding(), Now.AddMinutes(-10), Now, options));
    }

    [Fact]
    public void ConnectionStatus_A_a_disabled_device_an_unbound_device_and_a_device_without_readings_are_never_online()
    {
        var options = new IotMonitoringOptions();
        Assert.Equal(IotConnectionStatuses.Disabled, IotViewMapping.ConnectionStatus(Device(IotDeviceStatuses.Disabled), Binding(), Now, Now, options));   // disabled wins
        Assert.Equal(IotConnectionStatuses.Unassigned, IotViewMapping.ConnectionStatus(Device(), null, Now, Now, options));
        Assert.Equal(IotConnectionStatuses.NoData, IotViewMapping.ConnectionStatus(Device(), Binding(), null, Now, options));
    }

    [Theory]
    [InlineData(30, 30, IotConnectionStatuses.Online)]    // B: exactly the timeout is still online
    [InlineData(30, 31, IotConnectionStatuses.Offline)]   // B: one second past the timeout is offline
    [InlineData(5, 5, IotConnectionStatuses.Online)]      // B: the smallest allowed timeout, at its edge
    [InlineData(5, 6, IotConnectionStatuses.Offline)]     // B: the smallest allowed timeout, one second past
    public void ConnectionStatus_B_the_offline_timeout_is_inclusive(int offlineAfterSeconds, int ageSeconds, string expected)
        => Assert.Equal(expected, IotViewMapping.ConnectionStatus(Device(), Binding(), Now.AddSeconds(-ageSeconds), Now,
            new IotMonitoringOptions { OfflineAfterSeconds = offlineAfterSeconds }));
}
