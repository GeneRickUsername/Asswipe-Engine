using System.Numerics;

namespace Asswipe.Shared.Components.Movement;

/// <summary>What a controller (player input or AI) asks for this frame. Edge-triggered fields are cleared after use.</summary>
public struct MovementIntent
{
    /// <summary>X: along-track (lane) or turn (tank, +X = turn right). Y: lane up/down (lane) or forward/back (tank).</summary>
    public Vector2 Move;
    public bool Run;
    /// <summary>Slow walk / quiet sneak toggle active (slows locomotion speed and stance transitions).</summary>
    public bool SlowWalk;
    public bool Jump;
    /// <summary>Crouch active (from Toggle or Hold Crouch, Ctrl by default; tapping while crawling flips front &lt;-&gt; back).</summary>
    public bool Duck;
    /// <summary>Edge-triggered crouch key press this frame (for crawling flip &amp; sprint-to-crouch slide triggers).</summary>
    public bool DuckPressed;
    /// <summary>Edge-triggered toggle into/out of low crawl (prone / supine, Z / Tab).</summary>
    public bool CrawlToggle;
    /// <summary>Edge-triggered context toggle while prone: drop head flat to forearms/ground to hide.</summary>
    public bool ProneHideToggle;
    /// <summary>Edge-triggered toggle for the somersault-to-handstand balance maneuver.</summary>
    public bool HandstandToggle;
    /// <summary>Edge-triggered press of the Dive / Dive-Roll key (C): triggers MGSV Dolphin Dive on frame 1.</summary>
    public bool DiveTap;
    /// <summary>Held Dive / Dive-Roll key (C): holding past brief threshold upgrades dive into Parkour Dive-Leap &amp; 360° Roll!</summary>
    public bool Roll;
    /// <summary>Grab on, held: the hands catch a ledge, or hold on to what is in reach while floating.</summary>
    public bool Grip;
    /// <summary>How far down (0..1) to crouch for work at some height: 0 = stand, 1 = a full crouch.</summary>
    public float Stoop;
    /// <summary>The body turns to where it looks, not where it goes, as in front of a machine.</summary>
    public bool FaceLook;
}

