using System.Collections;
using System.Numerics;
using Arch.Core;
using Arch.Core.Extensions;
using Asswipe.Client.Components.UI;
using Asswipe.Client.Engine;
using Asswipe.Client.Systems.Hands;
using Asswipe.Client.Systems.Inventory;
using Asswipe.Client.Systems.Machines;
using Asswipe.Client.Systems.UI.Screens;
using Asswipe.Engine;
using Asswipe.Engine.Extensions;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Building;
using Asswipe.Shared.Components.Economy;
using Asswipe.Shared.Components.Inventory;
using Asswipe.Shared.Components.Machines;
using Asswipe.Shared.Components.UI;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Data.Building;
using Asswipe.Shared.Machines;
using Asswipe.Shared.Prototypes.Building;
using Asswipe.Shared.Systems;
using Asswipe.Shared.Systems.Building;
using Asswipe.Shared.Systems.Economy;
using Asswipe.Shared.Systems.Machines;
using Silk.NET.Input;
using Silk.NET.Maths;
using static Asswipe.IntegrationTests.Scenarios.ScenarioApp;

namespace Asswipe.IntegrationTests.Scenarios;

/// <summary>Writes notes on a PDA, moves its chip to another one, and prints a new chip.</summary>
[Scenario("chips", Small = true)]
public static class ChipScenarios
{
    internal static IEnumerable Wait(float seconds)
    {
        for (float t = 0; t < seconds; t += LastDelta) yield return null;
    }

