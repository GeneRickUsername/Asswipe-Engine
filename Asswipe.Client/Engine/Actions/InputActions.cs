using System.Text;
using Silk.NET.Input;
using YamlDotNet.Serialization;

namespace Asswipe.Client.Engine.Actions;

/// <summary>
/// The action-based input layer: logical <see cref="GameAction"/>s mapped to up to <see cref="SlotsPerAction"/> keys or
/// mouse buttons each. Gameplay, movement and combat systems read actions (<see cref="IsDown"/>, <see cref="IsPressed"/>,
/// <see cref="IsReleased"/>, <see cref="Axis"/>) and never raw keys, so Options > Controls can rebind everything.
///
/// <para>Queries follow the same rules as <see cref="Input"/>'s gameplay queries: keys read as up while a text field,
/// a menu or the console has the keyboard; mouse buttons read as up while the cursor is over a widget or a menu is open.</para>
///
/// <para>Bindings are loaded lazily from <see cref="ConfigPath"/> (YAML, written by <see cref="Save"/>), falling back to
/// the defaults for any action the file leaves out or can't parse. <see cref="Revision"/> changes on every edit so views
/// (the Controls menu, HUD key hints) can refresh.</para>
/// </summary>
public static class InputActions
{
    public const int SlotsPerAction = 2;
    public const int FileVersion = 3;

    /// <summary>When true (default), pressing Crouch toggles crouch on/off; when false, Crouch requires holding the key. Configurable in Options > Controls.</summary>
    public static bool CrouchToggle { get; private set; } = true;

    private static readonly ActionInfo[] Infos = BuildInfos();
    private static readonly InputBinding[,] Bindings = new InputBinding[Infos.Length, SlotsPerAction];
    private static bool _loaded;
    private static string? _configPath;

    /// <summary>Every action in menu order.</summary>
    public static IReadOnlyList<ActionInfo> All => Infos;

    /// <summary>Menu categories in order.</summary>
    public static readonly string[] Categories = { "Movement", "Maneuvers", "Combat", "Firearm", "Camera", "Voice", "Interface", "Editor" };

    /// <summary>Bumped on every change (rebind, clear, reset, load).</summary>
    public static int Revision { get; private set; }

    /// <summary>Last load/save problem (empty when fine).</summary>
    public static string LastError { get; private set; } = string.Empty;

