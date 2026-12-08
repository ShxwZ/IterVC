using System.Text.Json;
using IterVC.Core.SteamVr;
using IterVC.Desktop.Services;
using IterVC.SteamVR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IterVC.Tests;

[TestClass]
public sealed class SteamVrIntegrationTests
{
    [TestMethod]
    public void ApplicationManifest_DescribesADashboardOverlayLaunchedWithTheSteamVrArgument()
    {
        const string executable = @"C:\Portable Apps\IterVC\IterVC.exe";
        const string actions = @"C:\Users\me\AppData\Roaming\IterVC\SteamVR\itervc_actions.json";

        using var document = JsonDocument.Parse(SteamVrManifestBuilder.BuildApplicationManifest(executable, actions));
        var application = document.RootElement.GetProperty("applications")[0];

        Assert.AreEqual("itervc.desktop", application.GetProperty("app_key").GetString());
        Assert.AreEqual("binary", application.GetProperty("launch_type").GetString());
        Assert.AreEqual(executable, application.GetProperty("binary_path_windows").GetString());
        Assert.AreEqual(AppLaunchOptions.SteamVrArgument, application.GetProperty("arguments").GetString());
        Assert.IsTrue(application.GetProperty("is_dashboard_overlay").GetBoolean());
        Assert.AreEqual(actions, application.GetProperty("action_manifest_path").GetString());
        Assert.AreEqual("IterVC", application.GetProperty("strings").GetProperty("en_us").GetProperty("name").GetString());
        Assert.AreEqual("IterVC", application.GetProperty("strings").GetProperty("es_es").GetProperty("name").GetString());
    }

    [TestMethod]
    public void ActionManifest_DeclaresTheThreeTogglesAndTheHapticOutput()
    {
        using var document = JsonDocument.Parse(SteamVrManifestBuilder.BuildActionManifest());
        var root = document.RootElement;
        var actions = root.GetProperty("actions").EnumerateArray()
            .ToDictionary(action => action.GetProperty("name").GetString()!, action => action.GetProperty("type").GetString());

        Assert.AreEqual("boolean", actions["/actions/itervc/in/toggle_microphone"]);
        Assert.AreEqual("boolean", actions["/actions/itervc/in/toggle_routing"]);
        Assert.AreEqual("boolean", actions["/actions/itervc/in/toggle_applications_mute"]);
        Assert.AreEqual("vibration", actions["/actions/itervc/out/haptic"]);
        Assert.AreEqual("/actions/itervc", root.GetProperty("action_sets")[0].GetProperty("name").GetString());

        var languages = root.GetProperty("localization").EnumerateArray()
            .Select(entry => entry.GetProperty("language_tag").GetString()).ToArray();
        CollectionAssert.AreEquivalent(new[] { "en_US", "es_ES" }, languages);

        var bindings = root.GetProperty("default_bindings").EnumerateArray()
            .Select(binding => binding.GetProperty("controller_type").GetString()).ToArray();
        CollectionAssert.Contains(bindings, "knuckles");
        CollectionAssert.Contains(bindings, "oculus_touch");
    }

    [TestMethod]
    public void DefaultBinding_BindsNoButtonSoGamesKeepTheirControls()
    {
        using var document = JsonDocument.Parse(SteamVrManifestBuilder.BuildDefaultBinding("knuckles"));
        var set = document.RootElement.GetProperty("bindings").GetProperty("/actions/itervc");

        Assert.AreEqual(0, set.GetProperty("sources").GetArrayLength());
        Assert.AreEqual(2, set.GetProperty("haptics").GetArrayLength());
        Assert.AreEqual("knuckles", document.RootElement.GetProperty("controller_type").GetString());
    }

