using LuciRift.SSH.Design;
using LuciRift.SSH.Models;

namespace LuciRift.SSH.Tests;

public sealed class ModelAndHumaniseTests
{
    [Fact]
    public void The_address_leaves_off_the_default_port()
    {
        Assert.Equal("root@10.0.0.1", new ServerRecord { Host = "10.0.0.1", Username = "root" }.Address);
        Assert.Equal("root@10.0.0.1:2222", new ServerRecord { Host = "10.0.0.1", Username = "root", Port = 2222 }.Address);
    }

    [Fact]
    public void A_server_without_a_name_is_shown_by_its_host() =>
        Assert.Equal("box.lan", new ServerRecord { Host = "box.lan" }.DisplayName);

    [Fact]
    public void Ago_is_coarse_and_says_never()
    {
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal("Never", Humanise.Ago(null, now));
        Assert.Equal("Just now", Humanise.Ago(now.AddSeconds(-10), now));
        Assert.Equal("5 min ago", Humanise.Ago(now.AddMinutes(-5), now));
        Assert.Equal("3 hr ago", Humanise.Ago(now.AddHours(-3), now));
        Assert.Equal("2 days ago", Humanise.Ago(now.AddDays(-2), now));
    }

    [Fact]
    public void Sizes_use_binary_units()
    {
        Assert.Equal("512 B", Humanise.Size(512));
        Assert.Equal((1.5).ToString("0.0") + " KB", Humanise.Size(1536));
        Assert.Equal((2.0).ToString("0.0") + " MB", Humanise.Size(2 * 1024 * 1024));
    }
}
