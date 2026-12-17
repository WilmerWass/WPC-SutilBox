using Wpc_SutilBox.Models;
using Wpc_SutilBox.ViewModels;
using Xunit;

namespace Wpc_SutilBox.Tests;

public sealed class StorageDriveCardTests
{
    [Theory]
    [InlineData(false, false, false, "#202B46", "#98A8C7")]
    [InlineData(true, false, false, "#202B46", "#98A8C7")]
    [InlineData(true, true, false, "#492733", "#FF9BA5")]
    [InlineData(true, true, true, "#173B35", "#42D5A2")]
    public void SmartBadgeColorsReflectAvailabilityAndHealth(
        bool hasDisk,
        bool smartStatusKnown,
        bool smartOk,
        string expectedBackground,
        string expectedForeground)
    {
        var disk = hasDisk
            ? new DiskHealthInfo { SmartStatusKnown = smartStatusKnown, SmartOk = smartOk }
            : null;
        var volume = new StorageVolumeInfo(@"C:\", "System", "NTFS", 100, 50);

        var card = new StorageDriveCard(volume, disk, isSystem: true, isSelected: false);

        Assert.Equal(expectedBackground, card.SmartBadgeBackground);
        Assert.Equal(expectedForeground, card.SmartBadgeForeground);
    }
}
