using WolfEQ.Models;
using WolfEQ.Services;
using Xunit;

namespace WolfEQ.Tests;

public sealed class SelectedModelGuardTests
{
    private const string K13Path = @"\\?\hid#vid_2972&pid_0120&mi_03&col01#9&1&0&0000#{4d1e55b2}";
    private const string K13OtherPath = @"\\?\hid#vid_2972&pid_0120&mi_03&col01#9&2&0&0000#{4d1e55b2}";
    private const string K15Audio = @"USB\VID_2972&PID_0106\ABC123";
    private const string K15Serial = @"USB\VID_2972&PID_0106&MI_03\SERIAL";
    private const string K15Hid = @"\\?\hid#vid_2972&pid_0106&mi_03&col01#9&1&0&0000#{4d1e55b2}";
    private const string Ka15Uac1 = @"\\?\hid#vid_2972&pid_0103&mi_03#9&1&0&0000#{4d1e55b2}";
    private const string Ka15Uac2 = @"\\?\hid#vid_2972&pid_0104&mi_03#9&2&0&0000#{4d1e55b2}";

    private static HidDeviceCandidate Candidate(string path, ushort pid)
        => new(path, 0x2972, pid, 0x0115, 3, "FiiO", null, null, 1, 0, 33, 33, 0, null);

    private static HidDetectionResult Found(FiioDeviceProfile profile, HidDeviceCandidate candidate) => new(1, [candidate], profile, candidate);

    [Fact]
    public void StopsWhenAnotherModelIsConnectedEveryTime()
    {
        var service = new FiioK13DeviceService { SelectedDevicePath = K13Path, SelectedProfile = FiioDeviceProfiles.K15 };
        var detection = Found(FiioDeviceProfiles.K13R2R, Candidate(K13Path, 0x0120));

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var error = Assert.Throws<InvalidOperationException>(() => service.SelectCandidateFor(service.SelectedProfile, detection));
            Assert.Contains("FiiO K15 is selected, but FiiO K13 R2R is connected", error.Message);
        }

        Assert.Same(FiioDeviceProfiles.K15, service.SelectedProfile);
    }

    [Fact]
    public async Task DetectionNeverChangesTheSelectedModel()
    {
        // Whatever is plugged into this PC. The scan only reads USB details.
        var service = new FiioK13DeviceService { SelectedProfile = FiioDeviceProfiles.Btr17 };

        await service.DetectUsbAsync();

        Assert.Same(FiioDeviceProfiles.Btr17, service.SelectedProfile);
    }

    [Fact]
    public void FindsTheSelectedModel()
    {
        var service = new FiioK13DeviceService { SelectedDevicePath = K13Path, SelectedProfile = FiioDeviceProfiles.K13R2R };

        Assert.Equal(K13Path, service.SelectCandidateFor(FiioDeviceProfiles.K13R2R, Found(FiioDeviceProfiles.K13R2R, Candidate(K13Path, 0x0120)))?.DevicePath);
    }

    [Theory]
    [InlineData(K13Path, K13OtherPath, false)] // could be a second K13
    [InlineData(Ka15Uac1, Ka15Uac2, true)]
    [InlineData(K15Serial, K15Audio, true)]
    [InlineData(K15Hid, K15Serial, true)]
    [InlineData(K15Audio, K13Path, false)]
    public void FollowsAUnitOnlyAcrossItsOwnModes(string saved, string pluggedIn, bool follows)
        => Assert.Equal(follows, DeviceBindingSettings.IsSameUnitInAnotherMode(saved, pluggedIn));

    [Fact]
    public void ASecondIdenticalUnitIsNotUsed()
    {
        var service = new FiioK13DeviceService { SelectedDevicePath = K13Path, SelectedProfile = FiioDeviceProfiles.K13R2R };

        Assert.Null(service.SelectCandidateFor(FiioDeviceProfiles.K13R2R, new(1, [Candidate(K13OtherPath, 0x0120)])));
    }

    [Fact]
    public void ADamagedLengthByteDoesNotSwallowTheNextReply()
    {
        byte[] good = [0xBB, 0x0B, 0, 0, 0x18, 1, 10, 0, 0xEE];
        var received = new List<byte>([0xBB, 0x0B, 0, 0, 0x18, 0xFF, .. good]);

        Assert.Equal(good, FiioK13DeviceService.TakeFiioFrame(received));
    }
}
