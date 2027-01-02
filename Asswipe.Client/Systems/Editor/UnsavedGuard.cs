using System.Diagnostics;

namespace Asswipe.Client.Systems.Editor;

/// <summary>Keeps unsaved work from being lost by one slip: the first try to close or to load something else is held back, a second one soon after goes through.</summary>
public sealed class UnsavedGuard
{
    public const string Message = "You have unsaved changes. Save them, or do that again to leave without saving.";

    private const double AskedForSeconds = 5.0;
    // Picking from a list again takes longer than pressing a key again.
    private const double SwitchAskedForSeconds = 15.0;
    // Escape reaches both the editor and the screen system in one frame: that is one try.
    private const double SameTrySeconds = 0.15;

    private readonly Func<double> _now;
    private double _asked = double.NegativeInfinity, _switchAsked = double.NegativeInfinity;
    private string? _switchTo;

    public UnsavedGuard(Func<double>? now = null)
    {
        var clock = Stopwatch.StartNew();
        _now = now ?? (() => clock.Elapsed.TotalSeconds);
    }

    /// <summary>True when the user has to be asked first.</summary>
    public bool Holds(bool unsaved)
    {
        if (!unsaved) return false;
        double since = _now() - _asked;
        if (since <= SameTrySeconds) return true;
        if (since <= AskedForSeconds) { _asked = double.NegativeInfinity; return false; }
        _asked = _now();
        return true;
    }

    /// <summary>Loads <paramref name="to"/>, which replaces what is being edited. With unsaved work the user has to pick it twice.</summary>
    public void Switch(bool unsaved, string to, Action<string> say, Action<string> load)
    {
        bool confirmed = _switchTo == to && _now() - _switchAsked <= SwitchAskedForSeconds;
        _switchTo = null;
        if (!unsaved || confirmed) { load(to); return; }
        (_switchTo, _switchAsked) = (to, _now());
        say($"You have unsaved changes. Save them, or pick {to} again to lose them.");
    }
}
