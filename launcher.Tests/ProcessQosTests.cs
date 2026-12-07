using Xunit;

namespace GlazeLauncher.Tests;

public sealed class ProcessQosTests
{
    [Fact]
    public void FullSpeedTurnsPowerThrottlingOffForTheProcess()
    {
        string line = ProcessQos.FullSpeed();

        Assert.StartsWith("power throttling off", line);
        var state = ProcessQos.Current();
        Assert.Equal(1u, state.ControlMask);
        Assert.Equal(0u, state.StateMask);
    }
}
