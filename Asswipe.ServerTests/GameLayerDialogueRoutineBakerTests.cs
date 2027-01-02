using System.IO.Compression;
using System.Text;
using Arch.Core;
using Asswipe.Engine;
using Asswipe.Shared.AI;
using Asswipe.Shared.Dialogue;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Prototypes;
using Asswipe.Shared.YAML;
using Xunit;
using EngineComponentRegistry = Asswipe.Shared.Engine.ComponentRegistry;

namespace Asswipe.ServerTests;

public sealed class GameLayerDialogueRoutineBakerTests
{
    private struct TestAddendumEvent
    {
        public string Trace;
        public bool Cancelled;
    }

    // -------------------------------------------------------------------------
    // 1. YAML Partial Definitions, Component Removal, List Ops & Deletions
    // -------------------------------------------------------------------------

    [Fact]
    public void YamlPartialDefinitions_PatchRemoveAndDelete_WorkAcrossLayers()
    {
        using var world = World.Create();
        var pm = new PrototypeManager(world, new EngineComponentRegistry());

        string baseYaml = """
        - type: entity
          id: BaseNpc
          abstract: true
          components:
          - type: Transform
          - type: Jetpack
            thrust: 10
          - type: Inventory
            items:
            - LaserRifle
            - Medkit

        - type: entity
          id: TownGuard
          parent: BaseNpc
          components:
          - type: DialogueNpc
            npcId: TownGuard
            disposition: 50

        - type: entity
          id: SpaceTrooper
          parent: BaseNpc
          components:
          - type: DialogueNpc
            npcId: SpaceTrooper

        - type: entity
          id: SpaceMarine
          parent: BaseNpc
        """;

        string gameOverlayYaml = """
        - type: entity
          id: BaseNpc
          partial: true
          components:
          - !Remove
            type: Jetpack
          - type: Inventory
            items:
            - !Remove LaserRifle
            - !Index:0 Baton
            - Whistle

        - type: entity
          id: TownGuard
          partial: true
          components:
          - type: DialogueNpc
            disposition: 35

        - type: prototypeDelete
          entityPrefixes:
          - Space
          keepIds:
          - TownGuard
        """;

        pm.LoadPrototypesFromText(baseYaml, "base.yml");
        pm.LoadPrototypesFromText(gameOverlayYaml, "overlay.yml");

        // Abstract flag works and filters NonAbstractEntityPrototypeIds
        Assert.True(pm.IsAbstract("BaseNpc"));
        Assert.DoesNotContain("BaseNpc", pm.NonAbstractEntityPrototypeIds);
        Assert.Contains("TownGuard", pm.NonAbstractEntityPrototypeIds);

        // Jetpack removed on BaseNpc and propagated to child TownGuard
        var baseBp = pm.TryGetEntityPrototype("BaseNpc")!;
        var guardBp = pm.TryGetEntityPrototype("TownGuard")!;
        Assert.False(baseBp.Components.ContainsKey("Jetpack"));
        Assert.False(guardBp.Components.ContainsKey("Jetpack"));

        // List ops (!Remove + !Index:0 + append) applied to Inventory.items
        var inv = (List<object>)baseBp.Components["Inventory"]["items"];
        Assert.Equal(new[] { "Baton", "Medkit", "Whistle" }, inv.Select(x => x.ToString()).ToArray());

        // Partial component merge kept untouched npcId while updating disposition
        Assert.Equal("TownGuard", guardBp.Components["DialogueNpc"]["npcId"].ToString());
        Assert.Equal("35", guardBp.Components["DialogueNpc"]["disposition"].ToString());

        // Bulk prototypeDelete removed SpaceTrooper & SpaceMarine while keeping TownGuard
        Assert.False(pm.HasEntityPrototype("SpaceTrooper"));
        Assert.False(pm.HasEntityPrototype("SpaceMarine"));
        Assert.True(pm.HasEntityPrototype("TownGuard"));
    }

