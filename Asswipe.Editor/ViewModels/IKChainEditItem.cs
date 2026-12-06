using Asswipe.Shared.Components.Bones;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Asswipe.Editor.ViewModels;

public partial class IKChainEditItem : ObservableObject
{
    [ObservableProperty] private string _endEffectorBone = "Hand_R";
    [ObservableProperty] private int _chainLength = 3;
    [ObservableProperty] private string _targetEntityName = string.Empty;
    [ObservableProperty] private float _targetX;
    [ObservableProperty] private float _targetY = 1.0f;
    [ObservableProperty] private float _targetZ = 0.5f;

    //public IKChainData ToChainData() => new()
    //{
    //    EndEffectorBone = EndEffectorBone,
    //    ChainLength = ChainLength,
    //    //TargetEntityName = TargetEntityName
    //};
}