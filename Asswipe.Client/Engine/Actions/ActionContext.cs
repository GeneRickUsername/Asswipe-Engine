namespace Asswipe.Client.Engine.Actions;

/// <summary>
/// Which actions can be live at the same moment. Binding the same input to two actions of one context is a conflict
/// (rebinding takes it off the other action); across contexts it is allowed, e.g. R is both Reload and Rack Slide, because
/// the firearm handling keys replace the combat layer's while a firearm is in hand.
/// </summary>
public enum ActionContext
{
    Gameplay,
    Firearm,
    FlyCamera,
    Editor,
    Interaction,
}

