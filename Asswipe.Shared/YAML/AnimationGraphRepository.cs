using Asswipe.Shared.Definitions.Animation;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Asswipe.Shared.YAML;

public sealed class AnimationGraphRepository
{
    private readonly ISerializer _serializer = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

    private readonly IDeserializer _deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public string Save(string relativeFileName, AnimationPoseGraphAsset asset, string contentRoot = "")
    {
        string path = PrototypePathResolver.ResolvePath("Animations", relativeFileName, contentRoot);
        File.WriteAllText(path, _serializer.Serialize(asset));
        return path;
    }

    public AnimationPoseGraphAsset Load(string relativeFileName, string contentRoot = "")
    {
        string path = PrototypePathResolver.ResolvePath("Animations", relativeFileName, contentRoot);
        return _deserializer.Deserialize<AnimationPoseGraphAsset>(File.ReadAllText(path));
    }
}

