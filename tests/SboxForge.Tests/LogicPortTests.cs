using System.Text.Json;
using SboxForge.Core.Conversion;
using SboxForge.Core.Document;
using SboxForge.Core.Mesh;
using SboxForge.SboxExport.Logic;
using SboxForge.SboxExport.Scenes;
using SboxForge.Tests.Fixtures;

namespace SboxForge.Tests;

public class LogicPortTests
{
    private static MapEntity AddEntity(MapDocument doc, string cls, string targetName = "", params (string Key, string Value)[] kv)
    {
        var e = new MapEntity { ClassName = cls, Layer = "Point Entities" };
        e.Set("classname", cls);
        if (targetName.Length > 0) e.TargetName = targetName;
        foreach (var (k, v) in kv) e.Set(k, v);
        doc.AddEntity(e);
        return e;
    }

    private static EntityConnection Link(string output, string target, string input, float delay = 0f, int times = -1, string parameters = "")
        => new() { Output = output, Target = target, Input = input, Parameters = parameters, Delay = delay, TimesToFire = times };

    private static MapDocument BuildLogicMap()
    {
        var doc = new MapDocument { Name = "Logic Test", MapName = "logic_test" };
        AddEntity(doc, "worldspawn", "");

        var relay = AddEntity(doc, "logic_relay", "relay1", ("origin", "128 64 32"), ("StartDisabled", "1"));
        relay.Connections.Add(Link("OnTrigger", "!activator", "AddOutput", 0f, 1, "msg:hi"));

        var trigger = AddEntity(doc, "trigger_multiple", "trig_test", ("origin", "96 0 0"), ("wait", "2"));
        trigger.Connections.Add(Link("OnTrigger", "relay1", "Trigger", 0.25f, -1));

        var door = AddEntity(doc, "func_door", "door1", ("origin", "0 128 0"), ("speed", "250"), ("lip", "4"), ("wait", "6"), ("forceclosed", "1"), ("spawnflags", "1"));
        door.Connections.Add(Link("OnFullyOpen", "missing_target", "Trigger"));

        var button = AddEntity(doc, "func_button", "btn1", ("origin", "0 0 32"), ("wait", "2"), ("spawnflags", "3"));

        var auto = AddEntity(doc, "logic_auto", "", ("origin", "0 0 64"));
        auto.Connections.Add(Link("OnMapSpawn", "door1", "Open"));

        AddEntity(doc, "logic_timer", "timer1", ("refire", "5"), ("lowerrandombound", "2"), ("upperrandombound", "8"), ("spawnflags", "3"));

        AddEntity(doc, "func_door_rotating", "rdoor1", ("distance", "120"));

        AddEntity(doc, "info_player_start", "spawn_a", ("origin", "0 0 16"));
        AddEntity(doc, "info_node", "");
        AddEntity(doc, "custom_mod_entity", "mod_thing");

        return doc;
    }

