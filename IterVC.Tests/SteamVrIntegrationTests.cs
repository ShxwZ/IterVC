using System.Numerics;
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
            new SteamVrHostPaths(@"C:\IterVC\IterVC.exe", Path.GetTempPath()),
            NullLogger<SteamVrService>.Instance,
            () => { Interlocked.Increment(ref lookups); return null; });
        Assert.AreEqual(SteamVrConnectionState.Disabled, service.State);

        service.Configure(new SteamVrServiceConfiguration { Monitor = true, WristMenu = true });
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
        var service = new SteamVrService(new SteamVrHostPaths("IterVC.exe", Path.GetTempPath()),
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

    [DataTestMethod]
    [DataRow(SteamVrHand.Left, -1f)]
    [DataRow(SteamVrHand.Right, 1f)]
    public void WristMenu_SitsOnTheBackOfTheWristLikeAWatch(SteamVrHand hand, float outerSide)
    {
        var local = WristMenuGeometry.LocalTransform(hand);
        var identity = new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 };

        var (position, normal) = WristMenuGeometry.MenuPose(identity, local);

        Assert.IsTrue(normal.X * outerSide > 0.99f, "The menu faces the outer side, the back of the hand.");
        Assert.IsTrue(position.Z > 0.05f, "The menu sits behind the controller head, on the wrist.");
        Assert.IsTrue(position.X * outerSide > 0f, "The menu sits on the outer side of the hand.");

        // Top edge away from the user (the thumb side points to the chest), text running towards the fingers.
        Assert.IsTrue(WristMenuGeometry.TransformDirection(local, Vector3.UnitY).Y < -0.99f);
        Assert.IsTrue(WristMenuGeometry.TransformDirection(local, Vector3.UnitX).Z * outerSide < -0.99f
                      || WristMenuGeometry.TransformDirection(local, Vector3.UnitX).Z * outerSide > 0.99f);
    }

    [TestMethod]
    public void WristMenu_FacesTheEyesInTheCheckTheWatchPose()
    {
        // Left controller held palm down across the chest: back of the hand (-X) up, thumb (+Y) towards the
        // user (+Z in OpenVR world space), fingers (-Z) pointing to the right. Columns map controller axes.
        var controller = new float[]
        {
            0, 0, -1, 0.1f,
            -1, 0, 0, 1.2f,
            0, 1, 0, -0.3f
        };
        var head = new Vector3(0, 1.6f, 0);
        var (position, normal) = WristMenuGeometry.MenuPose(controller, WristMenuGeometry.LocalTransform(SteamVrHand.Left));
        var toHead = Vector3.Normalize(head - position);

        Assert.IsTrue(Vector3.Dot(normal, toHead) > 0.7f, "The menu must face the eyes when checking the watch.");
        Assert.IsTrue(new WristMenuVisibility().Update(position, normal, head, -toHead, pointerActive: false));
    }

    [TestMethod]
    public void WristMenu_FollowsTheControllerPose()
    {
        var local = WristMenuGeometry.LocalTransform(SteamVrHand.Left);
        // Controller one meter up, turned 180 degrees around Y.
        var controller = new float[] { -1, 0, 0, 0, 0, 1, 0, 1, 0, 0, -1, 0 };

        var (position, normal) = WristMenuGeometry.MenuPose(controller, local);
        var (_, localNormal) = WristMenuGeometry.MenuPose(new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 }, local);

        Assert.IsTrue(position.Y > 0.9f);
        Assert.IsTrue(position.Z < 0f, "Behind a turned controller is world -Z.");
        Assert.AreEqual(-localNormal.X, normal.X, 1e-4f);
    }

    [TestMethod]
    public void WristVisibility_ShowsWhenLookingAtTheWristAndHidesWithHysteresis()
    {
        var visibility = new WristMenuVisibility();
        var head = new Vector3(0, 1.6f, 0);
        var menu = new Vector3(0, 1.2f, -0.3f);
        var toHead = Vector3.Normalize(head - menu);

        Assert.IsTrue(visibility.Update(menu, toHead, head, -toHead, pointerActive: false), "Facing the eyes and looked at.");

        // 62° away: outside the show cone but inside the hide cone, so it stays visible.
        var tilted = Vector3.Normalize(Vector3.Transform(toHead, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 1.08f)));
        Assert.IsTrue(visibility.Update(menu, tilted, head, -toHead, false));

        visibility.Reset();
        Assert.IsFalse(visibility.Update(menu, tilted, head, -toHead, false), "62° is not enough to appear.");

        Assert.IsFalse(visibility.Update(menu, -toHead, head, -toHead, false), "Facing away.");
        Assert.IsFalse(visibility.Update(menu, toHead, head, Vector3.UnitZ, false), "Not looked at.");
        Assert.IsFalse(visibility.Update(new Vector3(0, 0.5f, -1f), toHead, head, -toHead, false), "Out of reach.");
    }

    [TestMethod]
    public void WristVisibility_StaysVisibleWhileThePointerIsOnIt()
    {
        var visibility = new WristMenuVisibility();
        var head = new Vector3(0, 1.6f, 0);
        var menu = new Vector3(0, 1.2f, -0.3f);
        var toHead = Vector3.Normalize(head - menu);
        visibility.Update(menu, toHead, head, -toHead, false);

        Assert.IsTrue(visibility.Update(menu, -toHead, head, -toHead, pointerActive: true));
        Assert.IsFalse(visibility.Update(menu, -toHead, head, -toHead, pointerActive: false));
    }

    [TestMethod]
    public void RigidTransforms_ComposeAndInvert()
    {
        var turned = new float[] { 0, 0, 1, 0.5f, 0, 1, 0, 1.2f, -1, 0, 0, -0.3f }; // 90° about Y, moved.
        var inverse = WristMenuGeometry.InverseRigid(turned);
        var identity = WristMenuGeometry.Multiply(turned, inverse);

        var expected = new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 };
        for (var i = 0; i < 12; i++) Assert.AreEqual(expected[i], identity[i], 1e-5f, $"element {i}");

        var point = new Vector3(0.1f, 0.2f, 0.3f);
        var moved = WristMenuGeometry.TransformPoint(turned, point);
        var back = WristMenuGeometry.TransformPoint(inverse, moved);
        Assert.AreEqual(point.X, back.X, 1e-5f);
        Assert.AreEqual(point.Y, back.Y, 1e-5f);
        Assert.AreEqual(point.Z, back.Z, 1e-5f);
    }

    [TestMethod]
    public void Drag_MovesTheMenuRigidlyWithThePointingHandAndStoresItRelativeToTheWrist()
    {
        var wrist = new float[] { 1, 0, 0, -0.2f, 0, 1, 0, 1.1f, 0, 0, 1, -0.3f };
        var local = WristMenuGeometry.LocalTransform(SteamVrHand.Left);
        var menuAtStart = WristMenuGeometry.Multiply(wrist, local);
        var pointerAtStart = new float[] { 1, 0, 0, 0.2f, 0, 1, 0, 1.1f, 0, 0, 1, -0.3f };
        var pointerNow = new float[] { 1, 0, 0, 0.25f, 0, 1, 0, 1.2f, 0, 0, 1, -0.3f }; // 5 cm right, 10 cm up.

        var menuNow = WristMenuGeometry.DraggedMenuPose(pointerNow, pointerAtStart, menuAtStart);

        Assert.AreEqual(menuAtStart[3] + 0.05f, menuNow[3], 1e-5f);
        Assert.AreEqual(menuAtStart[7] + 0.1f, menuNow[7], 1e-5f);
        Assert.AreEqual(menuAtStart[11], menuNow[11], 1e-5f);

        // Stored relative to the wrist, the new spot reproduces the dragged world pose.
        var placement = WristMenuGeometry.RelativeTo(wrist, menuNow);
        var reproduced = WristMenuGeometry.Multiply(wrist, placement);
        for (var i = 0; i < 12; i++) Assert.AreEqual(menuNow[i], reproduced[i], 1e-5f);
        Assert.IsTrue(WristMenuGeometry.IsValidPlacement(placement));
        Assert.IsFalse(WristMenuGeometry.IsValidPlacement(new float[] { 1, 2, 3 }));
        Assert.IsFalse(WristMenuGeometry.IsValidPlacement(null));
    }

    [TestMethod]
    public void Pointing_OnlyCountsWhenTheOtherHandAimsAtTheMenu()
    {
        // Menu lying flat (facing up) at 1 m height; identity rotation would face +Z, so turn it.
        var menu = new float[] { 1, 0, 0, 0, 0, 0, 1, 1f, 0, -1, 0, -0.3f };
        // Controller 40 cm above, pointing straight down (-Z mapped to -Y).
        var aiming = new float[] { 1, 0, 0, 0, 0, 0, 1, 1.4f, 0, -1, 0, -0.3f };
        // Same spot, pointing forward (-Z world) like when playing.
        var playing = new float[] { 1, 0, 0, 0, 0, 1, 0, 1.4f, 0, 0, 1, -0.3f };
        // Pointing down but 50 cm to the side.
        var aside = new float[] { 1, 0, 0, 0.5f, 0, 0, 1, 1.4f, 0, -1, 0, -0.3f };

        Assert.IsTrue(WristMenuGeometry.IsPointedAt(aiming, menu, 0.03f, 0.18f, 0.072f));
        Assert.IsFalse(WristMenuGeometry.IsPointedAt(playing, menu, 0.03f, 0.18f, 0.072f), "The game keeps the controllers.");
        Assert.IsFalse(WristMenuGeometry.IsPointedAt(aside, menu, 0.03f, 0.18f, 0.072f));
        Assert.IsTrue(WristMenuGeometry.IsPointedAt(aside, menu, 0.5f, 0.18f, 0.072f), "A larger margin keeps it interactive.");
    }

    [TestMethod]
    public void Expanding_KeepsTheDragHandleEdgeInPlace()
    {
        var local = WristMenuGeometry.LocalTransform(SteamVrHand.Left);
        const int collapsed = 432, expanded = 800;

        Vector3 LeftEdge(int width)
        {
            var effective = WristMenuGeometry.Multiply(local,
                WristMenuGeometry.TranslationX(WristMenuGeometry.AnchorOffset(width, collapsed)));
            return WristMenuGeometry.TransformPoint(effective,
                new Vector3(-width / 2f * WristMenuGeometry.MetersPerPixel, 0, 0));
        }

        var before = LeftEdge(collapsed);
        var after = LeftEdge(expanded);
        Assert.AreEqual(0f, Vector3.Distance(before, after), 1e-5f);
        Assert.AreEqual(0.18f, expanded * WristMenuGeometry.MetersPerPixel, 1e-5f, "18 cm when expanded.");
        Assert.AreEqual(0f, WristMenuGeometry.AnchorOffset(collapsed, collapsed));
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
