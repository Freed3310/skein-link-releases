using SkeinLink.Platform.Windows;
using Xunit;

namespace SkeinLink.Integration.Tests;

public sealed class MicrophoneCableTests
{
    [Theory]
    [InlineData("2- VB-Audio Virtual Cable", "CABLE Input (2- VB-Audio Virtual Cable)", true, true)]
    [InlineData("2- VB-Audio Virtual Cable", "CABLE Output (2- VB-Audio Virtual Cable)", false, true)]
    [InlineData("2- VB-Audio Virtual Cable", "CABLE Output (3- VB-Audio Virtual Cable)", false, false)]
    [InlineData("VB-Audio Virtual Cable", "CABLE Input (VB-Audio Virtual Cable)", true, true)]
    [InlineData("VB-Audio Virtual Cable", "CABLE Output (VB-Audio Virtual Cable)", false, true)]
    [InlineData("VB-Audio Virtual Cable", "CABLE Output (VB-Audio Virtual Cable)", true, false)]
    [InlineData("VB-Audio Virtual Cable", "CABLE In 16ch (VB-Audio Virtual Cable)", true, false)]
    [InlineData("Realtek(R) Audio", "CABLE Input (VB-Audio Virtual Cable)", true, false)]
    [InlineData("AMD Audio Device", "Microphone Array (AMD Audio Device)", false, false)]
    public void OnlyTheStandardCablePairIsEligible(string driver, string name, bool render, bool expected)
    {
        Assert.Equal(expected, MicrophoneCable.Matches(driver, name, render));
    }
}
