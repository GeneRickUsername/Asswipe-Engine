using System;
using System.Collections.Generic;
using System.Numerics;
using Silk.NET.Input;

namespace Asswipe.Shared.Engine;

public static class Input
{
    private const int MaxKeys = 350;
    private static readonly bool[] KeysDown = new bool[MaxKeys];
    private static readonly bool[] KeysDownPrevious = new bool[MaxKeys];

    private const int MaxMouseButtons = 16;
    private static readonly bool[] MouseButtonsDown = new bool[MaxMouseButtons];
    private static readonly bool[] MouseButtonsDownPrevious = new bool[MaxMouseButtons];

    public static IReadOnlyList<IMouse> Mice { get; private set; } = Array.Empty<IMouse>();

    public static Vector2 MousePosition { get; private set; }
    public static Vector2 MouseDelta { get; private set; }
    public static Vector2 ScrollDelta { get; private set; }

    private static Vector2 _currentMousePos;
    private static Vector2 _lastMousePos;
    private static Vector2 _pendingScroll;
    private static bool _firstMouse = true;

    public static void RegisterWindow(IInputContext inputContext)
    {
        Mice = inputContext.Mice;

        foreach (var keyboard in inputContext.Keyboards)
        {
            keyboard.KeyDown += OnKeyDown;
            keyboard.KeyUp += OnKeyUp;
        }

        foreach (var mouse in inputContext.Mice)
        {
            mouse.MouseDown += OnMouseDown;
            mouse.MouseUp += OnMouseUp;
            mouse.MouseMove += OnMouseMove;
            mouse.Scroll += OnMouseScroll;
        }
    }

    // --- KEYBOARD EVENTS ---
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

    // --- MOUSE EVENTS ---
    private static void OnMouseDown(IMouse mouse, MouseButton button)
    {
        int btnIdx = (int)button;
        if (btnIdx >= 0 && btnIdx < MaxMouseButtons) MouseButtonsDown[btnIdx] = true;
    }

    private static void OnMouseUp(IMouse mouse, MouseButton button)
    {
        int btnIdx = (int)button;
        if (btnIdx >= 0 && btnIdx < MaxMouseButtons) MouseButtonsDown[btnIdx] = false;
    }

    private static void OnMouseMove(IMouse mouse, Vector2 position)
    {
        _currentMousePos = position;
    }

    private static void OnMouseScroll(IMouse mouse, ScrollWheel wheel)
    {
        _pendingScroll += new Vector2(wheel.X, wheel.Y);
    }

    // --- PER-FRAME UPDATE ---
    public static void Update()
    {
        // Copy state history
        Array.Copy(KeysDown, KeysDownPrevious, MaxKeys);
        Array.Copy(MouseButtonsDown, MouseButtonsDownPrevious, MaxMouseButtons);

        // Update Mouse Position & Delta
        if (_firstMouse)
        {
            _lastMousePos = _currentMousePos;
            _firstMouse = false;
        }

        MouseDelta = _currentMousePos - _lastMousePos;
        _lastMousePos = _currentMousePos;
        MousePosition = _currentMousePos;

        // Update Scroll Delta & reset accumulator
        ScrollDelta = _pendingScroll;
        _pendingScroll = Vector2.Zero;
    }

    // --- KEYBOARD QUERIES ---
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

    // --- MOUSE QUERIES ---
    public static bool IsMouseButtonDown(MouseButton button)
    {
        int idx = (int)button;
        return idx >= 0 && idx < MaxMouseButtons && MouseButtonsDown[idx];
    }

    public static bool IsMouseButtonPressed(MouseButton button)
    {
        int idx = (int)button;
        return idx >= 0 && idx < MaxMouseButtons && MouseButtonsDown[idx] && !MouseButtonsDownPrevious[idx];
    }

    public static bool IsMouseButtonReleased(MouseButton button)
    {
        int idx = (int)button;
        return idx >= 0 && idx < MaxMouseButtons && !MouseButtonsDown[idx] && MouseButtonsDownPrevious[idx];
    }

    public static void SetCursorMode(CursorMode mode)
    {
        foreach (var mouse in Mice)
        {
            mouse.Cursor.CursorMode = mode;
        }
    }
}