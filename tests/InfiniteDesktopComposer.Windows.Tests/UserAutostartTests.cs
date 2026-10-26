using InfiniteDesktopComposer.Diagnostics;
using InfiniteDesktopComposer.Infrastructure.Windows.Desktop;
using Microsoft.Win32;

namespace InfiniteDesktopComposer.Windows.Tests;

public sealed class UserAutostartTests
{
    [Fact]
    public void ConstructionReadAndDisableDoNotCreateMissingRegistryKey()
    {
        using var temp = new RegistryFixture();
        var service = new WindowsUserAutostartService(@"C:\App Folder\Composer.exe", Registry.CurrentUser, temp.Path);
        Assert.False(service.IsEnabled); Assert.False(service.HasRegistration); service.SetEnabled(false);
        using var absent = Registry.CurrentUser.OpenSubKey(temp.Path); Assert.Null(absent);
    }

    [Fact]
    public void ExplicitEnableQuotesExecutableAndDisablePreservesOtherValues()
    {
        using var temp = new RegistryFixture();
        var service = new WindowsUserAutostartService(@"C:\App Folder\Composer.exe", Registry.CurrentUser, temp.Path);
        service.SetEnabled(true); Assert.True(service.IsEnabled);
        using (var key = Registry.CurrentUser.OpenSubKey(temp.Path, true)!)
        {
            Assert.Equal("\"C:\\App Folder\\Composer.exe\"", key.GetValue("InfiniteDesktopComposer"));
            key.SetValue("AnotherApp", "preserve");
        }
        service.SetEnabled(false); Assert.False(service.IsEnabled);
        using var verify = Registry.CurrentUser.OpenSubKey(temp.Path)!;
        Assert.Equal("preserve", verify.GetValue("AnotherApp"));
        Assert.Null(verify.GetValue("InfiniteDesktopComposer"));
    }

    [Fact]
    public void WriteFailureIsReportedAndDoesNotClaimEnabled()
    {
        using var temp = new RegistryFixture();
        using (var create = Registry.CurrentUser.CreateSubKey(temp.Path)) { }
        using var readOnly = Registry.CurrentUser.OpenSubKey(temp.Path)!;
        var service = new WindowsUserAutostartService(@"C:\Apps\Composer.exe", readOnly, "Run");
        Assert.Throws<UnauthorizedAccessException>(() => service.SetEnabled(true));
        Assert.False(service.IsEnabled);
    }

    [Fact]
    public void ExplicitDisableAfterPortableMoveRemovesOnlyOwnedPreviousRegistration()
    {
        using var temp = new RegistryFixture();
        var previous = new WindowsUserAutostartService(@"C:\Old Folder\Composer.exe", Registry.CurrentUser, temp.Path);
        previous.SetEnabled(true);
        using (var key = Registry.CurrentUser.OpenSubKey(temp.Path, true)!)
            key.SetValue("AnotherApp", "preserve");
        var current = new WindowsUserAutostartService(@"C:\New Folder\Composer.exe", Registry.CurrentUser, temp.Path);
        Assert.False(current.IsEnabled);
        Assert.True(current.HasRegistration);

        DesktopSettingsCommit.ApplyAutostart(current, false);

        using var verify = Registry.CurrentUser.OpenSubKey(temp.Path)!;
        Assert.Null(verify.GetValue("InfiniteDesktopComposer"));
        Assert.False(current.HasRegistration);
        Assert.Equal("preserve", verify.GetValue("AnotherApp"));
    }

    [Theory]
    [InlineData("relative.exe")]
    [InlineData("C:\\Apps\\injected\".exe")]
    [InlineData("C:\\Apps\\line\n.exe")]
    public void InvalidExecutableIsRejected(string path) => Assert.Throws<ArgumentException>(() => new WindowsUserAutostartService(path));

    private sealed class RegistryFixture : IDisposable
    {
        public string Path { get; } = @"Software\InfiniteDesktopComposer.Tests\" + Guid.NewGuid().ToString("N");
        public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(Path, false);
    }
}
