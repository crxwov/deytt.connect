using DeyttConnect.Protocol;
using DeyttConnect.Windows.Service;
using Xunit;

namespace DeyttConnect.Protocol.Tests;

public sealed class LinuxParityTests
{
    [Fact]
    public void NativeCore_returns_platform_specific_library_candidates()
    {
        var winCandidates = NativeCore.GetNativeLibraryCandidates("/app", isWindows: true, isMacOs: false);
        Assert.Equal(Path.Combine("/app", "deytt_core.dll"), winCandidates[0]);
        Assert.Equal(Path.Combine("/app", "native", "win-x64", "deytt_core.dll"), winCandidates[1]);
        Assert.Equal(Path.Combine("/app", "runtimes", "win-x64", "native", "deytt_core.dll"), winCandidates[2]);

        var linuxCandidates = NativeCore.GetNativeLibraryCandidates("/app", isWindows: false, isMacOs: false);
        Assert.Equal(Path.Combine("/app", "libdeytt_core.so"), linuxCandidates[0]);
        Assert.Equal(Path.Combine("/app", "native", "linux-x64", "libdeytt_core.so"), linuxCandidates[1]);
        Assert.Equal(Path.Combine("/app", "runtimes", "linux-x64", "native", "libdeytt_core.so"), linuxCandidates[2]);
    }

    [Fact]
    public void Client_process_name_matches_platform_executable()
    {
        Assert.Equal("DeyttConnect.Windows.exe", TunnelProfileBuilder.GetClientProcessName(isWindows: true));
        Assert.Equal("DeyttConnect.Windows", TunnelProfileBuilder.GetClientProcessName(isWindows: false));
    }
}