    /// <summary>
    /// Where the bindings are saved: <c>&lt;user config&gt;/AsswipeEngine/keybinds.yml</c> (~/.config on Linux, %APPDATA% on
    /// Windows) unless set (tests point it at a temporary file). Setting it reloads from the new path on next use.
    /// </summary>
    public static string ConfigPath
    {
        get => _configPath ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "AsswipeEngine", "keybinds.yml");
        set { _configPath = value; _loaded = false; }
    }

    public static ActionInfo Info(GameAction action) => Infos[(int)action];

    // =========================================================================================================
    // Queries
    // =========================================================================================================

    public static bool IsDown(GameAction action)
    {
        EnsureLoaded();
        for (int s = 0; s < SlotsPerAction; s++)
            if (Down(Bindings[(int)action, s])) return true;
        return false;
    }

    public static bool IsPressed(GameAction action)
    {
        EnsureLoaded();
        for (int s = 0; s < SlotsPerAction; s++)
            if (Pressed(Bindings[(int)action, s])) return true;
        return false;
    }

    public static bool IsReleased(GameAction action)
    {
        EnsureLoaded();
        for (int s = 0; s < SlotsPerAction; s++)
            if (Released(Bindings[(int)action, s])) return true;
        return false;
    }

    /// <summary>-1, 0 or +1 from a pair of held actions.</summary>
    public static float Axis(GameAction negative, GameAction positive) => (IsDown(positive) ? 1f : 0f) - (IsDown(negative) ? 1f : 0f);

    /// <summary>
    /// Editor-screen query: ignores <see cref="Input.IsGameplayBlockedByUi"/> (which is true while any editor screen is open)
    /// while still respecting UI text-field focus (<see cref="Input.IsKeyboardCapturedByUi"/>) and UI mouse capture
    /// (<see cref="Input.IsMouseCapturedByUi"/>).
    /// </summary>
    public static bool IsDownInEditor(GameAction action)
    {
        EnsureLoaded();
        for (int s = 0; s < SlotsPerAction; s++)
            if (DownInEditor(Bindings[(int)action, s])) return true;
        return false;
    }

    /// <summary>Edge-press version of <see cref="IsDownInEditor"/> for editor viewport and playback shortcuts.</summary>
    public static bool IsPressedInEditor(GameAction action)
    {
        EnsureLoaded();
        for (int s = 0; s < SlotsPerAction; s++)
            if (PressedInEditor(Bindings[(int)action, s])) return true;
        return false;
    }

    /// <summary>Edge-release version of <see cref="IsDownInEditor"/>.</summary>
    public static bool IsReleasedInEditor(GameAction action)
    {
        EnsureLoaded();
        for (int s = 0; s < SlotsPerAction; s++)
            if (ReleasedInEditor(Bindings[(int)action, s])) return true;
        return false;
    }

    private static bool MouseBlocked => Input.IsMouseCapturedByUi || Input.IsGameplayBlockedByUi;

    private static bool Down(InputBinding b) => b.Kind switch
    {
        BindingKind.Key => Input.IsKeyDown(b.Key),
        BindingKind.Mouse => !MouseBlocked && Input.IsMouseButtonDown(b.Button),
        _ => false,
    };

    private static bool Pressed(InputBinding b) => b.Kind switch
    {
        BindingKind.Key => Input.IsKeyPressed(b.Key),
        BindingKind.Mouse => !MouseBlocked && Input.IsMouseButtonPressed(b.Button),
        _ => false,
    };

    private static bool Released(InputBinding b) => b.Kind switch
    {
        BindingKind.Key => Input.IsKeyReleased(b.Key),
        BindingKind.Mouse => !MouseBlocked && Input.IsMouseButtonReleased(b.Button),
        _ => false,
    };

    private static bool DownInEditor(InputBinding b) => b.Kind switch
    {
        BindingKind.Key => !Input.IsKeyboardCapturedByUi && Input.IsKeyDownRaw(b.Key),
        BindingKind.Mouse => !Input.IsMouseCapturedByUi && Input.IsMouseButtonDown(b.Button),
        _ => false,
    };

    private static bool PressedInEditor(InputBinding b) => b.Kind switch
    {
        BindingKind.Key => !Input.IsKeyboardCapturedByUi && Input.IsKeyPressedRaw(b.Key),
        BindingKind.Mouse => !Input.IsMouseCapturedByUi && Input.IsMouseButtonPressed(b.Button),
        _ => false,
    };

    private static bool ReleasedInEditor(InputBinding b) => b.Kind switch
    {
        BindingKind.Key => !Input.IsKeyboardCapturedByUi && Input.IsKeyReleasedRaw(b.Key),
        BindingKind.Mouse => !Input.IsMouseCapturedByUi && Input.IsMouseButtonReleased(b.Button),
        _ => false,
    };

    // =========================================================================================================
    // Bindings
    // =========================================================================================================

    public static InputBinding Get(GameAction action, int slot)
    {
        EnsureLoaded();
        return slot is >= 0 and < SlotsPerAction ? Bindings[(int)action, slot] : InputBinding.None;
    }

    public static IEnumerable<InputBinding> GetAll(GameAction action)
    {
        EnsureLoaded();
        for (int s = 0; s < SlotsPerAction; s++)
            if (!Bindings[(int)action, s].IsNone) yield return Bindings[(int)action, s];
    }

    /// <summary>"LMB / J", or "unbound".</summary>
    public static string Describe(GameAction action)
    {
        var names = GetAll(action).Select(b => b.DisplayName).ToList();
        return names.Count == 0 ? "unbound" : string.Join(" / ", names);
    }

    /// <summary>The first binding's name (HUD hints), or "-".</summary>
    public static string Short(GameAction action) => GetAll(action).FirstOrDefault() is { IsNone: false } b ? b.DisplayName : "-";

    /// <summary>
    /// Puts <paramref name="binding"/> in <paramref name="slot"/> of <paramref name="action"/>. Any other action of the same
    /// <see cref="ActionContext"/> that had it loses it (returned, so the menu can say so). The same input already in the
    /// action's other slot moves here.
    /// </summary>
    public static List<GameAction> Rebind(GameAction action, int slot, InputBinding binding)
    {
        EnsureLoaded();
        var taken = new List<GameAction>();
        if (slot is < 0 or >= SlotsPerAction) return taken;
        if (!binding.IsNone)
        {
            var context = Info(action).Context;
            for (int a = 0; a < Infos.Length; a++)
            {
                for (int s = 0; s < SlotsPerAction; s++)
                {
                    if (Bindings[a, s] != binding || (a == (int)action && s == slot)) continue;
                    if (a != (int)action && Infos[a].Context != context) continue;
                    Bindings[a, s] = InputBinding.None;
                    if (a != (int)action) taken.Add((GameAction)a);
                }
            }
        }
        Bindings[(int)action, slot] = binding;
        Compact((int)action);
        Revision++;
        return taken;
    }

    public static void Clear(GameAction action, int slot) => Rebind(action, slot, InputBinding.None);

    /// <summary>Other actions (any context) that also use <paramref name="binding"/>: shown as a note, not a conflict.</summary>
    public static List<GameAction> SharedWith(GameAction action, InputBinding binding)
    {
        EnsureLoaded();
        var list = new List<GameAction>();
        if (binding.IsNone) return list;
        for (int a = 0; a < Infos.Length; a++)
        {
            if (a == (int)action) continue;
            for (int s = 0; s < SlotsPerAction; s++)
                if (Bindings[a, s] == binding) { list.Add((GameAction)a); break; }
        }
        return list;
    }

    public static void SetCrouchToggle(bool toggle)
    {
        EnsureLoaded();
        if (CrouchToggle == toggle) return;
        CrouchToggle = toggle;
        Revision++;
    }

    public static void ResetToDefaults()
    {
        for (int a = 0; a < Infos.Length; a++) ApplyDefaults(a);
        CrouchToggle = true;
        _loaded = true;
        Revision++;
    }

    public static void ResetAction(GameAction action)
    {
        EnsureLoaded();
        ApplyDefaults((int)action);
        Revision++;
    }

    public static bool IsDefault(GameAction action)
    {
        EnsureLoaded();
        var d = Infos[(int)action].Defaults;
        for (int s = 0; s < SlotsPerAction; s++)
            if (Bindings[(int)action, s] != (s < d.Length ? d[s] : InputBinding.None)) return false;
        return true;
    }

    private static void ApplyDefaults(int a)
    {
        var d = Infos[a].Defaults;
        for (int s = 0; s < SlotsPerAction; s++) Bindings[a, s] = s < d.Length ? d[s] : InputBinding.None;
    }

    /// <summary>Keeps bindings in the first slots (an empty primary with a set secondary reads oddly).</summary>
    private static void Compact(int a)
    {
        if (Bindings[a, 0].IsNone && !Bindings[a, 1].IsNone) { Bindings[a, 0] = Bindings[a, 1]; Bindings[a, 1] = InputBinding.None; }
    }

    // =========================================================================================================
    // Persistence
    // =========================================================================================================

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        Load();
    }

    /// <summary>Reads <see cref="ConfigPath"/>: defaults first, then every action the file names. A missing file is not an error.</summary>
    public static bool Load()
    {
        _loaded = true;
        for (int a = 0; a < Infos.Length; a++) ApplyDefaults(a);
        CrouchToggle = true;
        LastError = string.Empty;
        Revision++;

        string path = ConfigPath;
        if (!File.Exists(path)) return true;
        try
        {
            var doc = new DeserializerBuilder().IgnoreUnmatchedProperties().Build().Deserialize<KeybindFile>(File.ReadAllText(path));
            if (doc == null) return true;
            if (doc.CrouchToggle.HasValue) CrouchToggle = doc.CrouchToggle.Value;
            if (doc.Bindings == null) return true;
            foreach (var (name, list) in doc.Bindings)
            {
                // HoldOn was half of Block: a key someone chose for that stays with it.
                if (!Enum.TryParse(name == "Block" ? nameof(GameAction.HoldOn) : name, ignoreCase: true, out GameAction action) || !Enum.IsDefined(action)) continue;
                int a = (int)action;
                for (int s = 0; s < SlotsPerAction; s++)
                    Bindings[a, s] = list != null && s < list.Count && InputBinding.TryParse(list[s], out var b) ? b : InputBinding.None;
                Compact(a);
            }
            // v1 -> v2 migration: LookClosely default moved from P to B. Preserve custom bindings, migrate legacy default P -> B.
            if (doc.Version < 2)
            {
                int lookIdx = (int)GameAction.LookClosely;
                if (Bindings[lookIdx, 0] == InputBinding.Of(Key.P) && Bindings[lookIdx, 1].IsNone)
                    ApplyDefaults(lookIdx);
            }
            // v2 -> v3 migration: MGSV defaults (Ctrl = Crouch, C = Dive/Roll, Z/Tab = Crawl). Preserve custom bindings.
            if (doc.Version < 3)
            {
                int crouchIdx = (int)GameAction.Crouch;
                if (Bindings[crouchIdx, 0] == InputBinding.Of(Key.C) && Bindings[crouchIdx, 1].IsNone)
                    ApplyDefaults(crouchIdx);
                int rollIdx = (int)GameAction.Roll;
                if (Bindings[rollIdx, 0] == InputBinding.Of(Key.ControlLeft)
                    && (Bindings[rollIdx, 1] == InputBinding.Of(Key.ControlRight) || Bindings[rollIdx, 1].IsNone))
                    ApplyDefaults(rollIdx);
                int crawlIdx = (int)GameAction.Crawl;
                if (Bindings[crawlIdx, 0] == InputBinding.Of(Key.Tab) && Bindings[crawlIdx, 1].IsNone)
                    ApplyDefaults(crawlIdx);
            }
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"Could not read '{path}': {ex.Message.TrimEnd('.')}. Using the default bindings.";
            for (int a = 0; a < Infos.Length; a++) ApplyDefaults(a);
            return false;
        }
    }

    /// <summary>Writes every action's bindings to <see cref="ConfigPath"/>.</summary>
    public static bool Save()
    {
        EnsureLoaded();
        string path = ConfigPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var sb = new StringBuilder();
            sb.AppendLine("# Asswipe Engine key bindings, written by Options > Controls. Delete this file to restore the defaults.");
            sb.AppendLine("# Values are Silk.NET key names (W, ShiftLeft, Number1, ...) or Mouse:Left / Mouse:Right / Mouse:Middle.");
            sb.AppendLine($"version: {FileVersion}");
            sb.AppendLine($"crouchToggle: {(CrouchToggle ? "true" : "false")}");
            sb.AppendLine("bindings:");
            for (int a = 0; a < Infos.Length; a++)
            {
                var values = new List<string>();
                for (int s = 0; s < SlotsPerAction; s++)
                    if (!Bindings[a, s].IsNone) values.Add("\"" + Bindings[a, s].Serialize() + "\"");
                sb.AppendLine($"  {Infos[a].Action}: [{string.Join(", ", values)}]");
            }
            File.WriteAllText(path, sb.ToString());
            LastError = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            LastError = $"Could not save '{path}': {ex.Message}";
            return false;
        }
    }

    private sealed class KeybindFile
    {
        [YamlMember(Alias = "version")] public int Version { get; set; }
        [YamlMember(Alias = "crouchToggle")] public bool? CrouchToggle { get; set; }
        [YamlMember(Alias = "bindings")] public Dictionary<string, List<string>>? Bindings { get; set; }
    }

    // =========================================================================================================
    // Defaults
    // =========================================================================================================

    private static ActionInfo[] BuildInfos()
    {
        static InputBinding K(Key k) => InputBinding.Of(k);
        static InputBinding M(MouseButton b) => InputBinding.Of(b);
        const string Mv = "Movement", Mn = "Maneuvers", Cb = "Combat", Fa = "Firearm", Cam = "Camera", Vc = "Voice", Ui = "Interface", Ed = "Editor";
        const ActionContext G = ActionContext.Gameplay, E = ActionContext.Editor;

        var list = new List<ActionInfo>
        {
            new(GameAction.MoveForward, "Move forward / lane up", Mv, G, new[] { K(Key.W) }),
            new(GameAction.MoveBack, "Move back", Mv, G, new[] { K(Key.S) }),
            new(GameAction.MoveLeft, "Move left", Mv, G, new[] { K(Key.A) }),
            new(GameAction.MoveRight, "Move right", Mv, G, new[] { K(Key.D) }),
            new(GameAction.Run, "Run", Mv, G, new[] { K(Key.ShiftLeft), K(Key.ShiftRight) }),
            new(GameAction.SlowWalk, "Slow walk / sneak (toggle; slows movement and stance transitions)", Mv, G, new[] { K(Key.CapsLock) }),
            new(GameAction.Jump, "Jump / wall run (fly camera: up)", Mv, G, new[] { K(Key.Space) }),
            new(GameAction.Crouch, "Crouch (+Shift: crouch-run; sprint: slide)", Mv, G, new[] { K(Key.ControlLeft), K(Key.ControlRight) }),
            new(GameAction.Crawl, "Crawl / prone (toggle)", Mv, G, new[] { K(Key.Z), K(Key.Tab) }),
            new(GameAction.ProneHide, "Prone head-down / hide (context toggle while prone)", Mv, G, new[] { K(Key.N) }),
            new(GameAction.Handstand, "Handstand & balance test (toggle)", Mn, G, new[] { K(Key.H) }),

            // (unarmed movement rework: no side/back leaps, duck or prone) new(GameAction.DodgeLeft, "Dodge leap left", Mn, G, new[] { K(Key.Q) }),
            // (unarmed movement rework: no side/back leaps, duck or prone) new(GameAction.DodgeRight, "Dodge leap right", Mn, G, new[] { K(Key.E) }),
            // (unarmed movement rework: no side/back leaps, duck or prone) new(GameAction.QuickDuck, "Quick duck", Mn, G, new[] { K(Key.F) }),
            // (unarmed movement rework: no side/back leaps, duck or prone) new(GameAction.Backstep, "Backstep (back leap)", Mn, G, new[] { K(Key.AltLeft), K(Key.AltRight) }),
            new(GameAction.Roll, "Dive / dive-roll (tap: MGSV dolphin dive to prone; hold: parkour roll)", Mn, G, new[] { K(Key.C) }),
            new(GameAction.HoldOn, "Grab on (hold: hang from a ledge, or hold on to things while floating)", Mn, G, new[] { K(Key.F), K(Key.L) }),
            new(GameAction.Ragdoll, "Ragdoll (go limp; again: get up)", Mn, G, new[] { K(Key.Q) }),
            new(GameAction.PressWound, "Press on a wound (hold)", Mn, G, new[] { K(Key.E) }),
            // (unarmed movement rework: no side/back leaps, duck or prone) new(GameAction.StanceDown, "Go prone through crouch and duck (Jump: get up)", Mv, G, new[] { K(Key.Tab) }),

            new(GameAction.Attack, "Attack / fire (hold to strike, let go early to feint; hold to draw a bow)", Cb, G, new[] { M(MouseButton.Left) }),
            new(GameAction.Throw, "Throw (during a swing: cut to throw)", Cb, G, new[] { K(Key.T) }),
            new(GameAction.Grab, "Grab the opponent / let go (hold back: break free)", Cb, G, new[] { K(Key.G) }),
            new(GameAction.Reload, "Reload", Cb, G, new[] { K(Key.R) }),
            new(GameAction.Interact, "Interact (hold Alt, then click: grab what is in reach, or stow what is in hand)", Cb, G, new[] { K(Key.AltLeft), K(Key.AltRight) }),
            new(GameAction.SwitchHand, "Switch the active hand", Cb, G, new[] { K(Key.X) }),
            new(GameAction.TurnPart, "Turn the part in hand flat or upright (with Interact held)", Cb, ActionContext.Interaction, new[] { K(Key.Z) }),

            new(GameAction.ToggleWeaponXray, "Weapon X-ray shell view (toggle)", Fa, ActionContext.Firearm, new[] { K(Key.Y) }),

            new(GameAction.AimDownSights, "Aim down sights (zoom; a firearm only fires zoomed). With Interact held: clean, build or take apart with what is in hand", Cam, G, new[] { M(MouseButton.Right) }),
            new(GameAction.ToggleCamera, "Switch first / third person", Cam, G, new[] { K(Key.V) }),
            new(GameAction.FlyDown, "Fly camera down", Cam, ActionContext.FlyCamera, new[] { K(Key.ControlLeft) }),

            new(GameAction.Talk, "Talk (hold; only with push to talk on)", Vc, G, new[] { K(Key.K) }),
            new(GameAction.MuteVoice, "Mute / unmute your microphone", Vc, G, new[] { K(Key.M) }),
            new(GameAction.CommChannel, "Next channel of the comm unit you wear", Vc, G, new[] { K(Key.O) }),

            new(GameAction.CharacterPanel, "Character panel (attributes, skills, talents, proficiencies, specializations)", Ui, G, new[] { K(Key.U) }),
            new(GameAction.UseDevice, "Use the device in your hand (a PDA)", Ui, G, new[] { K(Key.I) }),
            new(GameAction.LookClosely, "Look down at your hands / inspect held item (toggle)", Ui, G, new[] { K(Key.B) }),

            new(GameAction.EditorOrbit, "Editor camera orbit (hold + drag)", Ed, E, new[] { M(MouseButton.Right) }),
            new(GameAction.EditorPan, "Editor camera pan (hold + drag)", Ed, E, new[] { M(MouseButton.Middle), K(Key.N) }),
            new(GameAction.EditorPlayPause, "Procedural editor: play / pause", Ed, E, new[] { K(Key.Space) }),
            new(GameAction.EditorStepFrame, "Procedural editor: step one frame", Ed, E, new[] { K(Key.Period) }),
            new(GameAction.EditorRestart, "Procedural editor: restart motion preset", Ed, E, new[] { K(Key.R) }),
            new(GameAction.EditorSlowMo, "Procedural editor: cycle slow-motion speed", Ed, E, new[] { K(Key.T) }),
            new(GameAction.EditorToggleOverlay, "Procedural editor: toggle CoM / IK overlay", Ed, E, new[] { K(Key.O) }),
            new(GameAction.EditorCycleHeading, "Procedural editor: cycle roll heading", Ed, E, new[] { K(Key.H) }),
            new(GameAction.EditorPrevMode, "Procedural editor: previous motion preset", Ed, E, new[] { K(Key.LeftBracket) }),
            new(GameAction.EditorNextMode, "Procedural editor: next motion preset", Ed, E, new[] { K(Key.RightBracket) }),
        };
        list.Sort((x, y) => x.Action.CompareTo(y.Action));
        for (int i = 0; i < list.Count; i++)
            if ((int)list[i].Action != i) throw new InvalidOperationException($"Action table is missing {(GameAction)i}.");
        return list.ToArray();
    }
}
