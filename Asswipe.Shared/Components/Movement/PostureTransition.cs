namespace Asswipe.Shared.Components.Movement;

/// <summary>
/// Unified whole-body posture transition state machine shared by Crawl enter/exit/flip and Ragdoll/Knockdown Getting Up
/// (VanSant 1988 developmental righting sequences using hands, elbows, knees, feet, spine, and head).
/// </summary>
public enum PostureTransition : byte
{
    None = 0,
    /// <summary>Stand or crouch -> eccentric half-kneeling -> quadruped -> elbows &amp; knees prone crawl.</summary>
    StandToProne = 1,
    /// <summary>Prone -> elbow-to-hand press -> quadruped knees -> asymmetric half-kneeling -> drive up to crouch/stand.</summary>
    ProneToStand = 2,
    /// <summary>Stand or crouch -> controlled sit-back hand-post -> rear elbows &amp; bent-knee supine crawl.</summary>
    StandToSupine = 3,
    /// <summary>Supine -> asymmetric shoulder/elbow roll-to-side -> hand-post half-sit -> half-kneeling -> drive up.</summary>
    SupineToStand = 4,
    /// <summary>Prone -> ground shoulder/elbow/knee 180° roll-over -> supine back crawl.</summary>
    ProneToSupine = 5,
    /// <summary>Supine -> ground shoulder/elbow/knee 180° roll-over -> prone front crawl.</summary>
    SupineToProne = 6,
}
