using Silk.NET.Input;

namespace Asswipe.Client.Engine.Actions;

public enum BindingKind : byte
{
    None = 0,
    Key,
    Mouse,
}

/// <summary>One physical input: a keyboard key or a mouse button. <see cref="None"/> is an empty slot.</summary>
public readonly record struct InputBinding(BindingKind Kind, Key Key, MouseButton Button)
{
    public static readonly InputBinding None = default;

    public static InputBinding Of(Key key) => new(BindingKind.Key, key, MouseButton.Unknown);
    public static InputBinding Of(MouseButton button) => new(BindingKind.Mouse, Key.Unknown, button);

    public bool IsNone => Kind == BindingKind.None;

    /// <summary>Saved form: the Silk.NET key name (<c>W</c>, <c>ShiftLeft</c>, <c>Number1</c>) or <c>Mouse:Left</c>.</summary>
    public string Serialize() => Kind switch
    {
        BindingKind.Key => Key.ToString(),
        BindingKind.Mouse => "Mouse:" + Button,
        _ => string.Empty,
    };

    public static bool TryParse(string? text, out InputBinding binding)
    {
        binding = None;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (text.StartsWith("Mouse:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse(text["Mouse:".Length..], ignoreCase: true, out MouseButton b) || b == MouseButton.Unknown) return false;
            binding = Of(b);
            return true;
        }
        if (!Enum.TryParse(text, ignoreCase: true, out Key k) || k == Key.Unknown || int.TryParse(text, out _)) return false;
        binding = Of(k);
        return true;
    }

    /// <summary>What the Controls menu and HUD hints show.</summary>
    public string DisplayName => Kind switch
    {
        BindingKind.Mouse => Button switch
        {
            MouseButton.Left => "LMB",
            MouseButton.Right => "RMB",
            MouseButton.Middle => "MMB",
            MouseButton.Button4 => "Mouse 4",
            MouseButton.Button5 => "Mouse 5",
            _ => "Mouse " + Button,
        },
        BindingKind.Key => KeyName(Key),
        _ => "-",
    };

    private static string KeyName(Key k) => k switch
    {
        >= Key.Number0 and <= Key.Number9 => ((int)(k - Key.Number0)).ToString(),
        >= Key.Keypad0 and <= Key.Keypad9 => "Num " + (int)(k - Key.Keypad0),
        Key.ShiftLeft => "L Shift",
        Key.ShiftRight => "R Shift",
        Key.ControlLeft => "L Ctrl",
        Key.ControlRight => "R Ctrl",
        Key.AltLeft => "L Alt",
        Key.AltRight => "R Alt",
        Key.SuperLeft => "L Super",
        Key.SuperRight => "R Super",
        Key.Space => "Space",
        Key.Enter => "Enter",
        Key.Tab => "Tab",
        Key.Backspace => "Backspace",
        Key.CapsLock => "Caps Lock",
        Key.GraveAccent => "`",
        Key.Minus => "-",
        Key.Equal => "=",
        Key.LeftBracket => "[",
        Key.RightBracket => "]",
        Key.BackSlash => "\\",
        Key.Semicolon => ";",
        Key.Apostrophe => "'",
        Key.Comma => ",",
        Key.Period => ".",
        Key.Slash => "/",
        Key.Up => "Up",
        Key.Down => "Down",
        Key.Left => "Left",
        Key.Right => "Right",
        _ => k.ToString(),
    };

    public override string ToString() => DisplayName;
}