    [Fact]
    public void Plan_PortsCommonClasses_ExtractsDriversAndResolvesTargets()
    {
        var doc = BuildLogicMap();
        var plan = LogicPorter.BuildPlan(doc, EntityMappingDatabase.CreateBuiltin());

        // 7 ported: trigger_multiple, logic_relay, func_door, func_button, logic_auto, logic_timer, func_door_rotating.
        Assert.Equal(7, plan.PortedCount);
        Assert.Equal(1, plan.DroppedCount); // info_node
        Assert.Equal(4, plan.OutputEntityCount); // relay, trigger, door, logic_auto
        Assert.Equal(0, plan.Entries.Count(e => e.ClassName == "worldspawn" && e.Status != LogicPortStatus.NotLogic));
        Assert.Contains(plan.Entries, e => e.ClassName == "worldspawn");

        var trigger = plan.Entries.Single(e => e.TargetName == "trig_test");
        Assert.Equal(LogicPortStatus.Ported, trigger.Status);
        Assert.Equal(LogicPorter.TriggerLogic, trigger.ComponentType);
        Assert.Equal("false", trigger.Driver["Once"]);
        Assert.Equal("2", trigger.Driver["Wait"]);
        Assert.Equal("false", trigger.Driver["StartDisabled"]);
        var triggerLink = Assert.Single(trigger.Links);
        Assert.True(triggerLink.Resolved);
        Assert.False(triggerLink.SpecialTarget);
        Assert.Equal("relay1", triggerLink.TargetEntityName);
        Assert.Equal("logic_relay", triggerLink.TargetEntityClass);
        Assert.Equal(LogicPorter.LogicRelay, triggerLink.TargetComponentType);
        Assert.Equal(0.25f, triggerLink.Delay, 3);
        Assert.Equal(-1, triggerLink.TimesToFire);

        var relay = plan.Entries.Single(e => e.TargetName == "relay1");
        Assert.Equal("true", relay.Driver["StartDisabled"]);
        var relayLink = Assert.Single(relay.Links);
        Assert.True(relayLink.Resolved);
        Assert.True(relayLink.SpecialTarget);
        Assert.Equal("!activator", relayLink.TargetEntityName);
        Assert.Equal("msg:hi", relayLink.Parameters);

        var door = plan.Entries.Single(e => e.TargetName == "door1");
        Assert.Equal(LogicPorter.DoorLogic, door.ComponentType);
        Assert.Equal("250", door.Driver["Speed"]);
        Assert.Equal("4", door.Driver["Lip"]);
        Assert.Equal("6", door.Driver["Wait"]);
        Assert.Equal("true", door.Driver["ForceClosed"]);
        Assert.Equal("true", door.Driver["StartsOpen"]);
        Assert.Equal("1", door.Driver["SpawnFlags"]);
        Assert.False(door.Driver.ContainsKey("Distance"));
        var doorLink = Assert.Single(door.Links);
        Assert.False(doorLink.Resolved);
        Assert.Equal("missing_target", doorLink.Target);
        Assert.Equal(1, plan.UnresolvedTargetCount);
        Assert.Equal(new[] { "missing_target" }, plan.UnresolvedTargets);

        var button = plan.Entries.Single(e => e.TargetName == "btn1");
        Assert.Equal(LogicPorter.ButtonLogic, button.ComponentType);
        Assert.Equal("true", button.Driver["DontMove"]);
        Assert.Equal("true", button.Driver["Toggle"]);
        Assert.Equal("2", button.Driver["Wait"]);
        Assert.Equal("5", button.Driver["Speed"]);

        var auto = plan.Entries.Single(e => e.ClassName == "logic_auto");
        Assert.Equal(LogicPorter.LogicAuto, auto.ComponentType);
        var autoLink = Assert.Single(auto.Links);
        Assert.True(autoLink.Resolved); // by targetname door1
        Assert.Equal("func_door", autoLink.TargetEntityClass);
        Assert.Equal(LogicPorter.DoorLogic, autoLink.TargetComponentType);

        var timer = plan.Entries.Single(e => e.TargetName == "timer1");
        Assert.Equal(LogicPorter.LogicTimer, timer.ComponentType);
        Assert.Equal("true", timer.Driver["StartDisabled"]);
        Assert.Equal("true", timer.Driver["UseRandomTime"]);
        Assert.Equal("5", timer.Driver["RefireTime"]);
        Assert.Equal("2", timer.Driver["LowerRandomBound"]);
        Assert.Equal("8", timer.Driver["UpperRandomBound"]);

        var rotating = plan.Entries.Single(e => e.TargetName == "rdoor1");
        Assert.Equal(LogicPorter.DoorLogic, rotating.ComponentType);
        Assert.Equal("120", rotating.Driver["Distance"]);
        Assert.Equal("false", rotating.Driver["StartsOpen"]); // bit 1 has a different meaning on rotating doors

        var spawn = plan.Entries.Single(e => e.ClassName == "info_player_start");
        Assert.Equal(LogicPortStatus.NotLogic, spawn.Status);
        Assert.Equal("", spawn.ComponentType);

        var dropped = plan.Entries.Single(e => e.ClassName == "info_node");
        Assert.Equal(LogicPortStatus.Dropped, dropped.Status);
        Assert.Equal("", dropped.ComponentType);
        Assert.NotNull(dropped.Reason);

        var custom = plan.Entries.Single(e => e.ClassName == "custom_mod_entity");
        Assert.Equal(LogicPortStatus.NotLogic, custom.Status);
        Assert.Empty(custom.Links);
    }

    [Fact]
    public void Plan_ResolvesClassnameTargetsAndCountsAllMatches()
    {
        var doc = new MapDocument();
        var trigger = AddEntity(doc, "trigger_once", "trig_once");
        AddEntity(doc, "func_door", "door_a");
        AddEntity(doc, "func_door", "door_b");
        AddEntity(doc, "func_door", "");
        trigger.Connections.Add(Link("OnTrigger", "func_door", "Open"));
        trigger.Connections.Add(Link("OnTrigger", "ghost", "Open"));

        var plan = LogicPorter.BuildPlan(doc, EntityMappingDatabase.CreateBuiltin());
        var entry = plan.Find(trigger.Id);
        Assert.NotNull(entry);
        Assert.Equal("true", entry!.Driver["Once"]);

        var classLink = entry.Links[0];
        Assert.True(classLink.Resolved);
        Assert.False(classLink.SpecialTarget);
        Assert.Equal("func_door", classLink.TargetEntityClass);
        Assert.Equal("func_door", classLink.TargetEntityName);
        Assert.Equal(LogicPorter.DoorLogic, classLink.TargetComponentType);
        Assert.Equal(3, classLink.TargetEntityCount);

        var ghost = entry.Links[1];
        Assert.False(ghost.Resolved);
        Assert.Equal(1, plan.UnresolvedTargetCount);
        Assert.Equal(new[] { "ghost" }, plan.UnresolvedTargets);
    }

