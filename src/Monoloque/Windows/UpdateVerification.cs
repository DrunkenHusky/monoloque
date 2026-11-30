using System.Text;

namespace Monoloque.Windows;

internal static class UpdateVerification
{
    internal static void Run()
    {
        var installed = new Version(0, 4, 2);
        Assert(ReleaseUpdate.TryStableVersion("0.5.0", out var version) &&
            ReleaseUpdate.IsNewer(version, installed, installedPreview: false));
        Assert(!ReleaseUpdate.IsNewer(new Version(0, 4, 1), installed, installedPreview: false) &&
            !ReleaseUpdate.IsNewer(installed, installed, installedPreview: false));
        Assert(ReleaseUpdate.IsNewer(installed, installed, installedPreview: true) &&
            !ReleaseUpdate.TryStableVersion("0.5.0-rc.1", out _) &&
            !ReleaseUpdate.TryStableVersion("0.05.0", out _) &&
            !ReleaseUpdate.TryStableVersion("0.5.0.0", out _));

        Assert(ReleaseUpdate.IsAssetDelivery(new Uri("https://release-assets.githubusercontent.com/package")));
        Assert(!ReleaseUpdate.IsAssetDelivery(new Uri("http://release-assets.githubusercontent.com/package")) &&
            !ReleaseUpdate.IsAssetDelivery(new Uri("https://release-assets.githubusercontent.com:444/package")) &&
            !ReleaseUpdate.IsAssetDelivery(new Uri("https://release-assets.githubusercontent.com.example/package")));

        const string asset = "Monoloque-0.5.0-win-x64-setup.exe";
        var hash = new string('f', 64);
        Assert(ReleaseUpdate.ParseChecksum(Encoding.ASCII.GetBytes($"{hash}  {asset}\r\n"), asset) == hash);
        try
        {
            ReleaseUpdate.ParseChecksum(Encoding.ASCII.GetBytes($"{hash}  other.exe\n"), asset);
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException("The update checksum accepted a different package name.");
    }

    private static void Assert(bool expected)
    {
        if (!expected)
            throw new InvalidOperationException("Update validation regression.");
    }
}
