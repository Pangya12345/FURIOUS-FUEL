# FURIOUS FUEL

A 3D slingshot game you play with your bare hands in front of a webcam, or with the mouse.

**Play it in your browser: https://pangya12345.github.io/FURIOUS-FUEL/**

Nothing to install. Press **ON** in the camera window to play with your hands: the picture is only looked at inside your own browser and is never sent anywhere.

| | |
|---|---|
| Aim | Move your open hand (mouse: move) |
| Lock the target | Make a fist: the target turns from white to green (mouse: click) |
| Power | Keep the fist and pull it back: the further from the screen, the harder the shot. The line in the camera picture turns from red to green when you are ready (mouse: pull down) |
| Shoot | Open your hand (mouse: click) |
| Use a bird's power | Make a fist, click or press Space while it flies |
| Language | LANGUAGE button on the title screen and the level menu: 16 languages |

Four levels, each harder than the one before, and five birds: Robin, Gale (whirlwind), Fuse (bomb), Trio (splits into three) and Rocky (boulder).

## For developers

- Unity 6000.6.7f1, Universal Render Pipeline. Open the folder in Unity and play `Assets/AnimeSlingshot/AnimeSlingshot.unity`.
- The scene is generated: menu **Tools > Anime Slingshot > Rebuild Scene**.
- Desktop hand tracking: [tracker/tracker.py](tracker/tracker.py). Browser hand tracking: [hands.js](Assets/WebGLTemplates/FuriousFuel/hands/hands.js).
- Web version: GitHub rebuilds it after every push once the Unity licence is stored in the repository's secrets, see [web.yml](.github/workflows/web.yml). [publish_web.bat](publish_web.bat) does the same from your own computer.

Fonts: Lilita One and Nunito (SIL Open Font License). Hand tracking: MediaPipe (Apache License 2.0).
