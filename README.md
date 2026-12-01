# Desktop Lyrics Visualizer

Windows desktop visualizer and synchronized lyrics over the user's existing wallpaper.

Download and run DesktopLyricsSetup.exe, then follow the setup wizard. Right-click the tray icon to enable visualizer, lyrics, wallpaper-based color, or select a fixed color. Drag lyrics to reposition them.

For developers, build on Windows with .NET 8 SDK and Inno Setup 6 by running `.\build-windows.ps1`. The installer includes the .NET runtime.

This is an untested prototype. Desktop placement, drag interaction, audio, playback synchronization, startup, and the installer require testing on Windows. Lyrics currently synchronize by line and dynamic color uses wallpaper brightness with a green palette.
