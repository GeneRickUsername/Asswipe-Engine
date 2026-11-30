using System.Reflection;

namespace Asswipe.Engine;

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public class DependencyAttribute : Attribute { }

