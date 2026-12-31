using OddSnap.Services;
using Xunit;

namespace OddSnap.Tests;

public sealed class CaptureFocusClassifierTests
{
    [Theory]
    [InlineData("explorer", "TopLevelWindowForOverflowXamlIsland", false)]
    [InlineData("explorer.exe", "NotifyIconOverflowWindow", false)]
    [InlineData("explorer", "MultitaskingViewFrame", false)]
    [InlineData("explorer", "TaskSwitcherWnd", false)]
    [InlineData("explorer", "XamlExplorerHostIslandWindow", false)]
    [InlineData("explorer", "Shell_TrayWnd", false)]
    [InlineData("explorer", "Shell_SecondaryTrayWnd", false)]
    [InlineData("explorer", "Progman", false)]
    [InlineData("explorer", "WorkerW", false)]
    [InlineData("explorer", "FutureShellSurface", false)]
    [InlineData("explorer", "CabinetWClass", true)]
    [InlineData("explorer", "ExploreWClass", true)]
    [InlineData("EXPLORER.EXE", "CabinetWClass", true)]
    [InlineData("notepad", "Notepad", true)]
    [InlineData("ordinary-app", "ApplicationFrameWindow", true)]
    [InlineData("StartMenuExperienceHost", "Windows.UI.Core.CoreWindow", false)]
    [InlineData("SearchHost.exe", "Windows.UI.Core.CoreWindow", false)]
    [InlineData("SearchApp", "ApplicationFrameWindow", false)]
    [InlineData("ShellExperienceHost", "Windows.UI.Core.CoreWindow", false)]
    public void ShellSurfacesDoNotReplaceApplications(string process, string windowClass, bool eligible)
    {
        Assert.Equal(eligible, CaptureFocusClassifier.IsApplicationWindow(process, windowClass, true, false, false));
    }

    [Theory]
    [InlineData("explorer", "CabinetWClass", false, false, false)]
    [InlineData("explorer", "CabinetWClass", true, true, false)]
    [InlineData("explorer", "ExploreWClass", true, false, true)]
    [InlineData("notepad", "Notepad", false, false, false)]
    [InlineData("notepad", "Notepad", true, true, false)]
    [InlineData("notepad", "Notepad", true, false, true)]
    [InlineData("notepad", "Notepad", true, true, true)]
    public void UnavailableApplicationsAreNotEligible(string process, string windowClass,
        bool visible, bool minimized, bool cloaked)
    {
        Assert.False(CaptureFocusClassifier.IsApplicationWindow(process, windowClass, visible, minimized, cloaked));
    }
}
