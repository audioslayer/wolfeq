using Xunit;
using WolfEQ.Models;
using WolfEQ.Services;

namespace WolfEQ.Tests;

public sealed class FiioSerialTests
{
    [Fact]
    public void K15_IsFoundByUsbIdAndUsesTheSerialPort()
    {
        var profile = FiioDeviceProfiles.Match(0x0106, "FIIO K15", 3);
        Assert.Same(FiioDeviceProfiles.K15, profile);
        Assert.True(profile!.UsesFiioSerial);
        Assert.False(profile.UsesDspSerial);
        Assert.False(profile.SupportsLiveEqWrites);
    }

    [Fact]
    public void Report_IsTrimmedToItsFrame()
    {
        byte[] report = [0x07, 0xBB, 0x0B, 0, 0, 0x15, 1, 3, 0, 0xEE, 0, 0, 0];
        Assert.Equal(report[1..10], FiioK13DeviceService.FiioFrameFromReport(report));
    }

    [Fact]
    public void Reply_IsTakenOnceComplete_SkippingNoise()
    {
        List<byte> received = [0x00, 0x42, 0xBB, 0x0B, 0, 0, 0x16, 1, 0xA0];
        Assert.Null(FiioK13DeviceService.TakeFiioFrame(received));
        received.AddRange([0, 0xEE]);
        Assert.Equal(new byte[] { 0xBB, 0x0B, 0, 0, 0x16, 1, 0xA0, 0, 0xEE }, FiioK13DeviceService.TakeFiioFrame(received));
        Assert.Empty(received);
    }
}