    [Fact]
    public void Plan_ComponentTypeFor_KnowsSupportedClassesOnly()
    {
        Assert.Equal(LogicPorter.LogicRelay, LogicPorter.ComponentTypeFor("logic_relay"));
        Assert.Equal(LogicPorter.LogicRelay, LogicPorter.ComponentTypeFor(" Logic_Relay "));
        Assert.Equal(LogicPorter.DoorLogic, LogicPorter.ComponentTypeFor("func_door_rotating"));
        Assert.Equal(LogicPorter.TriggerLogic, LogicPorter.ComponentTypeFor("trigger_once"));
        Assert.Null(LogicPorter.ComponentTypeFor("logic_case"));
        Assert.Null(LogicPorter.ComponentTypeFor(""));
        Assert.Null(LogicPorter.ComponentTypeFor(null));
    }

    [Fact]
    public void SceneWriter_WritesMapInstanceSceneForExportedMap()
    {
        var doc = new MapDocument { Name = "Logic Scene", MapName = "logic_scene" };
        AddEntity(doc, "worldspawn", "");

        var relay = AddEntity(doc, "logic_relay", "relay1", ("StartDisabled", "1"));
        var trigger = AddEntity(doc, "trigger_multiple", "trig1", ("wait", "2"));
        trigger.Connections.Add(Link("OnTrigger", "relay1", "Trigger", 0.25f, -1));
        trigger.Connections.Add(Link("OnTrigger", "func_door", "Open"));

        AddEntity(doc, "func_door", "doorA", ("speed", "300"));
        AddEntity(doc, "custom_mod_entity", "mod_thing");

        var buttonEntity = AddEntity(doc, "func_button", "btn1", ("spawnflags", "3"));
        buttonEntity.Connections.Add(Link("OnPressed", "relay1", "Trigger"));
        var brush = new MapObject
        {
            Name = "ButtonBrush", Kind = MapObjectKind.BrushEntity, Layer = "Brush Entities", EntityId = buttonEntity.Id,
            Mesh = MeshPrimitives.Box(32, 32, 32),
        };
        doc.AddObject(brush);

        // The logic plan still resolves the entities; the scene itself is now a real MapInstance scene, because
        // SboxForge.* components do not exist in s&box and would break scene loading.
        var plan = LogicPorter.BuildPlan(doc);
        Assert.Equal(4, plan.PortedCount);
        Assert.Equal(0, plan.UnresolvedTargetCount);
        Assert.NotNull(plan.BuildPortComponent(relay.Id));
        Assert.NotNull(plan.BuildPortComponent(buttonEntity.Id));

        string json = SceneWriter.Write("logic_scene");
        using var parsed = JsonDocument.Parse(json);
        var root = parsed.RootElement;
        Assert.Equal(3, root.GetProperty("ResourceVersion").GetInt32());
        var objects = root.GetProperty("GameObjects").EnumerateArray().ToList();
        Assert.Equal(3, objects.Count);
        var mapGo = Assert.Single(objects, o => o.GetProperty("Name").GetString() == "Map");
        Assert.Equal("0,0,0", mapGo.GetProperty("Position").GetString());
        Assert.Equal("0,0,0,1", mapGo.GetProperty("Rotation").GetString());
        var comp = Assert.Single(mapGo.GetProperty("Components").EnumerateArray());
        Assert.Equal("Sandbox.MapInstance", comp.GetProperty("__type").GetString());
        Assert.Equal("maps/logic_scene.vmap", comp.GetProperty("MapName").GetString());
        Assert.True(comp.GetProperty("EnableCollision").GetBoolean());
        Assert.False(comp.GetProperty("UseMapFromLaunch").GetBoolean());
        Assert.DoesNotContain("SboxForge.", json);
        Assert.DoesNotContain("logic_relay", json);

        // The scene ships a playable first-person PlayerController rig and a main camera, so Play works without setup.
        var playerGo = Assert.Single(objects, o => o.GetProperty("Name").GetString() == "Player Controller");
        var playerComps = playerGo.GetProperty("Components").EnumerateArray().Select(c => c.GetProperty("__type").GetString()).ToList();
        Assert.Contains("Sandbox.PlayerController", playerComps);
        Assert.Contains("Sandbox.Rigidbody", playerComps);
        Assert.Contains("Sandbox.Movement.MoveModeWalk", playerComps);
        Assert.Contains("Sandbox.Dresser", playerComps);
        var pc = playerGo.GetProperty("Components").EnumerateArray().Single(c => c.GetProperty("__type").GetString() == "Sandbox.PlayerController");
        Assert.False(pc.GetProperty("ThirdPerson").GetBoolean());
        Assert.True(pc.GetProperty("UseCameraControls").GetBoolean());
        Assert.True(pc.GetProperty("UseInputControls").GetBoolean());
        Assert.True(pc.GetProperty("UseLookControls").GetBoolean());
        var children = playerGo.GetProperty("Children").EnumerateArray().ToList();
        Assert.Contains(children, c => c.GetProperty("Name").GetString() == "Colliders");
        Assert.Contains(children, c => c.GetProperty("Name").GetString() == "Body");
        var camGo = Assert.Single(objects, o => o.GetProperty("Name").GetString() == "Main Camera");
        var camComp = Assert.Single(camGo.GetProperty("Components").EnumerateArray());
        Assert.Equal("Sandbox.CameraComponent", camComp.GetProperty("__type").GetString());
        Assert.True(camComp.GetProperty("IsMainCamera").GetBoolean());

        // Every component and game object reference must point at a GUID that exists in the scene.
        var guids = new HashSet<string>();
        void Collect(JsonElement go)
        {
            guids.Add(go.GetProperty("__guid").GetString()!);
            foreach (var c in go.GetProperty("Components").EnumerateArray()) guids.Add(c.GetProperty("__guid").GetString()!);
            foreach (var ch in go.GetProperty("Children").EnumerateArray()) Collect(ch);
        }
        foreach (var o in objects) Collect(o);
        var referenceCount = 0;
        void CheckReferences(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Object)
            {
                if (el.TryGetProperty("_type", out var refType) && refType.GetString() is "component" or "gameobject")
                {
                    Assert.True(guids.Contains(el.GetProperty("go").GetString()!), "dangling game object reference " + el.GetProperty("go").GetString());
                    if (el.TryGetProperty("component_id", out var cid)) Assert.True(guids.Contains(cid.GetString()!), "dangling component reference " + cid.GetString());
                    referenceCount++;
                }
                foreach (var p in el.EnumerateObject()) CheckReferences(p.Value);
            }
            else if (el.ValueKind == JsonValueKind.Array) foreach (var item in el.EnumerateArray()) CheckReferences(item);
        }
        foreach (var o in objects) CheckReferences(o);
        Assert.True(referenceCount >= 4, "expected the player rig references to be present");
    }

    [Fact]
    public void SceneWriter_PlacesPlayerAtRequestedSpawnAndYaw()
    {
        string json = SceneWriter.Write("scene_spawn", new System.Numerics.Vector3(100f, -200f, 64f), 90f);
        using var parsed = JsonDocument.Parse(json);
        var objects = parsed.RootElement.GetProperty("GameObjects").EnumerateArray().ToList();
        var playerGo = objects.Single(o => o.GetProperty("Name").GetString() == "Player Controller");
        Assert.Equal("100,-200,68", playerGo.GetProperty("Position").GetString());
        var rot = playerGo.GetProperty("Rotation").GetString()!.Split(',');
        Assert.Equal("0", rot[0]);
        Assert.Equal("0", rot[1]);
        Assert.Equal(0.7071, double.Parse(rot[2], System.Globalization.CultureInfo.InvariantCulture), 3);
        Assert.Equal(0.7071, double.Parse(rot[3], System.Globalization.CultureInfo.InvariantCulture), 3);
        var camGo = objects.Single(o => o.GetProperty("Name").GetString() == "Main Camera");
        Assert.Equal("100,-200,132", camGo.GetProperty("Position").GetString());
        Assert.Equal(playerGo.GetProperty("Rotation").GetString(), camGo.GetProperty("Rotation").GetString());
    }

    [Fact]
    public void ImportedSyntheticMap_PortsTriggerAndRelay()
    {
        var (vfs, bsp, importer) = TestEnv.LoadImporter();
        try
        {
            var result = importer.Import(bsp, new ImportSettings());
            var plan = LogicPorter.BuildPlan(result.Document, importer.Mappings);

            // Synthetic fixture: trigger_multiple (OnTrigger -> relay1) and logic_relay.
            Assert.Equal(2, plan.PortedCount);
            var trigger = plan.Entries.Single(e => e.ClassName == "trigger_multiple");
            Assert.Equal("trig_test", trigger.TargetName);
            Assert.True(trigger.Links.Count == 1);
            Assert.True(trigger.Links[0].Resolved);
            Assert.Equal("relay1", trigger.Links[0].TargetEntityName);
            Assert.Equal(LogicPorter.LogicRelay, trigger.Links[0].TargetComponentType);
            Assert.Equal(0, plan.UnresolvedTargetCount);
        }
        finally { vfs.Dispose(); }
    }
}
