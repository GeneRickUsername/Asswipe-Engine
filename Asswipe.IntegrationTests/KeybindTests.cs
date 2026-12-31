using Asswipe.Client.Engine;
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

    [Fact]
    public void LegacyVersion1LookCloselyDefaultPMigratesToB()
    {
        string before = InputActions.ConfigPath, path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "version: 1\nbindings:\n  LookClosely: [\"P\"]\n");
            InputActions.ConfigPath = path;
            Assert.Equal(InputBinding.Of(Key.B), Assert.Single(InputActions.GetAll(GameAction.LookClosely)));

            // Custom non-P binding on v1 stays untouched
            File.WriteAllText(path, "version: 1\nbindings:\n  LookClosely: [\"H\"]\n");
            InputActions.ConfigPath = path;
            Assert.Equal(InputBinding.Of(Key.H), Assert.Single(InputActions.GetAll(GameAction.LookClosely)));
        }
        finally
        {
            InputActions.ConfigPath = before;
            File.Delete(path);
        }
    }

    [Fact]
    public void EditorPanAndHotkeysAreRebindableSaveCleanlyAndWorkWhileGameplayIsBlockedByEditorUi()
    {
        string before = InputActions.ConfigPath, path = Path.Combine(Path.GetTempPath(), $"keybinds_{Guid.NewGuid():N}.yml");
        bool prevBlocked = Input.IsGameplayBlockedByUi;
        bool prevKbCap = Input.IsKeyboardCapturedByUi;
        bool prevMouseCap = Input.IsMouseCapturedByUi;
        try
        {
            InputActions.ConfigPath = path;
            InputActions.ResetToDefaults();

            // Editor category exists, EditorPan has a non-MMB fallback out of the box, and rebinding does not strip Gameplay keys
            Assert.Contains("Editor", InputActions.Categories);
            Assert.Equal(ActionContext.Editor, InputActions.Info(GameAction.EditorPan).Context);
            Assert.Contains(InputBinding.Of(Key.N), InputActions.GetAll(GameAction.EditorPan));

            var taken = InputActions.Rebind(GameAction.EditorPan, 0, InputBinding.Of(Key.F));
            Assert.Empty(taken);
            Assert.Contains(InputBinding.Of(Key.F), InputActions.GetAll(GameAction.HoldOn)); // Gameplay HoldOn untouched
            Assert.True(InputActions.Save());

            // Reload from disk and verify persisted EditorPan binding
            InputActions.ConfigPath = path;
            Assert.Equal(InputBinding.Of(Key.F), InputActions.Get(GameAction.EditorPan, 0));

            // Editor queries must work when an editor screen sets IsGameplayBlockedByUi = true,
            // while still yielding to focused text boxes (IsKeyboardCapturedByUi = true).
            Input.IsGameplayBlockedByUi = true;
            Input.IsKeyboardCapturedByUi = false;
            Input.IsMouseCapturedByUi = false;
            Input.BeginFrame();
            Input.InjectKey(Key.F, true);
            Assert.False(InputActions.IsDown(GameAction.HoldOn));
            Assert.True(InputActions.IsDownInEditor(GameAction.EditorPan));
            Assert.True(InputActions.IsPressedInEditor(GameAction.EditorPan));

            Input.IsKeyboardCapturedByUi = true;
            Assert.False(InputActions.IsDownInEditor(GameAction.EditorPan));
            Assert.False(InputActions.IsPressedInEditor(GameAction.EditorPan));
            Input.InjectKey(Key.F, false);
        }
        finally
        {
            Input.ResetKeyboard();
            Input.IsGameplayBlockedByUi = prevBlocked;
            Input.IsKeyboardCapturedByUi = prevKbCap;
            Input.IsMouseCapturedByUi = prevMouseCap;
            InputActions.ConfigPath = before;
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
