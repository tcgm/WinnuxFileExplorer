using FileSurfer.Core.Models;
using FileSurfer.Core.ViewModels;

namespace Tests.Core;

public class UnixPermissionsTests
{
    [Theory]
    [InlineData("rwxr-xr-x", "755")]
    [InlineData("rw-r-----", "640")]
    [InlineData("---------", "000")]
    [InlineData("rwxrwxrwx", "777")]
    public void Parses_and_formats(string rwx, string octal)
    {
        UnixPermissions p = UnixPermissions.Parse(rwx);

        Assert.Equal(octal, p.Octal);
        Assert.Equal(rwx, p.ToString());
    }

    [Fact]
    public void Toggles_single_bits()
    {
        UnixPermissions p = UnixPermissions.Parse("rw-r--r--");

        Assert.True(p.Has(0, 1));
        Assert.False(p.Has(0, 2));
        Assert.Equal("rwxr--r--", p.With(0, 2, true).ToString());
        Assert.Equal("rw----r--", p.With(1, 0, false).ToString());
    }

    [Fact]
    public void Applying_keeps_setuid_setgid_and_sticky()
    {
        const int setuidSetgidSticky = 0b111 << 9;
        int mode = setuidSetgidSticky | 0b111_101_101; // rwsr-sr-t

        int result = UnixPermissions.Parse("rwx------").ApplyTo(mode);

        Assert.Equal(setuidSetgidSticky | 0b111_000_000, result);
    }

    [Fact]
    public void Rejects_malformed_strings() =>
        Assert.Throws<FormatException>(() => UnixPermissions.Parse("rwx"));

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1023, "1,023 bytes")]
    [InlineData(1536, "1.5 KB (1,536 bytes)")]
    [InlineData(1_234_567, "1.18 MB (1,234,567 bytes)")]
    [InlineData(52_428_800, "50 MB (52,428,800 bytes)")]
    public void Sizes_read_like_the_property_sheet(long bytes, string expected)
    {
        System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, PropertiesWindowViewModel.FormatSize(bytes));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
}

public class DriveSizeFormatTests
{
    [Theory]
    [InlineData(1_000_000_000_000L, "931 GB")]
    [InlineData(2_000_000_000_000L, "1.82 TB")]
    [InlineData(16_000_000_000L, "14.9 GB")]
    [InlineData(500L, "500 bytes")]
    public void Drive_sizes_read_like_This_PC(long bytes, string expected)
    {
        System.Globalization.CultureInfo previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, FileSurfer.Core.ViewModels.FileSystemEntryViewModel.FormatDriveBytes(bytes));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
}
