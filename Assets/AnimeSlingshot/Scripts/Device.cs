#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif
using UnityEngine;

/// <summary>Whether the game is held in the hands and played by touch: phones and tablets, iPads included.</summary>
public static class Device
{
#if UNITY_WEBGL && !UNITY_EDITOR
    // See Plugins/WebGL/FuriousDevice.jslib.
    [DllImport("__Internal")] static extern int FuriousTouchScreen();
    static int touch = -1;
    public static bool Touch
    {
        get
        {
            if (touch < 0) touch = FuriousTouchScreen() != 0 || Application.isMobilePlatform ? 1 : 0;
            return touch == 1;
        }
    }
#else
    public static bool Touch => Application.isMobilePlatform;
#endif
}
