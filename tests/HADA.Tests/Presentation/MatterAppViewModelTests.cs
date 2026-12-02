using HADA.Ipc;
using HADA.Presentation.ViewModels;

namespace HADA.Tests.Presentation;

public sealed class MatterAppViewModelTests
{
    private static MatterAppViewModel Shown(int vendorId, string label = "")
    {
        var app = new MatterAppViewModel("1", _ => Task.CompletedTask, () => true);
        app.Update(new MatterAppStatus(1, vendorId, label));
        return app;
    }

    [Fact]
    public void A_tuya_app_is_named_and_told_not_to_work_with_a_bridge()
    {
        var app = Shown(0x125D);

        Assert.Equal("Smart Life (Tuya)", app.Name);
        Assert.True(app.HasWarning);
    }

    [Theory]
    [InlineData(0x6006, "", "Google Home")]
    [InlineData(0x1349, "Home", "Apple Home (Home)")]
    public void Apps_that_support_bridges_are_shown_without_a_warning(int vendorId, string label, string name)
    {
        var app = Shown(vendorId, label);

        Assert.Equal(name, app.Name);
        Assert.False(app.HasWarning);
        Assert.Empty(app.Warning);
    }
}
