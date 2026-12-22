using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Command.Tests.Support;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Util.Test.Attributes;
using ArturRios.Util.Test.Mock;

namespace ArturRios.Mosaic.Command.Tests.Sessions;

public class DeviceActivityTests
{
    private readonly SignInTestBed _bed = new();
    private readonly AsyncFakeRepository<Device, long> _devices = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DeviceActivity Activity(ArturRios.Data.Relational.Core.Interfaces.IAsyncRepository<Device, long>? devices = null) =>
        new(devices ?? _devices, _bed.Clock, _bed.Logger<DeviceActivity>());

    private async Task<Device> DeviceAsync(DateTimeOffset lastActiveAt)
    {
        var key = Enumerable.Repeat((byte)5, DeviceRegistration.PublicKeyLength).ToArray();
        var account = Account.Open(Guid.NewGuid(), lastActiveAt);
        var device = account.SignInDevice(
            new DeviceRegistration("Laptop", DevicePlatform.Linux, DeviceClient.App, DeviceKind.Full, key, key),
            new RenewalGrant([1], lastActiveAt.AddDays(30)), lastActiveAt);
        await _devices.CreateAsync(device, Token);

        return device;
    }

    [UnitFact]
    public async Task GivenADeviceLastActiveLongerAgoThanTheGranularity_WhenItIsActive_ThenItsLastActivityIsNow()
    {
        // Arrange
        var device = await DeviceAsync(SignInTestBed.Now - DeviceActivity.Granularity);

        // Act
        var recorded = await Activity().RecordAsync(device.Account.PublicId, device.PublicId, Token);

        // Assert
        Assert.True(recorded);
        Assert.Equal(SignInTestBed.Now, device.LastActiveAt);
    }

    [UnitFact]
    public async Task GivenADeviceActiveWithinTheGranularity_WhenItIsActiveAgain_ThenNothingIsWritten()
    {
        // Arrange: a device reconnecting in a loop writes once per granularity, not once per connection.
        var lastActiveAt = SignInTestBed.Now - DeviceActivity.Granularity + TimeSpan.FromSeconds(1);
        var device = await DeviceAsync(lastActiveAt);
        var counting = new FlakyUpdates<Device>(_devices, "unused", 0);

        // Act
        var recorded = await Activity(counting).RecordAsync(device.Account.PublicId, device.PublicId, Token);

        // Assert
        Assert.False(recorded);
        Assert.Equal(0, counting.Updates);
        Assert.Equal(lastActiveAt, device.LastActiveAt);
    }

    [UnitFact]
    public async Task GivenAnotherAccountsDevice_WhenActivityIsRecordedUnderTheWrongAccount_ThenNothingChanges()
    {
        // Arrange
        var device = await DeviceAsync(SignInTestBed.Now.AddDays(-1));

        // Act
        var recorded = await Activity().RecordAsync(Guid.NewGuid(), device.PublicId, Token);

        // Assert
        Assert.False(recorded);
        Assert.Equal(SignInTestBed.Now.AddDays(-1), device.LastActiveAt);
    }

    [UnitFact]
    public async Task GivenADeviceWhoseSessionEnded_WhenActivityIsRecorded_ThenNothingChanges()
    {
        // Arrange
        var device = await DeviceAsync(SignInTestBed.Now.AddDays(-1));
        device.Session.End(SignInTestBed.Now.AddHours(-1));

        // Act
        var recorded = await Activity().RecordAsync(device.Account.PublicId, device.PublicId, Token);

        // Assert
        Assert.False(recorded);
        Assert.Equal(SignInTestBed.Now.AddDays(-1), device.LastActiveAt);
    }

    [UnitFact]
    public async Task GivenTheWriteFails_WhenActivityIsRecorded_ThenItSaysSoWithoutThrowing()
    {
        // Arrange
        var device = await DeviceAsync(SignInTestBed.Now.AddDays(-1));
        var failing = new FlakyUpdates<Device>(_devices, "The database is down.", int.MaxValue);

        // Act
        var recorded = await Activity(failing).RecordAsync(device.Account.PublicId, device.PublicId, Token);

        // Assert
        Assert.False(recorded);
        Assert.Contains(_bed.Logs.Entries, entry => entry.ToString().Contains("last activity", StringComparison.Ordinal));
    }
}
