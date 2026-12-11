#nullable enable
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace IterVC.SteamVR;

/// <summary>Identity and action names shared by the manifests and the runtime service.</summary>
internal static class SteamVrIdentity
{
    public const string AppKey = "itervc.desktop";
    public const string LaunchArgument = "--steamvr";
    public const string WristOverlayKey = "itervc.wrist";
    public const string OverlayName = "IterVC";

    public const string ManifestFileName = "itervc.vrmanifest";
    public const string ActionManifestFileName = "itervc_actions.json";

    public const string ActionSet = "/actions/itervc";
    public const string ToggleMicrophoneAction = "/actions/itervc/in/toggle_microphone";
    public const string ToggleRoutingAction = "/actions/itervc/in/toggle_routing";
    public const string ToggleApplicationsMuteAction = "/actions/itervc/in/toggle_applications_mute";
    public const string HapticAction = "/actions/itervc/out/haptic";

    /// <summary>
    /// Controllers that get a default binding file. The defaults bind only the haptic output, so IterVC
    /// never steals a button from the game; users assign buttons in SteamVR's binding editor.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultBindingControllers =
        ["knuckles", "oculus_touch", "vive_controller", "holographic_controller", "vive_cosmos_controller"];

    public static string DefaultBindingFileName(string controllerType) => $"itervc_bindings_{controllerType}.json";
}

/// <summary>Builds the JSON files SteamVR reads. Pure functions, so they are unit tested without SteamVR.</summary>
internal static class SteamVrManifestBuilder
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // Keep non-ASCII names readable; SteamVR reads UTF-8 JSON.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>The application manifest that makes SteamVR list (and optionally auto-launch) IterVC.</summary>
    public static string BuildApplicationManifest(string executablePath, string actionManifestPath)
    {
        var application = new JsonObject
        {
            ["app_key"] = SteamVrIdentity.AppKey,
            ["launch_type"] = "binary",
            ["binary_path_windows"] = executablePath,
            ["arguments"] = SteamVrIdentity.LaunchArgument,
            // Required by SteamVR for startup overlay apps (auto-launch), even without a dashboard tab.
            ["is_dashboard_overlay"] = true,
            ["action_manifest_path"] = actionManifestPath,
            ["strings"] = new JsonObject
            {
                ["en_us"] = new JsonObject
                {
                    ["name"] = "IterVC",
                    ["description"] = "Route application audio and your microphone to a virtual cable."
                },
                ["es_es"] = new JsonObject
                {
                    ["name"] = "IterVC",
                    ["description"] = "Envía el audio de tus aplicaciones y tu micrófono a un cable virtual."
                }
            }
        };

        var root = new JsonObject { ["applications"] = new JsonArray(application) };
        return root.ToJsonString(WriteOptions);
    }

    /// <summary>The SteamVR Input action manifest with the IterVC actions and their localized names.</summary>
    public static string BuildActionManifest()
    {
        var bindings = new JsonArray();
        foreach (var controller in SteamVrIdentity.DefaultBindingControllers)
        {
            bindings.Add(new JsonObject
            {
                ["controller_type"] = controller,
                ["binding_url"] = SteamVrIdentity.DefaultBindingFileName(controller)
            });
        }

        var root = new JsonObject
        {
            ["default_bindings"] = bindings,
            ["actions"] = new JsonArray(
                Action(SteamVrIdentity.ToggleMicrophoneAction, "boolean"),
                Action(SteamVrIdentity.ToggleRoutingAction, "boolean"),
                Action(SteamVrIdentity.ToggleApplicationsMuteAction, "boolean"),
                Action(SteamVrIdentity.HapticAction, "vibration")),
            ["action_sets"] = new JsonArray(new JsonObject
            {
                ["name"] = SteamVrIdentity.ActionSet,
                ["usage"] = "single"
            }),
            ["localization"] = new JsonArray(
                Localization("en_US", "IterVC", "Toggle microphone", "Toggle routing",
                    "Toggle applications mute", "Confirmation vibration"),
                Localization("es_ES", "IterVC", "Activar/desactivar micrófono", "Activar/desactivar ruteo",
                    "Silenciar/activar aplicaciones", "Vibración de confirmación"))
        };
        return root.ToJsonString(WriteOptions);
    }

    /// <summary>Default binding for one controller type: haptics only, no buttons.</summary>
    public static string BuildDefaultBinding(string controllerType)
    {
        var root = new JsonObject
        {
            ["action_manifest_version"] = 0,
            ["controller_type"] = controllerType,
            ["name"] = "IterVC defaults",
            ["description"] = "Haptics only. Assign IterVC buttons in the SteamVR binding editor.",
            ["bindings"] = new JsonObject
            {
                [SteamVrIdentity.ActionSet] = new JsonObject
                {
                    ["sources"] = new JsonArray(),
                    ["haptics"] = new JsonArray(
                        Haptic("/user/hand/left/output/haptic"),
                        Haptic("/user/hand/right/output/haptic"))
                }
            }
        };
        return root.ToJsonString(WriteOptions);
    }

    private static JsonObject Action(string name, string type) => new()
    {
        ["name"] = name,
        ["type"] = type,
        ["requirement"] = "optional"
    };

    private static JsonObject Haptic(string path) => new()
    {
        ["output"] = SteamVrIdentity.HapticAction,
        ["path"] = path
    };

    private static JsonObject Localization(string tag, string set, string microphone, string routing,
        string applications, string haptic) => new()
    {
        ["language_tag"] = tag,
        [SteamVrIdentity.ActionSet] = set,
        [SteamVrIdentity.ToggleMicrophoneAction] = microphone,
        [SteamVrIdentity.ToggleRoutingAction] = routing,
        [SteamVrIdentity.ToggleApplicationsMuteAction] = applications,
        [SteamVrIdentity.HapticAction] = haptic
    };
}

/// <summary>Writes the manifest files, rewriting a file only when its content changed.</summary>
internal static class SteamVrManifestWriter
{
    /// <summary>Writes every file and returns the application manifest path.</summary>
    public static string WriteAll(string dataDirectory, string executablePath)
    {
        Directory.CreateDirectory(dataDirectory);
        var actionManifestPath = Path.Combine(dataDirectory, SteamVrIdentity.ActionManifestFileName);
        WriteIfChanged(actionManifestPath, SteamVrManifestBuilder.BuildActionManifest());
        foreach (var controller in SteamVrIdentity.DefaultBindingControllers)
        {
            WriteIfChanged(Path.Combine(dataDirectory, SteamVrIdentity.DefaultBindingFileName(controller)),
                SteamVrManifestBuilder.BuildDefaultBinding(controller));
        }

        var manifestPath = Path.Combine(dataDirectory, SteamVrIdentity.ManifestFileName);
        WriteIfChanged(manifestPath, SteamVrManifestBuilder.BuildApplicationManifest(executablePath, actionManifestPath));
        return manifestPath;
    }

    public static string ManifestPath(string dataDirectory) =>
        Path.Combine(dataDirectory, SteamVrIdentity.ManifestFileName);

    public static string ActionManifestPath(string dataDirectory) =>
        Path.Combine(dataDirectory, SteamVrIdentity.ActionManifestFileName);

    internal static bool WriteIfChanged(string path, string content)
    {
        if (File.Exists(path) && string.Equals(File.ReadAllText(path), content, StringComparison.Ordinal))
            return false;

        // Write next to the target and swap, so SteamVR never reads a half-written file.
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
        return true;
    }
}
