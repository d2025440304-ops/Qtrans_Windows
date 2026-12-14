using QuickTranslate.App.Core.Models;
using QuickTranslate.App.Core.Policies;
using Xunit;

namespace QuickTranslate.App.Tests;

public sealed class HotkeyConflictControllerTests
{
    [Fact]
    public void Start_RegistersSuccessfullyAndClearsError()
    {
        var manager = new MockGlobalHotkeyManager();
        using var controller = new HotkeyConflictController(manager);

        controller.Start(HotkeyConfig.Default);

        Assert.True(manager.IsRegistered);
        Assert.Equal(HotkeyConfig.Default, manager.RegisteredConfig);
        Assert.Equal(HotkeyConfig.Default, controller.ActiveHotkey);
        Assert.Null(controller.HotkeyError);
        Assert.False(controller.IsRetrying);
    }

    [Fact]
    public async Task ConflictOnStart_RetriesAndRecoversWhenAvailable()
    {
        var allow = false;
        var manager = new MockGlobalHotkeyManager
        {
            RegisterPredicate = _ => allow,
        };
        using var controller = new HotkeyConflictController(
            manager,
            retryInterval: TimeSpan.FromMilliseconds(20));

        controller.Start(HotkeyConfig.Default);

        Assert.False(manager.IsRegistered);
        Assert.NotNull(controller.HotkeyError);
        Assert.True(controller.IsRetrying);

        allow = true;
        await AsyncTestWait.WaitUntilAsync(() => manager.IsRegistered && controller.HotkeyError is null);

        Assert.Equal(HotkeyConfig.Default, controller.ActiveHotkey);
        Assert.False(controller.IsRetrying);
    }

    [Fact]
    public void SuspendAndResume_PreservesActiveHotkey()
    {
        var manager = new MockGlobalHotkeyManager();
        using var controller = new HotkeyConflictController(manager);
        controller.Start(HotkeyConfig.Default);

        controller.SuspendForRecording();
        Assert.True(controller.IsSuspended);
        Assert.False(manager.IsRegistered);

        controller.ResumeAfterRecording();
        Assert.False(controller.IsSuspended);
        Assert.True(manager.IsRegistered);
        Assert.Equal(HotkeyConfig.Default, manager.RegisteredConfig);
    }

    [Fact]
    public void UpdateHotkey_FailureAfterSuspend_RestoresOldHotkeyAndReportsError()
    {
        var custom = new HotkeyConfig(0x51, HotkeyConfig.ModControl | HotkeyConfig.ModShift);
        var manager = new MockGlobalHotkeyManager
        {
            RegisterPredicate = cfg => cfg != custom,
        };

        HotkeyConfig? persisted = null;
        using var controller = new HotkeyConflictController(
            manager,
            HotkeyConfig.Default,
            cfg => persisted = cfg);

        controller.Start();
        controller.SuspendForRecording();

        var updated = controller.UpdateHotkey(custom);

        Assert.False(updated);
        Assert.Null(persisted);
        Assert.NotNull(controller.HotkeyError);
        Assert.True(manager.IsRegistered);
        Assert.Equal(HotkeyConfig.Default, manager.RegisteredConfig);
        Assert.Equal(HotkeyConfig.Default, controller.ActiveHotkey);
    }

    [Fact]
    public void UpdateHotkey_SuccessAndResetToDefault_PersistsChanges()
    {
        var custom = new HotkeyConfig(0x51, HotkeyConfig.ModControl | HotkeyConfig.ModShift);
        var manager = new MockGlobalHotkeyManager();
        HotkeyConfig? persisted = null;

        using var controller = new HotkeyConflictController(
            manager,
            HotkeyConfig.Default,
            cfg => persisted = cfg);

        controller.Start();
        Assert.True(controller.UpdateHotkey(custom));
        Assert.Equal(custom, persisted);
        Assert.Equal(custom, controller.ActiveHotkey);
        Assert.Equal(custom, manager.RegisteredConfig);

        Assert.True(controller.ResetToDefault());
        Assert.Equal(HotkeyConfig.Default, persisted);
        Assert.Equal(HotkeyConfig.Default, controller.ActiveHotkey);
        Assert.Equal(HotkeyConfig.Default, manager.RegisteredConfig);
    }
}
