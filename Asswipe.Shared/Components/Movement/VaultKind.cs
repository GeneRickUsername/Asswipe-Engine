namespace Asswipe.Shared.Components.Movement;

/// <summary>Contextual biomechanical parkour vault type (Maldonado et al. 2018/2020).</summary>
public enum VaultKind : byte
{
    None = 0,
    /// <summary>Slow/controlled approach or 1 free hand: simultaneous hand + opposite foot plant on obstacle top.</summary>
    Safety = 1,
    /// <summary>Fast linear approach over thin/medium rail: brief single-hand lateral pivot, legs scissor sideways.</summary>
    Speed = 2,
    /// <summary>Fast linear approach over deep obstacle/gap with 2 free hands: dual-contact dive + hands push hips/knees through.</summary>
    Kong = 3,
    /// <summary>Oblique/diagonal approach: sequential overlapping near-hand -> inside-leg -> outside-hand transfer.</summary>
    Lazy = 4,
    /// <summary>High-speed linear approach with early jump: feet-first launch over rail -> late dual-hand rear clearance push.</summary>
    Dash = 5,
}

/// <summary>Active wall-parkour kinematics mode (Horizontal Wall-Run w/ trailing hand, Vertical Wall Scramble, or Tic-Tac Kick-Off).</summary>
public enum WallParkourKind : byte
{
    None = 0,
    HorizontalRun = 1,
    VerticalScramble = 2,
    TicTacKick = 3,
}

/// <summary>Active Stage 5B pole-swing, laché, corner-whip, or vertical pole climb/slide sub-state.</summary>
public enum PoleActionKind : byte
{
    None = 0,
    HorizontalSwing = 1,
    HorizontalKipUp = 2,
    VerticalCornerWhip = 3,
    VerticalPoleClimb = 4,
    VerticalPoleSlide = 5,
}