    [TestMethod]
    public void ManifestWriter_WritesEveryFileAndOnlyRewritesChangedContent()
    {
        var folder = Path.Combine(Path.GetTempPath(), "IterVC.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var manifestPath = SteamVrManifestWriter.WriteAll(folder, @"C:\IterVC\IterVC.exe");

            Assert.IsTrue(File.Exists(manifestPath));
            Assert.IsTrue(File.Exists(SteamVrManifestWriter.ActionManifestPath(folder)));
            Assert.IsTrue(File.Exists(Path.Combine(folder, "itervc_bindings_knuckles.json")));
            Assert.IsFalse(SteamVrManifestWriter.WriteIfChanged(manifestPath, File.ReadAllText(manifestPath)));

            SteamVrManifestWriter.WriteAll(folder, @"D:\Moved\IterVC.exe");
            StringAssert.Contains(File.ReadAllText(manifestPath), @"D:\\Moved\\IterVC.exe");
            Assert.AreEqual(0, Directory.GetFiles(folder, "*.tmp").Length);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [TestMethod]
    public void PointerMapping_FlipsTheGlYAxisAndClampsToThePanel()
    {
        Assert.AreEqual((100d, 540d), SteamVrPointerMapping.ToPanel(100, 100, 1024, 640));
        Assert.AreEqual((0d, 640d), SteamVrPointerMapping.ToPanel(-5, -5, 1024, 640));
        Assert.AreEqual((1024d, 0d), SteamVrPointerMapping.ToPanel(2000, 900, 1024, 640));

        var pointer = SteamVrPointerMapping.Create(SteamVrPointerKind.Down, 10, 630, 1024, 640);
        Assert.AreEqual(new SteamVrPointerEvent(SteamVrPointerKind.Down, 10, 10), pointer);
    }

    [TestMethod]
    public void ReconnectGate_WaitsForTheServerThatAskedToQuitToExit()
    {
        var gate = new SteamVrReconnectGate();
        Assert.IsFalse(gate.CanConnect(null));
        Assert.IsTrue(gate.CanConnect(42));

        gate.MarkQuit(42);
        Assert.IsFalse(gate.CanConnect(42), "The shutting-down server must not be reused.");
        Assert.IsTrue(gate.CanConnect(77), "A new SteamVR server may be used right away.");

        gate.MarkQuit(77);
        Assert.IsFalse(gate.CanConnect(null));
        Assert.IsTrue(gate.CanConnect(77), "Once the server exited, the quit is forgotten.");
    }

    [TestMethod]
    public void PixelSwizzle_SwapsRedAndBlue()
    {
        var bgra = new byte[] { 1, 2, 3, 4, 10, 20, 30, 40 };
        var rgba = new byte[8];

        PixelSwizzle.BgraToRgba(bgra, rgba);

        CollectionAssert.AreEqual(new byte[] { 3, 2, 1, 4, 30, 20, 10, 40 }, rgba);
    }

    [TestMethod]
    public async Task Service_WithoutSteamVr_WaitsAndNeverConnects()
    {
        var lookups = 0;
        using var service = new SteamVrService(
            new SteamVrHostPaths(@"C:\IterVC\IterVC.exe", Path.GetTempPath(), null),
            NullLogger<SteamVrService>.Instance,
            () => { Interlocked.Increment(ref lookups); return null; });
        Assert.AreEqual(SteamVrConnectionState.Disabled, service.State);

        service.Configure(new SteamVrServiceConfiguration { Monitor = true, DashboardPanel = true });
        await WaitForAsync(() => service.State == SteamVrConnectionState.WaitingForSteamVr);
        // The state is announced just before the first lookup, so wait for the lookup itself.
        await WaitForAsync(() => Volatile.Read(ref lookups) > 0);
        Assert.AreEqual(SteamVrConnectionState.WaitingForSteamVr, service.State);

        service.Configure(SteamVrServiceConfiguration.Off);
        await WaitForAsync(() => service.State == SteamVrConnectionState.Disabled);
    }

    [TestMethod]
    public void Service_IgnoresCallsBeforeConfigurationAndAfterDisposal()
    {
        var service = new SteamVrService(new SteamVrHostPaths("IterVC.exe", Path.GetTempPath(), null),
            NullLogger<SteamVrService>.Instance, () => null);
        service.SubmitPanelFrame(new byte[16], 2, 2);
        service.PulseHaptics();
        service.Dispose();

        service.SubmitPanelFrame(new byte[16], 2, 2);
        service.PulseHaptics();
        service.Dispose();
        Assert.ThrowsException<ObjectDisposedException>(() => service.Configure(SteamVrServiceConfiguration.Off));
    }

    [TestMethod]
    public void LaunchOptions_SteamVrLaunchStaysHiddenAndDoesNotActivateTheRunningInstance()
    {
        var steamVr = AppLaunchOptions.Parse(["--SteamVR"]);
        Assert.IsTrue(steamVr.IsSteamVrLaunch);
        Assert.IsFalse(steamVr.IsWindowsStartup);
        Assert.IsFalse(steamVr.ShouldShowWindowAfterStartup(hiddenStartupPreference: false));
        Assert.IsFalse(steamVr.ShouldActivatePrimaryInstance);

        var manual = AppLaunchOptions.Parse([]);
        Assert.IsTrue(manual.ShouldShowWindowAfterStartup(hiddenStartupPreference: true));
        Assert.IsTrue(manual.ShouldActivatePrimaryInstance);

        var windowsStartup = AppLaunchOptions.Parse(["--windows-startup"]);
        Assert.IsFalse(windowsStartup.ShouldShowWindowAfterStartup(hiddenStartupPreference: true));
        Assert.IsTrue(windowsStartup.ShouldShowWindowAfterStartup(hiddenStartupPreference: false));
        Assert.IsFalse(windowsStartup.ShouldActivatePrimaryInstance);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Condition not reached in time.");
            await Task.Delay(10);
        }
    }
}
