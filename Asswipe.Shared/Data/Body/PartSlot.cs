namespace Asswipe.Shared.Data.Body;

/// <summary>Where on a body a loose part goes. An arm or leg goes on either side. Surgery can't put in the <see cref="Brain"/> to the <see cref="Foot"/>.</summary>
public enum PartSlot : byte { Arm, Heart, Lung, Liver, Stomach, Leg, Brain, Head, Torso, Hand, Foot, Eye, Ear }
