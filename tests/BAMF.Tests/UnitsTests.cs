using LanWatch.Services;

namespace BAMF.Tests;

/// <summary>
/// BAMF counts sizes in thousands: 1 kB is 1,000 bytes, 1 MB is 1,000 kB, 1 GB is 1,000 MB, the way a router, a Firewalla and a speed test do. Until
/// 2.65.0 it counted in 1,024s and still wrote "kB", so its figures ran 2 to 5% above the firewall's.
/// </summary>
public class UnitsTests
{
    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(999L, "999 B")]
    [InlineData(1_000L, "1 kB")]                  // not "1000 B": a thousand bytes is a kilobyte
    [InlineData(1_500L, "2 kB")]
    [InlineData(304L, "304 B")]
    [InlineData(1_000_000L, "1.0 MB")]
    [InlineData(4_200_000L, "4.2 MB")]            // was "4.0 MB" counted the old way
    [InlineData(150_000_000L, "150.0 MB")]
    [InlineData(999_000_000L, "999.0 MB")]
    [InlineData(1_000_000_000L, "1.00 GB")]
    [InlineData(2_500_000_000L, "2.50 GB")]
    public void A_size_is_written_in_thousands(long bytes, string text) => Assert.Equal(text, CountryNames.Bytes(bytes));

    [Fact]
    public void A_megabyte_for_a_limit_is_a_million_bytes_and_the_500_MB_thresholds_are_500_million()
    {
        Assert.Equal(1_000_000L, NetworkGear.MegaByte);
        Assert.Equal(1_000_000L, NetworkGear.UsualFloor);
        Assert.Equal(500_000_000L, FlowWatch.SpikeFloorBytes);
        Assert.Equal(500_000_000L, DiskHealth.MinFreeBytes);
    }
}
