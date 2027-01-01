using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Numerics;

namespace SboxForge.SboxExport.Scenes;

/// <summary>
/// Writes the s&amp;box .scene file for an exported map: the real ResourceVersion 3 scene format with a root
/// GameObject that carries a Sandbox.MapInstance component pointing at maps/&lt;map&gt;.vmap, a playable
/// PlayerController rig (first person, with body, colliders and camera controls) at the map's first player spawn,
/// and a Main Camera. Geometry, lights and entities live inside the .vmap; the s&amp;box editor loads the compiled
/// map through MapInstance. Pressing Play in the editor therefore drops the player into the map at once.
/// </summary>
public static class SceneWriter
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Vertical offset above the Source spawn origin so the player capsule never starts inside the floor.</summary>
    private const float SpawnLift = 4f;
    /// <summary>Eye height used by the PlayerController rig (BodyHeight 72 - EyeDistanceFromTop 8).</summary>
    private const float EyeHeight = 64f;
    private const float DefaultFov = 90f;

    public static void Save(string path, string mapName, Vector3 spawnPosition, float spawnYaw)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, Write(mapName, spawnPosition, spawnYaw));
    }

    /// <summary>Writes the scene with the player at the map origin (used when the map has no player spawn entity).</summary>
    public static string Write(string mapName) => Write(mapName, new Vector3(0f, 0f, 80f), 0f);

    public static string Write(string mapName, Vector3 spawnPosition, float spawnYaw)
    {
        string vmapRel = $"maps/{mapName}.vmap";
        var playerPos = new Vector3(spawnPosition.X, spawnPosition.Y, spawnPosition.Z + SpawnLift);

        var root = new Dictionary<string, object?>
        {
            ["__guid"] = Guid.NewGuid().ToString(),
            ["__version"] = 2,
            ["Flags"] = 0,
            ["Name"] = "Map",
            ["Position"] = "0,0,0",
            ["Rotation"] = "0,0,0,1",
            ["Scale"] = "1,1,1",
            ["Tags"] = "",
            ["Enabled"] = true,
            ["NetworkMode"] = 2,
            ["NetworkFlags"] = 0,
            ["NetworkOrphaned"] = 0,
            ["NetworkTransmit"] = true,
            ["OwnerTransfer"] = 1,
            ["Components"] = new object?[] { BuildMapInstance(vmapRel) },
            ["Children"] = Array.Empty<object?>(),
        };

        var camera = BuildMainCamera(playerPos, spawnYaw);
        var player = BuildPlayerRig(playerPos, spawnYaw);

        var sceneProperties = new Dictionary<string, object?>
        {
            ["NetworkInterpolation"] = true,
            ["TimeScale"] = 1,
            ["WantsSystemScene"] = true,
            ["Metadata"] = new Dictionary<string, object?>(),
            ["NavMesh"] = new Dictionary<string, object?>
            {
                ["Enabled"] = false,
                ["IncludeStaticBodies"] = true,
                ["IncludeKeyframedBodies"] = true,
                ["EditorAutoUpdate"] = false,
                ["AgentHeight"] = 64,
                ["AgentRadius"] = 16,
                ["AgentStepSize"] = 18,
                ["AgentMaxSlope"] = 40,
                ["ExcludedBodies"] = "",
                ["IncludedBodies"] = "",
                ["CustomBounds"] = false,
            },
        };

        var scene = new Dictionary<string, object?>
        {
            ["__guid"] = Guid.NewGuid().ToString(),
            ["GameObjects"] = new object?[] { root, camera, player },
            ["SceneProperties"] = sceneProperties,
            ["ResourceVersion"] = 3,
            ["Title"] = null,
            ["Description"] = null,
            ["__references"] = Array.Empty<object?>(),
            ["__version"] = 3,
        };
        return JsonSerializer.Serialize(scene, Options);
    }

    // ---------------------------------------------------------------------------------------------
    // JSON helpers
    // ---------------------------------------------------------------------------------------------

    private static Dictionary<string, object?> MapInstance(string type, string? guid = null)
    {
        return new Dictionary<string, object?>
        {
            ["__type"] = type,
            ["__guid"] = guid ?? Guid.NewGuid().ToString(),
            ["__enabled"] = true,
            ["Flags"] = 0,
            ["OnComponentDestroy"] = null,
            ["OnComponentDisabled"] = null,
            ["OnComponentEnabled"] = null,
            ["OnComponentFixedUpdate"] = null,
            ["OnComponentStart"] = null,
            ["OnComponentUpdate"] = null,
        };
    }

    private static Dictionary<string, object?> BuildMapInstance(string vmapRel)
    {
        var comp = MapInstance("Sandbox.MapInstance");
        comp["__version"] = 1;
        comp["EnableCollision"] = true;
        comp["MapName"] = vmapRel;
        comp["NoOrigin"] = false;
        comp["OnMapLoaded"] = null;
        comp["OnMapUnloaded"] = null;
        comp["UseMapFromLaunch"] = false;
        return comp;
    }

    private static Dictionary<string, object?> GameObject(string guid, string name, string position, string rotation, object?[] components, object?[]? children = null, int flags = 0)
    {
        return new Dictionary<string, object?>
        {
            ["__guid"] = guid,
            ["__version"] = 2,
            ["Flags"] = flags,
            ["Name"] = name,
            ["Position"] = position,
            ["Rotation"] = rotation,
            ["Scale"] = "1,1,1",
            ["Tags"] = "",
            ["Enabled"] = true,
            ["NetworkMode"] = 2,
            ["NetworkFlags"] = 0,
            ["NetworkOrphaned"] = 0,
            ["NetworkTransmit"] = true,
            ["OwnerTransfer"] = 1,
            ["Components"] = components,
            ["Children"] = children ?? Array.Empty<object?>(),
        };
    }

    private static string F(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static string Vec(Vector3 v) => F(v.X) + "," + F(v.Y) + "," + F(v.Z);

    /// <summary>Quaternion (x,y,z,w) for a yaw rotation in degrees, matching s&amp;box Rotation.FromYaw.</summary>
    private static string YawRotation(float yawDeg)
    {
        double half = yawDeg * System.Math.PI / 360.0;
        return "0,0," + F(System.Math.Sin(half)) + "," + F(System.Math.Cos(half));
    }

    private static Dictionary<string, object?> ComponentRef(string componentType, string componentId, string goId) => new()
    {
        ["_type"] = "component",
        ["component_id"] = componentId,
        ["go"] = goId,
        ["component_type"] = componentType,
    };

    private static Dictionary<string, object?> GameObjectRef(string goId) => new()
    {
        ["_type"] = "gameobject",
        ["go"] = goId,
    };

    // ---------------------------------------------------------------------------------------------
    // Main Camera
    // ---------------------------------------------------------------------------------------------

    private static Dictionary<string, object?> BuildMainCamera(Vector3 playerPos, float yaw)
    {
        var cam = MapInstance("Sandbox.CameraComponent");
        cam["BackgroundColor"] = "0.33333,0.46275,0.52157,1";
        cam["ClearFlags"] = "All";
        cam["EnablePostProcessing"] = true;
        cam["FieldOfView"] = DefaultFov;
        cam["FovAxis"] = "Horizontal";
        cam["IsMainCamera"] = true;
        cam["Orthographic"] = false;
        cam["OrthographicHeight"] = 1204;
        cam["PostProcessAnchor"] = null;
        cam["Priority"] = 1;
        cam["RenderExcludeTags"] = "";
        cam["RenderTags"] = "";
        cam["RenderTexture"] = null;
        cam["TargetEye"] = "None";
        cam["Viewport"] = "0,0,1,1";
        cam["ZFar"] = 32768;
        cam["ZNear"] = 4;

        string pos = Vec(new Vector3(playerPos.X, playerPos.Y, playerPos.Z + EyeHeight));
        string rot = YawRotation(yaw);
        return GameObject(Guid.NewGuid().ToString(), "Main Camera", pos, rot, new object?[] { cam });
    }

    // ---------------------------------------------------------------------------------------------
    // Player rig: PlayerController + Rigidbody + movement modes + Dresser, with Body and Colliders children
    // (same component layout as the official s&box game.playercontroller template, first person).
    // ---------------------------------------------------------------------------------------------

    private static Dictionary<string, object?> BuildPlayerRig(Vector3 playerPos, float yaw)
    {
        string playerGo = Guid.NewGuid().ToString();
        string bodyGo = Guid.NewGuid().ToString();
        string collidersGo = Guid.NewGuid().ToString();
        string rbId = Guid.NewGuid().ToString();
        string rendererId = Guid.NewGuid().ToString();
        string controllerId = Guid.NewGuid().ToString();
        string dresserId = Guid.NewGuid().ToString();
        string rot = YawRotation(yaw);

        var rigidbody = MapInstance("Sandbox.Rigidbody", rbId);
        rigidbody["Flags"] = 1;
        rigidbody["AngularDamping"] = 1;
        rigidbody["EnableImpactDamage"] = true;
        rigidbody["EnhancedCcd"] = false;
        rigidbody["Gravity"] = true;
        rigidbody["GravityScale"] = 1;
        rigidbody["ImpactDamage"] = 0;
        rigidbody["LinearDamping"] = 0.1;
        rigidbody["Locking"] = new Dictionary<string, object?>
        {
            ["X"] = false, ["Y"] = false, ["Z"] = false, ["Pitch"] = true, ["Yaw"] = true, ["Roll"] = true,
        };
        rigidbody["MassCenterOverride"] = "0,0,36";
        rigidbody["MassOverride"] = 500;
        rigidbody["MinImpactDamageSpeed"] = 500;
        rigidbody["MotionEnabled"] = true;
        rigidbody["OverrideMassCenter"] = true;
        rigidbody["RigidbodyFlags"] = "DisableCollisionSounds";
        rigidbody["StartAsleep"] = false;

        var walk = MapInstance("Sandbox.Movement.MoveModeWalk");
        walk["GroundAngle"] = 45;
        walk["Priority"] = 0;
        walk["StepDownHeight"] = 18;
        walk["StepUpHeight"] = 18;

        var swim = MapInstance("Sandbox.Movement.MoveModeSwim");
        swim["Priority"] = 10;
        swim["SwimLevel"] = 0.7;

        var ladder = MapInstance("Sandbox.Movement.MoveModeLadder");
        ladder["ClimbableTags"] = "ladder";
        ladder["Priority"] = 15;
        ladder["Speed"] = 1;

        var dresser = MapInstance("Sandbox.Dresser", dresserId);
        dresser["ApplyHeightScale"] = true;
        dresser["BodyTarget"] = ComponentRef("SkinnedModelRenderer", rendererId, bodyGo);
        dresser["Clothing"] = Array.Empty<object?>();
        dresser["ManualAge"] = 0.5;
        dresser["ManualHeight"] = 0.5;
        dresser["ManualTint"] = 0.5;
        dresser["RemoveUnownedItems"] = true;
        dresser["Source"] = "OwnerConnection";
        dresser["WorkshopItems"] = Array.Empty<string>();

        var controller = MapInstance("Sandbox.PlayerController", controllerId);
        controller["AccelerationTime"] = 0;
        controller["AimStrengthBody"] = 1;
        controller["AimStrengthEyes"] = 1;
        controller["AimStrengthHead"] = 1;
        controller["AirFriction"] = 0.1;
        controller["AltMoveButton"] = "run";
        controller["Body"] = ComponentRef("Rigidbody", rbId, playerGo);
        controller["BodyCollisionTags"] = null;
        controller["BodyHeight"] = 72;
        controller["BodyMass"] = 500;
        controller["BodyRadius"] = 16;
        controller["BrakePower"] = 1;
        controller["CameraOffset"] = "256,0,12";
        controller["ColliderObject"] = GameObjectRef(collidersGo);
        controller["DeaccelerationTime"] = 0;
        controller["DuckedHeight"] = 36;
        controller["DuckedSpeed"] = 70;
        controller["EnableFootstepSounds"] = true;
        controller["EnablePressing"] = true;
        controller["EyeDistanceFromTop"] = 8;
        controller["FootstepMixer"] = new Dictionary<string, object?> { ["Name"] = "unknown", ["Id"] = "00000000-0000-0000-0000-000000000000" };
        controller["FootstepVolume"] = 1;
        controller["HideBodyInFirstPerson"] = true;
        controller["JumpSpeed"] = 300;
        controller["LookSensitivity"] = 1;
        controller["PitchClamp"] = 90;
        controller["ReachLength"] = 130;
        controller["Renderer"] = ComponentRef("SkinnedModelRenderer", rendererId, bodyGo);
        controller["RotateWithGround"] = true;
        controller["RotationAngleLimit"] = 45;
        controller["RotationSpeed"] = 1;
        controller["RunByDefault"] = false;
        controller["RunSpeed"] = 320;
        controller["ShowColliderComponents"] = false;
        controller["ShowRigidbodyComponent"] = false;
        controller["ThirdPerson"] = false;
        controller["ToggleCameraModeButton"] = "view";
        controller["UseAnimatorControls"] = true;
        controller["UseButton"] = "use";
        controller["UseCameraControls"] = true;
        controller["UseFovFromPreferences"] = false;
        controller["UseInputControls"] = true;
        controller["UseLookControls"] = true;
        controller["WalkSpeed"] = 150;

        var skinned = MapInstance("Sandbox.SkinnedModelRenderer", rendererId);
        skinned["AnimationGraph"] = null;
        skinned["BodyGroups"] = 2396161;
        skinned["BoneMergeTarget"] = null;
        skinned["CreateAttachments"] = false;
        skinned["CreateBoneObjects"] = false;
        skinned["LodOverride"] = null;
        skinned["MaterialGroup"] = "default";
        skinned["MaterialOverride"] = null;
        skinned["Materials"] = null;
        skinned["Model"] = "models/citizen_human/human.vmdl";
        skinned["Morphs"] = new Dictionary<string, object?>();
        skinned["Parameters"] = new Dictionary<string, object?>
        {
            ["bools"] = new Dictionary<string, object?>(),
            ["ints"] = new Dictionary<string, object?>(),
            ["floats"] = new Dictionary<string, object?>(),
            ["vectors"] = new Dictionary<string, object?>(),
            ["rotations"] = new Dictionary<string, object?>(),
        };
        skinned["PlaybackRate"] = 1;
        skinned["RenderOptions"] = new Dictionary<string, object?>
        {
            ["GameLayer"] = true, ["OverlayLayer"] = false, ["BloomLayer"] = false, ["AfterUILayer"] = false,
        };
        skinned["RenderType"] = "On";
        skinned["Sequence"] = new Dictionary<string, object?> { ["Name"] = null, ["Looping"] = true, ["Blending"] = false };
        skinned["Tint"] = "1,1,1,1";
        skinned["UseAnimGraph"] = true;

        var capsule = MapInstance("Sandbox.CapsuleCollider");
        capsule["Flags"] = 1;
        capsule["ColliderFlags"] = 0;
        capsule["Elasticity"] = null;
        capsule["End"] = "0,0,36";
        capsule["Friction"] = 0;
        capsule["IsTrigger"] = false;
        capsule["OnObjectTriggerEnter"] = null;
        capsule["OnObjectTriggerExit"] = null;
        capsule["OnTriggerEnter"] = null;
        capsule["OnTriggerExit"] = null;
        capsule["Radius"] = 11.313708;
        capsule["RollingResistance"] = null;
        capsule["Start"] = "0,0,60.6862907";
        capsule["Static"] = false;
        capsule["Surface"] = null;
        capsule["SurfaceVelocity"] = "0,0,0";

        var box = MapInstance("Sandbox.BoxCollider");
        box["Flags"] = 1;
        box["Center"] = "0,0,18";
        box["ColliderFlags"] = 0;
        box["Elasticity"] = null;
        box["Friction"] = 0;
        box["IsTrigger"] = false;
        box["OnObjectTriggerEnter"] = null;
        box["OnObjectTriggerExit"] = null;
        box["OnTriggerEnter"] = null;
        box["OnTriggerExit"] = null;
        box["RollingResistance"] = null;
        box["Scale"] = "16,16,36";
        box["Static"] = false;
        box["Surface"] = null;
        box["SurfaceVelocity"] = "0,0,0";

        var body = GameObject(bodyGo, "Body", "0,0,0", "0,0,0,1", new object?[] { skinned });
        var colliders = GameObject(collidersGo, "Colliders", "0,0,0", "0,0,0,1", new object?[] { capsule, box }, flags: 1);
        return GameObject(playerGo, "Player Controller", Vec(playerPos), rot,
            new object?[] { rigidbody, walk, swim, ladder, dresser, controller },
            new object?[] { body, colliders });
    }
}
