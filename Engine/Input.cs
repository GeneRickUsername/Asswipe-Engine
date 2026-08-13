
using Silk.NET.Input;

namespace Asswipe.Engine;

public static class Input
{
    private const int MaxKeys = 350;
    private static readonly bool[] KeysDown = new bool[MaxKeys];
    private static readonly bool[] KeysDownPrevious = new bool[MaxKeys];

    public static void RegisterWindow(IInputContext inputContext)
    {
        foreach (var keyboard in inputContext.Keyboards)
        {
            keyboard.KeyDown += OnKeyDown;
            keyboard.KeyUp += OnKeyUp;
        }
    }

    private static void OnKeyDown(IKeyboard keyboard, Key key, int scancode)
    {
        int keyIdx = (int)key;
        if (keyIdx >= 0 && keyIdx < MaxKeys) KeysDown[keyIdx] = true;
    }

    private static void OnKeyUp(IKeyboard keyboard, Key key, int scancode)
    {
        int keyIdx = (int)key;
        if (keyIdx >= 0 && keyIdx < MaxKeys) KeysDown[keyIdx] = false;
    }

    public static void Update()
    {
        Array.Copy(KeysDown, KeysDownPrevious, MaxKeys);
    }

    public static bool IsKeyDown(Key key)
    {
        int idx = (int)key;
        return idx >= 0 && idx < MaxKeys && KeysDown[idx];
    }

    public static bool IsKeyPressed(Key key)
    {
        int idx = (int)key;
        return idx >= 0 && idx < MaxKeys && KeysDown[idx] && !KeysDownPrevious[idx];
    }

    public static bool IsKeyReleased(Key key)
    {
        int idx = (int)key;
        return idx >= 0 && idx < MaxKeys && !KeysDown[idx] && KeysDownPrevious[idx];
    }
}