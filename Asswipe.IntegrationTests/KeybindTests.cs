using Asswipe.Client.Engine.Actions;
using Silk.NET.Input;
using Xunit;

namespace Asswipe.IntegrationTests;

/// <summary>Key bindings saved by an older version.</summary>
public sealed class KeybindTests
{
    [Fact]
    public void TheOldBlockKeyHoldsOn()
    {
        string before = InputActions.ConfigPath, path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "version: 1\nbindings:\n  HeavyAttack: [\"Mouse:Middle\"]\n  Block: [\"H\"]\n");
            InputActions.ConfigPath = path;
            Assert.Equal(InputBinding.Of(Key.H), Assert.Single(InputActions.GetAll(GameAction.HoldOn)));
            Assert.True(InputActions.IsDefault(GameAction.Attack));
        }
        finally
        {
            InputActions.ConfigPath = before;
            File.Delete(path);
        }
    }
}