    internal static Entity ScreenOf(Entity machine)
    {
        var found = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<PageScreenComponent, MachineIndicatorComponent>(), (Entity e, ref MachineIndicatorComponent on) => { if (on.Machine == machine) found = e; });
        return found;
    }

    internal static string Says(Entity machine) => ScreenOf(machine) is var s && s != Entity.Null ? string.Join(" | ", s.Get<PageScreenComponent>().Shown.Select(r => r.Text)) : "no screen";

    internal static bool Touch(Entity machine, string text)
    {
        var screen = ScreenOf(machine).Get<PageScreenComponent>();
        return screen.Press(screen.Shown.FindIndex(r => r.Text.Contains(text)));
    }

    static IEnumerable<string> TextsOf(Entity panel) => panel.Get<WidgetComponent>().Children.Select(row => row.Get<WidgetTextComponent>().Text);

    /// <summary>Clicks a line of a screen's picture, as the mouse would.</summary>
    static bool Click(Entity panel, string text)
    {
        var row = panel.Get<WidgetComponent>().Children.FirstOrDefault(r => r.Get<WidgetTextComponent>().Text.Contains(text), Entity.Null);
        if (row == Entity.Null) return false;
        var ev = new WidgetClickedEvent(row, row.Get<WidgetClickActionComponent>().Action);
        EventBus.Send(ref ev);
        return true;
    }

    internal static Entity Named(string name)
    {
        var found = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<WidgetComponent, WidgetTextComponent>(), (Entity e, ref WidgetComponent w) => { if (w.Name == name) found = e; });
        return found;
    }

    internal static Entity Spawn(string prototype) => C.PrototypeManager.SpawnFromPrototype(prototype);

    internal static bool Holds(Entity who, Entity item) => HandsSystem.All(who).Any(h => HandsSystem.Held(h) == item);

    /// <summary>Picks something up and waits until it is in a hand.</summary>
    internal static IEnumerable Hold(Entity who, Entity item)
    {
        item.Get<TransformComponent>().Position = who.Get<TransformComponent>().Position;
        Sys<HandReachSystem>().Grab(who, item);
        for (float t = 0; t < 3f && !Holds(who, item); t += LastDelta) yield return null;
    }

    internal static IEnumerable Press(Key key)
    {
        Input.InjectKey(key, true);
        yield return null;
        yield return null;
        Input.InjectKey(key, false);
        yield return null;
    }

    public static IEnumerator Run()
    {
        for (int i = 0; i < 5; i++) yield return null;
        var sp = Sys<SinglePlayerSystem>();
        bool playing = sp.PlayOnGround("Station");
        for (int i = 0; i < 10; i++) yield return null;
        var player = sp.PlayerEntity;
        Report.Check("load", playing && player != Entity.Null, sp.LastError ?? "");
        if (player == Entity.Null) yield break;

        // ------------------------------------------------------------------ writing a note
        var pda = Spawn("Pda");
        foreach (var _ in Hold(player, pda)) yield return null;
        bool held = Holds(player, pda);
        foreach (var _ in Wait(0.4f)) yield return null;
        Report.Check("pda.starts", held && Says(pda).Contains("NOTHING HERE YET"), Says(pda));

        var panel = Sys<DevicePanelSystem>();
        foreach (var _ in Press(Key.I)) yield return null;
        bool open = panel.IsOpen;
        foreach (var _ in Wait(0.4f)) yield return null;
        var picture = Sys<PageScreenViewSystem>().PanelOf(ScreenOf(pda));
        var lifted = picture.Get<WorldPanelComponent>();
        Report.Check("pda.lifts", lifted.InFront && lifted.Clickable && lifted.Size.Y > ScreenOf(pda).Get<PageScreenComponent>().Size.Y * 2f, $"in front {lifted.InFront}, {lifted.Size} m");
        bool touched = Click(picture, "NEW NOTE");
        foreach (var _ in Wait(0.4f)) yield return null;
        bool blocked = Input.IsKeyboardCapturedByUi;
        var field = Named("Typing");
        if (field != Entity.Null) field.Get<WidgetTextComponent>().Text = "Door code 4417";
        foreach (var _ in Wait(1.5f)) yield return null;
        Report.Check("pda.writes", open && touched && blocked && Says(pda).Contains("Door code 4417_"), $"open {open}, touched {touched}, keyboard taken {blocked}: {Says(pda)}");

        Touch(pda, "DONE");
        foreach (var _ in Wait(0.4f)) yield return null;
        bool free = !Input.IsKeyboardCapturedByUi;
        foreach (var _ in Press(Key.I)) yield return null;
        foreach (var _ in Wait(0.4f)) yield return null;
        var panelOn = picture.Get<WorldPanelComponent>();
        double off = Vector3.Distance(panelOn.At.Center.ToFloat(), SkeletonHierarchy.ComputeWorldMatrix(pda).GetTranslation().ToFloat());
        bool written = TextsOf(picture).Any(t => t.Contains("Door code 4417"));
        Report.Check("pda.shows", free && !panel.IsOpen && Says(pda).StartsWith("NOTES: 1 | Door code 4417") && written && !panelOn.InFront && off < 0.03, $"keyboard free {free}, written on it {written}, {off:0.000} m from it: {Says(pda)}");

        // ------------------------------------------------------------------ its chip in another one
        var sockets = Sys<ChipSocketSystem>();
        var chip = sockets.Eject(player, pda);
        foreach (var _ in Wait(0.3f)) yield return null;
        bool dark = Says(pda) == "";
        var other = Spawn("Pda");
        other.Get<TransformComponent>().Position = player.Get<TransformComponent>().Position;
        foreach (var _ in Wait(0.3f)) yield return null;
        bool full = chip != Entity.Null && !sockets.Insert(player, chip, other);
        var blank = sockets.Eject(player, other);
        if (blank != Entity.Null) { Sys<HandsSystem>().LetGo(player, blank); sockets.DespawnEntity(blank); }
        foreach (var _ in Wait(5.2f)) yield return null; // longer than it takes to clear away minds nobody has
        bool moved = chip != Entity.Null && sockets.Insert(player, chip, other);
        foreach (var _ in Wait(0.4f)) yield return null;
        int minds = 0;
        C.World.Query(new QueryDescription().WithAll<PdaChipComponent>(), (Entity _) => minds++);
        Report.Check("chip.moves", dark && full && moved && Says(other).Contains("Door code 4417"), $"dark {dark}, a full socket refuses {full}, moved {moved}, {minds} minds: {Says(other)}");

        // ------------------------------------------------------------------ printing one
        var printer = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<ChipPrinterComponent>(), (Entity e) => printer = e);
        Report.Check("printer.short", printer != Entity.Null && Says(printer).Contains("PDA chip") && Says(printer).Contains("NEEDS 2 METAL, HAS 0"), Says(printer));
        if (printer == Entity.Null) yield break;

        Sys<HandsSystem>().LetGo(player, pda);
        var scrap = Spawn("MetalScrap");
        int had = scrap.Get<BuildMaterialComponent>().Count;
        foreach (var _ in Hold(player, scrap)) yield return null;
        Sys<HopperSystem>().Feed(player, printer);
        foreach (var _ in Wait(0.4f)) yield return null;
        string fed = Says(printer);
        Touch(printer, "NEXT");
        foreach (var _ in Wait(0.4f)) yield return null;
        string next = Says(printer);
        Touch(printer, "BEFORE");
        foreach (var _ in Wait(0.4f)) yield return null;
        Touch(printer, "+ PRINT");
        foreach (var _ in Wait(1f)) yield return null;
        string busy = Says(printer);
        Report.Check("printer.prints", !scrap.IsAlive() && fed.Contains($"METAL 2 OF {had}") && next.Contains("Printer chip") && busy.StartsWith("PRINTING | PDA chip"), $"{fed}; {next}; {busy}");

        printer.Get<ChipPrinterComponent>().Spent += 8.7f;
        foreach (var _ in Wait(1f)) yield return null;
        var made = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<BoardPartItemComponent, TransformComponent>(), (Entity e, ref BoardPartItemComponent part) => { if (part.Chip == "PdaChip") made = e; });
        double high = made == Entity.Null ? 0 : made.Get<TransformComponent>().Position.Y;
        Report.Check("printer.done", made != Entity.Null && high > 0.9 && printer.Get<ChipPrinterComponent>().Metal == had - 2 && Says(printer).Contains($"METAL 2 OF {had - 2}"), $"chip at {high:0.00} m: {Says(printer)}");

        // ------------------------------------------------------------------ at the machine: the cursor touches the screen
        var place = printer.Get<TransformComponent>();
        player.Get<TransformComponent>().Position = place.Position + Vector3.Transform(new Vector3(0f, 0f, 1.1f), place.Rotation).ToDouble();
        bool entered = MachineInteraction.TryEnter(C.World, player, printer, out string why);
        foreach (var _ in Wait(0.6f)) yield return null;
        var screen = ScreenOf(printer);
        var view = screen.Get<PageScreenComponent>();
        int row = view.Shown.FindIndex(r => r.Text.Contains("NEXT"));
        if (entered)
        {
            var middle = MachineCursor.PanelPoint(printer.Get<TransformComponent>(), printer.Get<MachineComponent>(), screen.Get<MachineIndicatorComponent>().Pivot);
            player.Get<MachineOperatorComponent>().Cursor = middle + new Vector2(0f, (0.5f - (row + 0.5f) / view.Rows) * view.Size.Y);
            foreach (var _ in Press(Key.J)) yield return null; // the other attack button
        }
        foreach (var _ in Wait(0.4f)) yield return null;
        Report.Check("printer.touch", entered && Says(printer).Contains("Printer chip"), $"entered {entered} {why}, row {row}: {Says(printer)}");

        // ------------------------------------------------------------------ a machine people built: a keyboard wired to a chip
        MachineInteraction.Exit(C.World, player);
        var shell = Spawn("MachineShell");
        var spot = place.Position + Vector3.Transform(new Vector3(2f, 0f, 0f), place.Rotation).ToDouble();
        shell.Get<TransformComponent>().Position = spot;
        shell.Get<TransformComponent>().Rotation = place.Rotation;
        shell.Get<MachineShellComponent>().Fittings.AddRange([
            new MachineFitting { At = new Vector2(-0.2f, 0.81f), State = FittingState.Fixed, Item = "PageScreenDoodad" },
            new MachineFitting { At = new Vector2(0.2f, 0.81f), State = FittingState.Fixed, Item = "KeyboardDoodad" }]);
        var chipPart = new BoardPart { Id = "chip", Kind = BoardPartKind.Chip, Chip = "PdaChip" };
        foreach (var (pin, net) in new[] { ("power", "power"), ("screen", "screen_in_1"), ("mouse", "mouse_1") }) chipPart.Pins[pin] = net;
        var parts = new List<BoardPart> { new() { Id = "battery", Kind = BoardPartKind.Source, Value = 1.2f, Out = "power" }, chipPart };
        Sys<KeyboardSystem>().AddComponent(shell, new BoardComponent { Parts = parts });
        foreach (var _ in Wait(0.4f)) yield return null;
        Touch(shell, "NEW NOTE");
        foreach (var _ in Wait(0.4f)) yield return null;
        player.Get<TransformComponent>().Position = spot + Vector3.Transform(new Vector3(0f, 0f, 1.1f), place.Rotation).ToDouble();
        bool there = MachineInteraction.TryEnter(C.World, player, shell, out why);
        foreach (var _ in Wait(0.6f)) yield return null;

        var keyboards = Sys<KeyboardSystem>();
        void PointAtKeyboard()
        {
            if (player.Has<MachineOperatorComponent>())
                player.Get<MachineOperatorComponent>().Cursor = MachineCursor.PanelPoint(shell.Get<TransformComponent>(), shell.Get<MachineComponent>(), new Vector3(0.2f, 0.81f, 0.51f));
        }
        PointAtKeyboard();
        foreach (var _ in Press(Key.J)) yield return null;
        foreach (var _ in Wait(0.3f)) yield return null;
        bool used = keyboards.Used != Entity.Null && Input.IsKeyboardCapturedByUi;
        void Type(string text) { var bar = Named("Typing"); if (bar != Entity.Null) bar.Get<WidgetTextComponent>().Text = text; }
        Type("ab");
        foreach (var _ in Wait(0.6f)) yield return null;
        bool unwired = !Says(shell).Contains("ab");
        chipPart.Pins["keys"] = "keys_2";
        shell.Get<BoardComponent>().Logic = null;
        foreach (var _ in Wait(0.3f)) yield return null;
        Type("hello");
        foreach (var _ in Wait(0.8f)) yield return null;
        Report.Check("keyboard.types", there && used && unwired && Says(shell).Contains("hello_"), $"entered {there} {why}, keyboard taken {used}, nothing without a wire {unwired}: {Says(shell)}");

        foreach (var _ in Press(Key.Escape)) yield return null;
        foreach (var _ in Wait(0.3f)) yield return null;
        Report.Check("keyboard.stops", keyboards.Used == Entity.Null && !Input.IsKeyboardCapturedByUi, $"used {keyboards.Used != Entity.Null}, keyboard taken {Input.IsKeyboardCapturedByUi}");
        MachineInteraction.Exit(C.World, player);
        keyboards.DespawnEntity(shell);
        foreach (var step in Vending(player, spot, place.Rotation)) yield return step;
        sp.Leave();
    }

    /// <summary>The vending machine: its numpad pressed with the hand, coins put in and taken back, and what its chip answers.</summary>
    static IEnumerable Vending(Entity player, Vector3D<double> spot, Quaternion turn)
    {
        var machine = Spawn("VendingMachine");
        machine.Get<TransformComponent>().Position = spot;
        machine.Get<TransformComponent>().Rotation = turn;
        foreach (var _ in Wait(0.4f)) yield return null;
        Entity Control<T>()
        {
            var found = Entity.Null;
            C.World.Query(new QueryDescription().WithAll<T, MachineControlComponent>(), (Entity e, ref MachineControlComponent on) => { if (on.Machine == machine) found = e; });
            return found;
        }
        int Items(string slot) { int stock = machine.Get<VendingComponent>().Slots!.Single(s => s.Item == slot).Stock; return stock; }
        IEnumerable Click(Vector3 at)
        {
            if (!player.Has<MachineOperatorComponent>()) yield break;
            player.Get<MachineOperatorComponent>().Cursor = MachineCursor.PanelPoint(machine.Get<TransformComponent>(), machine.Get<MachineComponent>(), at);
            foreach (var _ in Press(Key.J)) yield return null;
            foreach (var _ in Wait(0.4f)) yield return null;
        }
        IEnumerable Type(params string[] labels)
        {
            foreach (string label in labels)
            {
                var pad = Control<NumpadComponent>().Get<NumpadComponent>();
                int key = pad.Keys.FindIndex(k => k.Label == label);
                var at = Control<NumpadComponent>().Get<MachineControlComponent>().Pivot + new Vector3((key % 3 - 1) * 0.05f, (1.5f - key / 3) * 0.05f, 0f);
                foreach (var _ in Click(at)) yield return null;
            }
        }
        var worth = Sys<WorthSystem>();
        string Credit() => worth.Write(Control<CoinHolderComponent>().Get<CoinHolderComponent>().Credit, "OldEnglish");
        // Everything in a cash box, in farthings.
        int Boxed(Entity box) { int all = 0; foreach (var entry in box.Get<InventoryGridComponent>().Entries ?? []) all += (int)MathF.Round(worth.In(entry.Item, "OldEnglish") * 100f); return all; }

        // Coins go in from a hand.
        var purse = Spawn("ShillingCoin");
        purse.Get<CoinComponent>().Count = 10;
        foreach (var _ in Hold(player, purse)) yield return null;
        bool held = Holds(player, purse);

        player.Get<TransformComponent>().Position = spot + Vector3.Transform(new Vector3(0f, 0f, 1.1f), turn).ToDouble();
        bool entered = MachineInteraction.TryEnter(C.World, player, machine, out string why);
        foreach (var _ in Wait(0.6f)) yield return null;
        Report.Check("vending.starts", entered && Says(machine).StartsWith("TYPE A NUMBER") && Says(machine).Contains("MONEY 0d"), $"entered {entered} {why}: {Says(machine)}");
        if (!entered) yield break;

        foreach (var _ in Type("7", "OK")) yield return null;
        Report.Check("vending.wrong", Says(machine).Contains("NOTHING IS NUMBER 7"), Says(machine));

        int knives = Items("VendedKnife"), canteens = Items("VendedCanteen");
        foreach (var _ in Type("2")) yield return null;
        string priced = Says(machine);
        foreach (var _ in Type("OK")) yield return null;
        string broke = Says(machine);
        var slot = Control<CoinHolderComponent>().Get<MachineControlComponent>().Pivot;
        foreach (var _ in Click(slot)) yield return null;
        var box = Control<CashBoxComponent>();
        int filled = Boxed(box), first = box.Get<CashBoxComponent>().Float.Sum(f => (int)MathF.Round(worth.In(f.Key, "OldEnglish") * 100f) * f.Value);
        Report.Check("vending.coins", held && !Holds(player, purse) && filled == first + 480 && Says(machine).Contains("MONEY 10s"), $"held {held}, {first} and then {filled} farthings in it: {Says(machine)}");
        foreach (var _ in Type("OK")) yield return null;
        Report.Check("vending.short", priced.Contains("PRICE £1 10d") && broke.Contains("NOT ENOUGH MONEY") && Says(machine).Contains("NOT ENOUGH MONEY") && Credit() == "10s" && Items("VendedKnife") == knives,
            $"{priced}; {broke}; with {Credit()}: {Says(machine)}");

        foreach (var _ in Type("1", "OK")) yield return null;
        string sold = Says(machine);
        foreach (var _ in Type("OK")) yield return null; // OK alone buys nothing
        Report.Check("vending.sells", sold.Contains("THANK YOU") && sold.Contains("MONEY LEFT 1s 8d") && Credit() == "1s 8d" && Boxed(box) == filled && Items("VendedCanteen") == canteens - 1 && machine.Get<VendingComponent>().Sold == 1,
            $"{Credit()} left to spend, {Boxed(box)} farthings in it, {canteens - Items("VendedCanteen")} sold: {sold}");

        machine.Get<VendingComponent>().Slots!.Single(s => s.Code == 1).Stock = 0;
        foreach (var _ in Type("3", "<", "1", "OK")) yield return null;
        Report.Check("vending.empty", Says(machine).Contains("NUMBER 1 IS SOLD OUT") && Credit() == "1s 8d", Says(machine));

        int loose = 0;
        foreach (var _ in Click(slot)) yield return null;
        C.World.Query(new QueryDescription().WithAll<CoinComponent, TransformComponent>().WithNone<StoredMeshComponent>(), (Entity e, ref TransformComponent t) =>
        {
            if ((t.Position - spot).Length < 3) loose += (int)MathF.Round(worth.In(e, "OldEnglish") * 100f);
        });
        Report.Check("vending.change", Credit() == "0d" && loose == 80 && Boxed(box) == filled - 80 && Says(machine).Contains("MONEY 0d"), $"{loose} farthings came out: {Says(machine)}");

        // ------------------------------------------------------------------ the cash box
        foreach (var _ in Click(slot)) yield return null;
        bool shut = CashBoxSystem.OpenFor(C.World, player) == Entity.Null && !box.Get<InventoryGridComponent>().IsOpen;
        IEnumerable Pulse()
        {
            machine.Get<BoardComponent>().Probes = new() { ["unlock"] = 0.3f }; // as the pulser does
            foreach (var _ in Wait(0.6f)) yield return null;
        }
        foreach (var _ in Pulse()) yield return null;
        bool unlocked = box.Get<CashBoxComponent>().Unlocked;
        foreach (var _ in Click(slot)) yield return null;
        foreach (var _ in Wait(0.2f)) yield return null;
        bool shown = false;
        C.World.Query(new QueryDescription().WithAll<WidgetTextComponent>(), (ref WidgetTextComponent t) => shown |= t.Text.EndsWith(" x 1s"));
        var bags = Sys<BagGridSystem>();
        var shillings = box.Get<InventoryGridComponent>().Entries!.First(e => e.Item.Get<WorthComponent>().Amount == 0.48f);
        int before = Boxed(box), there = (int)MathF.Round(worth.In(shillings.Item, "OldEnglish") * 100f);
        bool robbed = CashBoxSystem.OpenFor(C.World, player) == box && bags.UseBox(player, box, shillings.X, shillings.Y) && Holds(player, shillings.Item) &&
            !shillings.Item.Has<StoredMeshComponent>() && Boxed(box) == before - there;
        bool back = bags.UseBox(player, box, 5, 3) && Boxed(box) == before && !Holds(player, shillings.Item);
        Report.Check("cash.locked", shut, $"open {box.Get<InventoryGridComponent>().IsOpen} before the pulse");
        Report.Check("cash.robbed", unlocked && shown && robbed && back, $"unlocked {unlocked}, shown {shown}, {there} farthings taken {robbed}, put back {back}");
        foreach (var _ in Pulse()) yield return null;
        Report.Check("cash.locks", !box.Get<CashBoxComponent>().Unlocked && CashBoxSystem.OpenFor(C.World, player) == Entity.Null && !bags.UseBox(player, box, 0, 0), "after another pulse");
        MachineInteraction.Exit(C.World, player);

        // The same parts in a shell, by their numbered hooks.
        var shell = Spawn("MachineShell");
        shell.Get<TransformComponent>().Position = spot + new Vector3D<double>(3, 0, 0);
        shell.Get<MachineShellComponent>().Fittings.AddRange([
            new MachineFitting { At = new Vector2(-0.2f, 0.81f), State = FittingState.Fixed, Item = "NumpadDoodad" },
            new MachineFitting { At = new Vector2(0.2f, 0.81f), State = FittingState.Fixed, Item = "CoinHolderDoodad" }]);
        foreach (var _ in Wait(0.3f)) yield return null;
        var (sources, sinks) = BoardTerminals.Of(C.World, shell);
        Report.Check("vending.built", sources.Contains("keys_1") && sources.Contains("coins_2") && sinks.Contains("take_2") && sinks.Contains("unlock_2"), $"{string.Join(", ", sources)} out, {string.Join(", ", sinks)} in");

        // Unscrewed and put back, the holder keeps its coins.
        var fittings = Sys<MachineFittingSystem>();
        var penny = Spawn("PennyCoin");
        foreach (var _ in Hold(player, penny)) yield return null;
        Sys<CashBoxSystem>().Press(player, fittings.Fitted(shell, 1));
        bool paid = Boxed(fittings.Fitted(shell, 1)) == 4;
        var fit = new BuildStepPrototype { Shell = ShellWork.Fit };
        var hole = shell.Get<TransformComponent>().Position + Vector3.Transform(new Vector3(0.2f, 0.81f, shell.Get<MachineShellComponent>().Max.Z), shell.Get<TransformComponent>().Rotation).ToDouble();
        var steps = Sys<MachineShellSystem>();
        steps.Finish(player, shell, hole, new BuildMove(fit, true), Entity.Null, shell.Get<TransformComponent>().Position);
        foreach (var _ in Wait(0.3f)) yield return null;
        var holder = Entity.Null;
        C.World.Query(new QueryDescription().WithAll<DoodadItemComponent, InventoryGridComponent>(), (Entity e) => holder = e);
        bool kept = holder != Entity.Null && Boxed(holder) == 4 && !holder.Get<InventoryGridComponent>().IsOpen && penny.IsAlive() && penny.Has<StoredMeshComponent>();
        if (holder != Entity.Null) steps.Finish(player, shell, hole, new BuildMove(fit, false), holder, default);
        foreach (var _ in Wait(0.3f)) yield return null;
        bool refitted = !holder.IsAlive() && Boxed(fittings.Fitted(shell, 1)) == 4;
        Report.Check("cash.kept", paid && kept && refitted, $"paid {paid}, in the loose one {kept}, back in the machine {refitted}");
    }
}
