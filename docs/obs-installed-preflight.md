# Installed OBS 33.0.0 game capture

The candidate uses the Windows OBS Studio installation layout. The working directory for a future stock module launch must resolve the module's relative paths from `bin/64bit`. The installed module is `core/win-capture/win-capture.dll`, with its data in `core/win-capture/data`. Keep the host executable and its scratch configuration separate from the installed OBS profile.

`QuickClip.ObsHost.exe --installed-obs-preflight` checks the standard Program Files installation and ProgramData hook directory. It compares pinned libobs, renderer, module and x64 hook bytes, then compares the installed and shared x86 hook and both Vulkan manifest files. An unreadable file fails preflight. Exit 0 reports sampled file parity. The probe loads no OBS modules, launches no subprocesses and reads no profiles or registry keys.

Before a stock launch, verify the full installed DLL, helper and data closure, both hook architectures and the effective Vulkan registration. Review the host ABI and exact window selection against OBS 33.0.0. Stock game capture uses a text selector, so the host still needs to prove target identity before capture and through revocation and retries. The existing NT publisher and native session require an ordinary launcher and live replay validation.

Owner consent is required before the first stock initialization, including the compatibility updater's network and scratch-cache activity, graphics-offset helpers, ProgramData hook and manifest installation or updates, possible ACL changes when elevated, and Vulkan implicit-layer registration in HKCU or HKLM. Use normal OBS installation or repair if setup is missing or mismatched. Recheck after setup and before launch. Automatic game capture remains unavailable until the launch path is qualified.

[OBS 33.0.0 module initialization](https://github.com/obsproject/obs-studio/blob/33.0.0/plugins/win-capture/plugin-main.c) · [Shared hook and Vulkan setup](https://github.com/obsproject/obs-studio/blob/33.0.0/plugins/win-capture/game-capture-file-init.c) · [Window selection](https://github.com/obsproject/obs-studio/blob/33.0.0/libobs/util/windows/window-helpers.c)
