using IterVC.Audio;
using IterVC.Core.Settings;
using IterVC.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace IterVC.Tests;

[TestClass]
public sealed class DeviceProfileTests
{
    [TestMethod]
    public void Validate_RejectsEmptyTooLongAndDuplicateNames()
    {
        var existing = new[] { new AudioDeviceProfile { Name = "Gaming" } };

        Assert.AreEqual(ProfileNameProblem.None, DeviceProfileRules.Validate("Streaming", existing));
        Assert.AreEqual(ProfileNameProblem.Empty, DeviceProfileRules.Validate("   ", existing));
        Assert.AreEqual(ProfileNameProblem.Empty, DeviceProfileRules.Validate(null, existing));
        Assert.AreEqual(ProfileNameProblem.TooLong,
            DeviceProfileRules.Validate(new string('a', DeviceProfileRules.MaxNameLength + 1), existing));
        Assert.AreEqual(ProfileNameProblem.None,
            DeviceProfileRules.Validate(new string('a', DeviceProfileRules.MaxNameLength), existing));
        Assert.AreEqual(ProfileNameProblem.Duplicate, DeviceProfileRules.Validate("gaming", existing));
        Assert.AreEqual(ProfileNameProblem.Duplicate, DeviceProfileRules.Validate("  Gaming  ", existing));
    }

    [TestMethod]
    public void Matches_RequiresAllThreeDeviceIdsToBeIdentical()
    {
        var profile = new AudioDeviceProfile
        {
            OutputDeviceId = "out", VbCableDeviceId = "cable", MicrophoneDeviceId = "mic"
        };

        Assert.IsTrue(DeviceProfileRules.Matches(profile, "out", "cable", "mic"));
        Assert.IsFalse(DeviceProfileRules.Matches(profile, "other", "cable", "mic"));
        Assert.IsFalse(DeviceProfileRules.Matches(profile, "out", "other", "mic"));
        Assert.IsFalse(DeviceProfileRules.Matches(profile, "out", "cable", "other"));
        Assert.IsFalse(DeviceProfileRules.Matches(profile, "out", "cable", null));
    }

    [TestMethod]
    public void Matches_TreatsNullIdsAsAnExplicitNothingSelected()
    {
        var profile = new AudioDeviceProfile { OutputDeviceId = "out" };

        Assert.IsTrue(DeviceProfileRules.Matches(profile, "out", null, null));
        Assert.IsFalse(DeviceProfileRules.Matches(profile, "out", "cable", null));
    }

    [TestMethod]
    public void ToString_ReturnsTheProfileNameForComboBoxDisplay()
    {
        Assert.AreEqual("Gaming", new AudioDeviceProfile { Name = "Gaming" }.ToString());
    }

    [TestMethod]
    public async Task Profiles_SurviveASaveAndReloadOfTheSettingsFile()
    {
        var folder = NewTemporaryFolder();
        try
        {
            var service = new SettingsService(NullLogger<SettingsService>.Instance, folder);
            await service.LoadAsync();
            await service.UpdateAsync(settings =>
            {
                settings.DeviceProfiles =
                [
                    new AudioDeviceProfile
                    {
                        Id = "profile-1", Name = "Gaming",
                        OutputDeviceId = "out-1", VbCableDeviceId = "cable-1", MicrophoneDeviceId = "mic-1"
                    },
                    new AudioDeviceProfile { Id = "profile-2", Name = "Streaming", OutputDeviceId = "out-2" }
                ];
                settings.ActiveDeviceProfileId = "profile-2";
            });

            var reloaded = await new SettingsService(NullLogger<SettingsService>.Instance, folder).LoadAsync();

            Assert.AreEqual(2, reloaded.DeviceProfiles.Count);
            Assert.AreEqual("profile-2", reloaded.ActiveDeviceProfileId);
            var gaming = reloaded.DeviceProfiles[0];
            Assert.AreEqual("Gaming", gaming.Name);
            Assert.AreEqual("out-1", gaming.OutputDeviceId);
            Assert.AreEqual("cable-1", gaming.VbCableDeviceId);
            Assert.AreEqual("mic-1", gaming.MicrophoneDeviceId);
            Assert.IsNull(reloaded.DeviceProfiles[1].MicrophoneDeviceId);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [TestMethod]
    public async Task SettingsFileWithoutProfiles_LoadsWithAnEmptyProfileList()
    {
        var folder = NewTemporaryFolder();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "settings.json"), "{ \"SchemaVersion\": 5 }");

            var loaded = await new SettingsService(NullLogger<SettingsService>.Instance, folder).LoadAsync();

            Assert.AreEqual(0, loaded.DeviceProfiles.Count);
            Assert.IsNull(loaded.ActiveDeviceProfileId);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [TestMethod]
    public async Task UnreadableSettingsFile_IsBackedUpBeforeDefaultsAreUsed()
    {
        var folder = NewTemporaryFolder();
        try
        {
            var settingsPath = Path.Combine(folder, "settings.json");
            await File.WriteAllTextAsync(settingsPath, "{ this is not valid json");

            var loaded = await new SettingsService(NullLogger<SettingsService>.Instance, folder).LoadAsync();

            Assert.AreEqual(0, loaded.DeviceProfiles.Count);
            var backups = Directory.GetFiles(folder, "settings.json.corrupt-*");
            Assert.AreEqual(1, backups.Length);
            Assert.AreEqual("{ this is not valid json", await File.ReadAllTextAsync(backups[0]));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static string NewTemporaryFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "itervc-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
}
