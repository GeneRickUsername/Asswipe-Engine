namespace Asswipe.Shared.Data.Body;

/// <summary>Where on a body a loose part goes. An arm or leg goes on either side. Surgery can't put in those from <see cref="Brain"/> on.</summary>
public enum PartSlot : byte { Arm, Heart, Lung, Liver, Stomach, Leg, Brain, Head, Torso, Hand, Foot }
