using System;
using System.Numerics;
using Asswipe.Shared.Components;
using Asswipe.Shared.Components.Bones;
using CommunityToolkit.Mvvm.ComponentModel;
using Silk.NET.Maths;

namespace Asswipe.Editor.ViewModels;

public partial class BoneEditItem : ObservableObject
{
    [ObservableProperty] private string _boneName = string.Empty;
    [ObservableProperty] private float _posX;
    [ObservableProperty] private float _posY;
    [ObservableProperty] private float _posZ;
    [ObservableProperty] private float _rotEulerX;
    [ObservableProperty] private float _rotEulerY;
    [ObservableProperty] private float _rotEulerZ;
    [ObservableProperty] private float _scaleX = 1f;
    [ObservableProperty] private float _scaleY = 1f;
    [ObservableProperty] private float _scaleZ = 1f;

    public (BoneComponent Bone, TransformComponent Transform) ToBoneEntry()
    {
        float rx = MathF.PI / 180f * RotEulerX;
        float ry = MathF.PI / 180f * RotEulerY;
        float rz = MathF.PI / 180f * RotEulerZ;
        Quaternion q = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(ry, rx, rz));

        var bone = new BoneComponent
        {
            BoneName = BoneName
        };

        var transform = new TransformComponent
        {
            Position = new Vector3D<double>(PosX, PosY, PosZ),
            Rotation = new Quaternion(q.X, q.Y, q.Z, q.W),
            Scale = new Vector3(ScaleX, ScaleY, ScaleZ)
        };

        return (bone, transform);
    }

    public static BoneEditItem FromBoneEntry((BoneComponent Bone, TransformComponent Transform) entry)
    {
        var (bone, tr) = entry;
        return new BoneEditItem
        {
            BoneName = bone.BoneName,
            PosX = (float)tr.Position.X,
            PosY = (float)tr.Position.Y,
            PosZ = (float)tr.Position.Z,
            ScaleX = (float)tr.Scale.X,
            ScaleY = (float)tr.Scale.Y,
            ScaleZ = (float)tr.Scale.Z
        };
    }
}