    [Fact]
    public void YamlMultiParentAndDirectDelete_WorkCleanly()
    {
        using var world = World.Create();
        var pm = new PrototypeManager(world, new EngineComponentRegistry());

        string yaml = """
        - type: entity
          id: MixinA
          abstract: true
          components:
          - type: CompA
            val: 1

        - type: entity
          id: MixinB
          abstract: true
          components:
          - type: CompB
            val: 2

        - type: entity
          id: Combined
          parents: [MixinA, MixinB]
          components:
          - type: CompA
            remove: true

        - type: entity
          id: ObsoleteGun
          components:
          - type: Transform

        - type: entity
          id: ObsoleteGun
          delete: true
        """;

        pm.LoadPrototypesFromText(yaml, "multi.yml");

        var combined = pm.TryGetEntityPrototype("Combined")!;
        Assert.False(combined.Components.ContainsKey("CompA"));
        Assert.True(combined.Components.ContainsKey("CompB"));
        Assert.False(pm.HasEntityPrototype("ObsoleteGun"));
    }

    // -------------------------------------------------------------------------
    // 2. Third-Party EventBus Ordering & Dynamic Addendum Hooks
    // -------------------------------------------------------------------------

    [Fact]
    public void EventBus_DynamicPriorityOrdering_MutatesRefEventInOrder()
    {
        EventDelegate<TestAddendumEvent> late = (ref TestAddendumEvent e) => e.Trace += "C";
        EventDelegate<TestAddendumEvent> early = (ref TestAddendumEvent e) => e.Trace += "A";
        EventDelegate<TestAddendumEvent> mid = (ref TestAddendumEvent e) => { e.Trace += "B"; e.Cancelled = true; };

        EventBus.Subscribe(late, priority: 100);
        EventBus.Subscribe(early, priority: -100);
        EventBus.Subscribe(mid, priority: 0);
        try
        {
            var ev = new TestAddendumEvent { Trace = string.Empty };
            EventBus.Send(ref ev);
            Assert.Equal("ABC", ev.Trace);
            Assert.True(ev.Cancelled);
        }
        finally
        {
            EventBus.Unsubscribe(late);
            EventBus.Unsubscribe(early);
            EventBus.Unsubscribe(mid);
        }
    }

    // -------------------------------------------------------------------------
    // 3. Direct CSV & Excel (.xlsx) Dialogue Loader + Hyperlink Topic Evaluator
    // -------------------------------------------------------------------------

