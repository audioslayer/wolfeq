using WolfEQ.Models;
using WolfEQ.Services;
using Xunit;

namespace WolfEQ.Tests;

public sealed class SelectedModelGuardTests
{
    private const string Path = @"\\?\hid#vid_2972&pid_0120&mi_03&col01#9&1&0&0000#{4d1e55b2}";

    private static readonly HidDetectionResult K13Found = new(1,
        [new HidDeviceCandidate(Path, 0x2972, 0x0120, 0x0115, 3, "FiiO", "FIIO K13 R2R", null, 1, 0, 33, 33, 0, null)]);

    [Fact]
    public void StopsWhenAnotherModelIsConnected()
    {
        // Detection has already switched the service to the K13 that is plugged in.
        var service = new FiioK13DeviceService { SelectedDevicePath = Path, SelectedProfile = FiioDeviceProfiles.K13R2R };

        var error = Assert.Throws<InvalidOperationException>(() => service.SelectCandidateFor(FiioDeviceProfiles.K15, K13Found));

        Assert.Contains("FiiO K15 is selected, but FiiO K13 R2R is connected", error.Message);
        Assert.Same(FiioDeviceProfiles.K15, service.SelectedProfile);
    }

    [Fact]
    public void FindsTheSelectedModel()
    {
        var service = new FiioK13DeviceService { SelectedDevicePath = Path, SelectedProfile = FiioDeviceProfiles.K13R2R };

        Assert.Equal(Path, service.SelectCandidateFor(FiioDeviceProfiles.K13R2R, K13Found)?.DevicePath);
    }
}
