using Scrinium.Core.Platform;
using Xunit;
using Supply = Scrinium.Core.Platform.PowerSource.Supply;

public sealed class PowerSourceTests
{
    [Fact]
    public void ALaptopOnItsChargerIsOnTheMains() =>
        Assert.False(PowerSource.FromLinuxSupplies(new[] { new Supply("Mains", Online: "1"), new Supply("Battery", Status: "Charging") }));

    [Fact]
    public void ALaptopUnpluggedIsOnTheBattery() =>
        Assert.True(PowerSource.FromLinuxSupplies(new[] { new Supply("Mains", Online: "0"), new Supply("Battery", Status: "Discharging") }));

    [Fact]
    public void AFullBatteryWithTheChargerOutIsStillTheBattery() =>
        Assert.True(PowerSource.FromLinuxSupplies(new[] { new Supply("Mains", Online: "0"), new Supply("Battery", Status: "Not charging") }));

    [Fact]
    public void AChargerOnUsbCCounts() =>
        Assert.False(PowerSource.FromLinuxSupplies(new[] { new Supply("Mains", Online: "0"), new Supply("USB_C", Online: "1"), new Supply("Battery", Status: "Full") }));

    [Fact]
    public void TheBatteryOfAMouseIsNotTheComputers() =>
        Assert.Null(PowerSource.FromLinuxSupplies(new[] { new Supply("Battery", Status: "Discharging", Scope: "Device") }));

    [Fact]
    public void ADesktopSaysNothing() => Assert.Null(PowerSource.FromLinuxSupplies(new Supply[0]));

    [Theory]
    [InlineData("AC Power", false)]
    [InlineData("Battery Power", true)]
    [InlineData("UPS Power", true)]
    [InlineData("", null)]
    public void TheMacSaysWhichSourceProvidesThePower(string source, bool? battery) => Assert.Equal(battery, PowerSource.FromMacSource(source));
}