    [Fact]
    public void DialogueLoader_CsvAndXlsx_EvaluatesTopicsHyperlinksConditionsAndChoices()
    {
        using var world = World.Create();
        var pm = new PrototypeManager(world, new EngineComponentRegistry());

        string csv = """
        NodeID,NPC,Topic,TriggerState,Priority,Conditions,Speaker,Line,Choice1,NextNode1,Choice2,NextNode2,Choice3,NextNode3,ActionTag,JournalId,JournalStage,JournalText
        G_DEF,CityGateGuard,Greeting,DEFAULT,10,,Gate Guard,"Papers, pal. Everybody knows the Pawn Broker down in Lower District sells fake ones.",Show papers,G_CHK,Ask about Island 2,END,,,NONE,,,
        G_RAT,CityGateGuard,Greeting,WRONG_INK,20,seed=rat_blood,Gate Guard,"Normal ink? Legal documents require rat blood and dog piss!",Wait what,END,,,,,TRY_GRAB_PLAYER,,,
        G_PASS,CityGateGuard,Greeting,RIGHT_INK,20,seed=rat_blood;has=RatBloodPapers,Gate Guard,"Finally, proper paperwork. Move along.",Thanks,END,,,,,OPEN_GATE,Main,20,Cleared the City Gate.
        G_CHK,CityGateGuard,Greeting,DEFAULT,0,,Gate Guard,"Checking your stamp...",Okay,END,,,,,NONE,,,
        T_PAWN,*,Pawn Broker,*,5,,Local,"The Pawn Broker used to fly balloons before the deadlock.",Got it,END,,,,,NONE,,,
        """;

        string tempDir = Path.Combine(Path.GetTempPath(), "asswipe_dlg_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string csvPath = Path.Combine(tempDir, "gate.csv");
            File.WriteAllText(csvPath, csv, new UTF8Encoding(false));

            // Also create a real minimal Excel .xlsx workbook containing a Topics sheet!
            string xlsxPath = Path.Combine(tempDir, "topics.xlsx");
            WriteMinimalTopicsXlsx(xlsxPath);

            DialogueSpreadsheetLoader.LoadDirectoryInto(pm, tempDir);

            // Verify .xlsx Topics sheet registered topics
            var islandTopic = pm.TryIndex<DialogueTopicPrototype>("Island 2");
            Assert.NotNull(islandTopic);
            Assert.True(islandTopic!.StartingKnown);

            var memory = new DialogueMemoryState();
            memory.Flags["seed"] = "rat_blood";
            DialogueEvaluator.SeedStartingTopics(pm, memory);
            Assert.Contains("Island 2", memory.KnownTopics);

            var npc = new DialogueNpcComponent
            {
                NpcId = "CityGateGuard",
                DisplayName = "Gate Guard",
                Faction = "Guards",
                Disposition = 50,
                CurrentState = "DEFAULT"
            };

            // Default greeting mentions "Pawn Broker" -> auto-hyperlinks and unlocks topic!
            var greeting = DialogueEvaluator.QueryTopic(pm, npc, memory, "Greeting");
            Assert.NotNull(greeting);
            Assert.Equal("G_DEF", greeting!.NodeId);

            var spans = DialogueEvaluator.ParseHyperlinks(greeting.Line, DialogueEvaluator.AllTopics(pm), memory, autoUnlock: true);
            Assert.Contains(spans, s => s.TopicId != null && s.TopicId.Equals("Pawn Broker", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("Pawn Broker", memory.KnownTopics);

            // Clicking the discovered topic queries the generic row
            var pawnResp = DialogueEvaluator.QueryTopic(pm, npc, memory, "Pawn Broker");
            Assert.NotNull(pawnResp);
            Assert.Equal("T_PAWN", pawnResp!.NodeId);

            // Condition filtering: WRONG_INK + seed=rat_blood -> TRY_GRAB_PLAYER
            npc.CurrentState = "WRONG_INK";
            var wrong = DialogueEvaluator.QueryTopic(pm, npc, memory, "Greeting");
            Assert.NotNull(wrong);
            var acts = DialogueEvaluator.ApplyEntryEffects(wrong!, memory);
            Assert.Contains(acts, a => a.Action == "TRY_GRAB_PLAYER");

            // Condition filtering: RIGHT_INK requires has=RatBloodPapers
            npc.CurrentState = "RIGHT_INK";
            Assert.Null(DialogueEvaluator.QueryTopic(pm, npc, memory, "Greeting"));
            memory.HeldItemTags.Add("RatBloodPapers");
            var right = DialogueEvaluator.QueryTopic(pm, npc, memory, "Greeting");
            Assert.NotNull(right);
            var passActs = DialogueEvaluator.ApplyEntryEffects(right!, memory);
            Assert.Contains(passActs, a => a.Action == "OPEN_GATE");
            Assert.Equal(20, memory.JournalStages["Main"]);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    // -------------------------------------------------------------------------
    // 4. Functional NPC Schedules & World Clock
    // -------------------------------------------------------------------------

    [Fact]
    public void NpcScheduleAndClock_HandlesEveningToMidnightWrap()
    {
        var schedule = new NpcSchedulePrototype
        {
            ID = "PawnBrokerRoutine",
            Blocks = new List<NpcScheduleBlock>
            {
                new() { StartHour = 18f, EndHour = 22f, Activity = NpcActivity.Work, SmartObjectTag = "PawnCounter" },
                new() { StartHour = 22f, EndHour = 2f, Activity = NpcActivity.Drink, SmartObjectTag = "DiveBarStool" }
            }
        };

        Assert.Equal("PawnCounter", schedule.BlockAt(19.5f)?.SmartObjectTag);
        Assert.Equal("DiveBarStool", schedule.BlockAt(23.5f)?.SmartObjectTag);
        Assert.Equal("DiveBarStool", schedule.BlockAt(0.5f)?.SmartObjectTag);

        var clock = new WorldClockState { HourOfDay = 23.9f, GameMinutesPerRealSecond = 12f };
        bool crossed = clock.Advance(1.0f, out int prev, out int cur);
        Assert.True(crossed);
        Assert.Equal(23, prev);
        Assert.Equal(0, cur);
        Assert.Equal(2, clock.Day);
    }

    // -------------------------------------------------------------------------
    // 5. Release Baker Tree-Shaking + --skip-generated-textures
    // -------------------------------------------------------------------------

    [Fact]
    public void ReleaseBaker_ShipsOnlySelectedMapAndSkipsGeneratedTextures()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "asswipe_baker_test_" + Guid.NewGuid().ToString("N"));
        string baseAssets = Path.Combine(tempRoot, "BaseAssets");
        string gameDir = Path.Combine(tempRoot, "MyGame");
        string gameAssets = Path.Combine(gameDir, "Assets");
        string outDir = Path.Combine(tempRoot, "Dist");

        string oldBase = AssetPaths.BaseRoot;
        try
        {
            // Base engine assets: 2 maps, 2 models, 1 generated ground texture, 1 generated trim sheet, 1 CAD file, 2 prototypes
            Directory.CreateDirectory(Path.Combine(baseAssets, "Maps"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Prototypes"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Models"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Textures", "Ground"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Textures", "Trims"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Textures", "Custom"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Shaders"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Fonts"));

            File.WriteAllText(Path.Combine(baseAssets, "Maps", "UnusedPlanet.yml"), "name: Unused\nentities:\n- proto: UnusedTank\n");
            File.WriteAllText(Path.Combine(baseAssets, "Models", "crate.glb"), "GLB_USED");
            File.WriteAllText(Path.Combine(baseAssets, "Models", "tank.glb"), "GLB_UNUSED");
            File.WriteAllText(Path.Combine(baseAssets, "Models", "tank.step"), "CAD_AUTHORING");
            File.WriteAllText(Path.Combine(baseAssets, "Textures", "Ground", "grass_detail.png"), new string('G', 4096));
            File.WriteAllText(Path.Combine(baseAssets, "Textures", "Trims", "arch_town.png"), new string('T', 4096));
            File.WriteAllText(Path.Combine(baseAssets, "Textures", "Custom", "poster.png"), "CUSTOM_PNG");
            File.WriteAllText(Path.Combine(baseAssets, "Shaders", "dummy.frag"), "// shader");
            File.WriteAllText(Path.Combine(baseAssets, "Fonts", "ui.ttf"), "TTF");

            File.WriteAllText(Path.Combine(baseAssets, "Prototypes", "Entities.yml"), """
            - type: entity
              id: IslandCrate
              components:
              - type: Mesh
                model: Assets/Models/crate.glb
                texture: Assets/Textures/Custom/poster.png
                generatedRef: Assets/Textures/Ground/grass_detail.png
                trimRef: Assets/Textures/Trims/arch_town.png

            - type: entity
              id: UnusedTank
              components:
              - type: Mesh
                model: Assets/Models/tank.glb
                cad: Assets/Models/tank.step
            """);

            // Game overlay: 1 map + game.yml + dialogue csv
            Directory.CreateDirectory(Path.Combine(gameAssets, "Maps"));
            Directory.CreateDirectory(Path.Combine(gameAssets, "Dialogue"));
            File.WriteAllText(Path.Combine(gameAssets, "Maps", "RedactedBay.yml"), "name: RedactedBay\nentities:\n- proto: IslandCrate\n");
            File.WriteAllText(Path.Combine(gameAssets, "Dialogue", "npc.csv"), "NodeID,NPC,Line\nN1,Guard,Hello\n");
            File.WriteAllText(Path.Combine(gameDir, "game.yml"), """
            name: TestIsland
            title: Test Island
            entryMap: RedactedBay
            maps:
              - RedactedBay
            skipGeneratedTextures: true
            stripDevTools: true
            """);

            AssetPaths.ClearOverlays();
            AssetPaths.BaseRoot = baseAssets;

            var manifest = GameManifest.Load(gameDir);
            var report = ReleaseBaker.Bake(new BakeOptions
            {
                Manifest = manifest,
                OutputDirectory = outDir,
                SkipGeneratedTextures = true,
                StripDevTools = true
            });

            Assert.Equal(1, report.MapsCopied);
            Assert.True(File.Exists(Path.Combine(outDir, "Assets", "Maps", "RedactedBay.yml")));
            Assert.False(File.Exists(Path.Combine(outDir, "Assets", "Maps", "UnusedPlanet.yml")));

            // Reachable model & custom texture kept; unused tank & CAD skipped
            Assert.True(File.Exists(Path.Combine(outDir, "Assets", "Models", "crate.glb")));
            Assert.False(File.Exists(Path.Combine(outDir, "Assets", "Models", "tank.glb")));
            Assert.False(File.Exists(Path.Combine(outDir, "Assets", "Models", "tank.step")));
            Assert.True(File.Exists(Path.Combine(outDir, "Assets", "Textures", "Custom", "poster.png")));

            // Procedurally generated textures SKIPPED to save pack space!
            Assert.False(File.Exists(Path.Combine(outDir, "Assets", "Textures", "Ground", "grass_detail.png")));
            Assert.False(File.Exists(Path.Combine(outDir, "Assets", "Textures", "Trims", "arch_town.png")));
            Assert.Equal(2, report.GeneratedTextureFilesSkipped);
            Assert.True(report.SkippedGeneratedBytes >= 8192);

            // Dialogue CSV copied & UnusedTank stripped from baked Entities.yml
            Assert.True(File.Exists(Path.Combine(outDir, "Assets", "Dialogue", "npc.csv")));
            string bakedEntities = File.ReadAllText(Path.Combine(outDir, "Assets", "Prototypes", "Entities.yml"));
            Assert.Contains("IslandCrate", bakedEntities);
            Assert.DoesNotContain("UnusedTank", bakedEntities);
        }
        finally
        {
            GameManifest.ResetActive();
            AssetPaths.BaseRoot = oldBase;
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    // Hardcoded prototype ID used to verify binary #US string-literal cascading in ReleaseBaker.
    private const string HardcodedBinaryEntityId = "HardcodedSecretMacGuffin";

    [Fact]
    public void ReleaseBaker_CascadesFromHardcodedBinaryStrings_AndExcludesEngineDefaultMaps()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "asswipe_baker_bin_" + Guid.NewGuid().ToString("N"));
        string baseAssets = Path.Combine(tempRoot, "BaseAssets");
        string gameDir = Path.Combine(tempRoot, "MyGame");
        string gameAssets = Path.Combine(gameDir, "Assets");
        string outDir = Path.Combine(tempRoot, "Dist");
        string oldBase = AssetPaths.BaseRoot;
        try
        {
            Directory.CreateDirectory(Path.Combine(baseAssets, "Maps"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Prototypes"));
            Directory.CreateDirectory(Path.Combine(baseAssets, "Models"));
            Directory.CreateDirectory(Path.Combine(gameAssets, "Maps"));

            // Construct the unreferenced ID dynamically so the test assembly itself does not embed it in #US!
            string unrefId = string.Concat("Unref", "Prop", 999);
            string unrefModel = string.Concat("un", "used.glb");

            File.WriteAllText(Path.Combine(baseAssets, "Maps", "EngineDefaultMap.yml"), "name: EngineDefault\n");
            File.WriteAllText(Path.Combine(gameAssets, "Maps", "OnlyGameMap.yml"), "name: OnlyGameMap\n");
            File.WriteAllText(Path.Combine(baseAssets, "Models", "macguffin.glb"), "MACGUFFIN");
            File.WriteAllText(Path.Combine(baseAssets, "Models", unrefModel), "UNUSED");

            File.WriteAllText(Path.Combine(baseAssets, "Prototypes", "Items.yml"),
                "- type: entity\n  id: " + HardcodedBinaryEntityId + "\n  components:\n  - type: Mesh\n    model: Assets/Models/macguffin.glb\n\n" +
                "- type: entity\n  id: " + unrefId + "\n  components:\n  - type: Mesh\n    model: Assets/Models/" + unrefModel + "\n");

            File.WriteAllText(Path.Combine(gameDir, "game.yml"), """
            name: BinaryScanTest
            title: Binary Scan Test
            skipGeneratedTextures: true
            """);

            AssetPaths.ClearOverlays();
            AssetPaths.BaseRoot = baseAssets;
            var manifest = GameManifest.Load(gameDir);

            var report = ReleaseBaker.Bake(new BakeOptions
            {
                Manifest = manifest,
                OutputDirectory = outDir,
                BinaryPathsToScan = { typeof(GameLayerDialogueRoutineBakerTests).Assembly.Location }
            });

            // Only the game's map is copied; engine default map is excluded
            Assert.Equal(1, report.MapsCopied);
            Assert.True(File.Exists(Path.Combine(outDir, "Assets", "Maps", "OnlyGameMap.yml")));
            Assert.False(File.Exists(Path.Combine(outDir, "Assets", "Maps", "EngineDefaultMap.yml")));

            // Hardcoded binary literal "HardcodedSecretMacGuffin" cascaded to its .glb model; unreferenced prop was stripped!
            Assert.True(File.Exists(Path.Combine(outDir, "Assets", "Models", "macguffin.glb")));
            Assert.False(File.Exists(Path.Combine(outDir, "Assets", "Models", unrefModel)));
            string bakedItems = File.ReadAllText(Path.Combine(outDir, "Assets", "Prototypes", "Items.yml"));
            Assert.Contains(HardcodedBinaryEntityId, bakedItems);
            Assert.DoesNotContain(unrefId, bakedItems);
        }
        finally
        {
            GameManifest.ResetActive();
            AssetPaths.BaseRoot = oldBase;
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void WriteMinimalTopicsXlsx(string path)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        AddEntry(zip, "xl/workbook.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets><sheet name="Topics" sheetId="1" r:id="rId1"/></sheets>
            </workbook>
            """);
        AddEntry(zip, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
            </Relationships>
            """);
        AddEntry(zip, "xl/worksheets/sheet1.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1">
                  <c r="A1" t="inlineStr"><is><t>ID</t></is></c>
                  <c r="B1" t="inlineStr"><is><t>DisplayName</t></is></c>
                  <c r="C1" t="inlineStr"><is><t>StartingKnown</t></is></c>
                </row>
                <row r="2">
                  <c r="A2" t="inlineStr"><is><t>Island 2</t></is></c>
                  <c r="B2" t="inlineStr"><is><t>Island 2</t></is></c>
                  <c r="C2" t="inlineStr"><is><t>true</t></is></c>
                </row>
              </sheetData>
            </worksheet>
            """);
    }

    private static void AddEntry(ZipArchive zip, string entryName, string content)
    {
        var e = zip.CreateEntry(entryName);
        using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
        sw.Write(content.Trim());
    }
}
