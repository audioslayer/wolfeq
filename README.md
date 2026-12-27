<p align="center">
  <img src="Assets/icon/wolfeq.png" width="110" alt="WolfEQ logo" />
</p>

<h1 align="center">WolfEQ</h1>

<p align="center">
  A free Windows EQ app for FiiO and other USB DACs.<br />
  No supported DAC? It works with any Windows output too.
</p>

<p align="center">
  <a href="https://github.com/audioslayer/wolfeq/releases/latest"><img src="https://img.shields.io/github/v/release/audioslayer/wolfeq?label=latest&color=00E676" alt="Latest release" /></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D6?logo=windows&logoColor=white" alt="Windows 10 and 11" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-00B875" alt="MIT license" /></a>
  <a href="https://discord.gg/nvkCRtK2Hf"><img src="https://img.shields.io/badge/Discord-join-5865F2?logo=discord&logoColor=white" alt="Join the Discord" /></a>
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="#getting-started">Getting started</a> ·
  <a href="#supported-devices">Devices</a> ·
  <a href="#features">Features</a> ·
  <a href="#software-eq">Software EQ</a> ·
  <a href="#troubleshooting">Troubleshooting</a> ·
  <a href="CHANGELOG.md">Changelog</a> ·
  <a href="https://discord.gg/nvkCRtK2Hf">Discord</a>
</p>

<p align="center">
  <img src="docs/images/editor-1.2.png" width="900" alt="The WolfEQ editor: an EQ curve over a live spectrum, with a set of knobs for every band" />
</p>

Many DACs have an EQ built in, but the software for changing it is often a web page or a phone app. WolfEQ puts it on your desktop. Drag the curve until it sounds right, save it to your DAC, and it stays there, even on another computer.

Don't want to start from scratch? Search for your headphones, open a preset, and adjust it to taste.

## New in 1.2

> [!NOTE]
> 1.2 is almost ready. The latest download is still 1.1, so the features below are not in it yet.

| See your target | Preview before you open |
| --- | --- |
| <img src="docs/images/target-1.2.png" alt="The EQ curve drawn over the line the headphone needs to reach its target" /> | <img src="docs/images/library-1.2.png" alt="The preset library with a target line in the preview" /> |

- **Target line and Match:** see the EQ your headphones need to reach their target, then press **Match** to set the bands for you. Undo brings your old EQ back.
- **FiiO K15** support, over its USB serial port.
- **KA15** works in both UAC 1.0 and UAC 2.0.
- **A/B compare** with one button. In Software EQ, both sides can play at the same volume.
- **Keyboard shortcuts** that work from any app, even with WolfEQ in the tray.
- **A preset for each Windows output**, so your speakers and headphones each get their own EQ.
- **Name your USER slots** right in the slot menu.
- **Reconnects by itself** when you unplug your DAC and plug it back in.

Everything else is in the [changelog](CHANGELOG.md).

## Install

1. Open the [latest release](https://github.com/audioslayer/wolfeq/releases/latest).
2. Download `WolfEQ-Setup-{version}.exe` and run it.
3. Plug in your DAC and start WolfEQ.

You don't need to install anything else. If you'd rather not use an installer, download the portable ZIP, extract all of it, and run `WolfEQ.exe`.

WolfEQ checks for a new version when it starts. When there is one, **Update available** shows in the top right corner. Click it to update.

> [!TIP]
> Close FiiO's web control page before you connect. Only one of them should talk to the DAC at a time.

## Getting started

<p align="center">
  <img src="docs/images/setup-wizard-1.2.png" width="560" alt="The setup wizard with a picture of each device" />
</p>

1. **Pick your device.** The setup wizard opens the first time and helps you find it.
2. **Find your headphones.** Open **Library > Discover online** and search. Results come from AutoEq and OPRA.
3. **Open a preset and listen.** Drag the numbered points to change it.
4. **Check the preamp.** If you see **Clipping risk**, press **Avoid clipping**.
5. **Press Write** to save it to a USER slot on your DAC.

With **Live sync** on, you hear changes on your DAC while you make them. Turn it off if you only want changes to reach the DAC when you press **Write**.

> [!NOTE]
> First time saving to a new device? Turn the volume down and use a USER slot you don't need.

## Supported devices

26 DACs and earphones, plus any Windows output through Software EQ.

<details>
<summary><strong>Show all devices</strong></summary>

| | Device | What you get |
|:-:|-|-|
| <img src="Assets/devices/fiio-k13-r2r.png" width="64" alt="" /> | **FiiO K13 R2R** | 10 bands, USER 1-10. Live sync, load from slot, slot names, lights, USB and COAX input switching. |
| <img src="Assets/devices/fiio-k17-r2r.png" width="64" alt="" /> | **FiiO K17 R2R** | 31 bands, USER 1-10 over the RS232 USB port. Every save is read back and checked. Experimental. |
| <img src="Assets/devices/fiio-k15.png" width="64" alt="" /> | **FiiO K15** | 10 bands, USER 1-10 over its USB serial port. Load from device. USB audio is optional. |
| <img src="Assets/devices/fiio-k17.png" width="64" alt="" /> | **FiiO K17** | 31 bands, USER 1-10 over the RS232 USB port. Every save is read back and checked. |
| <img src="Assets/devices/fiio-k19.png" width="64" alt="" /> | **FiiO K19** | 31 bands, USER 1-10 over the RS232 USB port. Every save is read back and checked. |
| <img src="Assets/devices/fiio-br15-r2r.png" width="64" alt="" /> | **FiiO BR15 R2R** | 10 bands, USER 1-10. |
| <img src="Assets/devices/fiio-qx13.png" width="64" alt="" /> | **FiiO QX13** | 10 bands, USER 1-10. |
| <img src="Assets/devices/fiio-btr17.png" width="64" alt="" /> | **FiiO BTR17** | 10 bands, USER 1-10. |
| <img src="Assets/devices/fiio-btr25.png" width="64" alt="" /> | **FiiO BTR25** | 10 bands, USER 1-10. Experimental. |
| <img src="Assets/devices/fiio-btr13.png" width="64" alt="" /> | **FiiO BTR13** | 10 bands, USER 1-3. |
| <img src="Assets/devices/fiio-ka15.png" width="64" alt="" /> | **FiiO KA15** | 10 bands, USER 1-3. Live sync and load from slot. UAC 1.0 and 2.0. |
| <img src="Assets/devices/fiio-ka17.png" width="64" alt="" /> | **FiiO KA17** | 10 bands, USER 1-3. Live sync and load from slot. |
| <img src="Assets/devices/fiio-ja11.png" width="64" alt="" /> | **FiiO JA11** | 5 bands, one USER slot. Live sync and load from slot. |
| <img src="Assets/devices/fiio-fp3.png" width="64" alt="" /> | **FiiO FP3** | 10 bands, one USER slot. |
| <img src="Assets/devices/fiio-oak-nano.png" width="64" alt="" /> | **FiiO Oak Nano** | 8 bands, one USER slot. |
| <img src="Assets/devices/fiio-jiezi.png" width="64" alt="" /> | **JadeAudio JIEZI** | 10 bands, USER 1-3. |
| <img src="Assets/devices/snowsky-retro-nano.png" width="64" alt="" /> | **Snowsky Retro Nano** | 10 bands, USER 1-3. Load from slot and slot names. |
| <img src="Assets/devices/snowsky-melody.png" width="64" alt="" /> | **Snowsky Melody** | 10 bands, USER 1-3. Live sync. |
| <img src="Assets/devices/snowsky-tiny-a.png" width="64" alt="" /> | **Snowsky Tiny A** | 10 bands, USER 1-3. |
| <img src="Assets/devices/trn-black-pearl.png" width="64" alt="" /> | **TRN Black Pearl** | 10 bands, one slot. Load from device; every save is read back and checked. Plug headphones in first or Windows will not see it. |
| <img src="Assets/devices/crinear-protocol-max.png" width="64" alt="" /> | **CrinEar Protocol Max** | 10 bands, one slot. Load from device; every save is read back and checked. |
| <img src="Assets/devices/crinear-protocol-micro.png" width="64" alt="" /> | **CrinEar Protocol Micro** | 8 bands, one slot. Load from device; every save is read back and checked. Experimental. |
| <img src="Assets/devices/tanchjim-space-ii.png" width="64" alt="" /> | **Tanchjim SPACE II** | 10 bands, one slot. Load from device; every save is read back and checked. |
| <img src="Assets/devices/moondrop-echo-a.png" width="64" alt="" /> | **Moondrop Echo-A** | 8 bands, one slot. Load from device; every save is read back and checked. Experimental. |
| <img src="Assets/devices/jcally-jm12.png" width="64" alt="" /> | **JCALLY JM12** | 5 bands, one slot, no preamp. Load from device; every save is read back and checked. Restarts after each save and needs a 48 kHz Windows output. Experimental. |
| <img src="Assets/devices/kiwi-ears-ad1.png" width="64" alt="" /> | **Kiwi Ears AD1** | 5 bands, one slot, no preamp. Load from device; every save is read back and checked. Restarts after each save and needs a 48 kHz Windows output. Experimental. |
| <img src="Assets/devices/windows-system-eq.png" width="64" alt="" /> | **Any Windows output** | 10 bands through Equalizer APO (installer included). Live edits and bypass. See [Software EQ](#software-eq). |

</details>

- **Experimental** devices use published work from other projects and haven't been tested on a real unit yet. Start with a low-gain EQ, and [let us know](https://discord.gg/nvkCRtK2Hf) how it goes.
- **K17, K17 R2R and K19** need a second USB cable to the RS232 port on the back. They have no preamp, so WolfEQ tells you how far to turn the volume down.
- **K15** uses its own USB serial port. With only that cable connected, pick **FiiO K15** in **Settings > Your device**, press **Refresh**, select it, and choose **Save device**.
- **K13 R2R** should be in **UAC 2.0** mode to get all Windows audio formats. With EQ on, FiiO limits it to PCM 192 kHz / 24-bit and turns MQA off.
- The **K11 R2R** isn't supported yet.

## Features

### Editor

- Drag points on the curve, or use knobs, faders or a table. Every band has its own color.
- See the music you're playing as a live spectrum behind the curve.
- Undo and redo with **Ctrl+Z** and **Ctrl+Y**.
- A clipping check looks at the whole curve and suggests a safe preamp.

### Target line and Match

Open an AutoEq preset and turn on **Target**. The grey line is the EQ your headphones need to reach their target. Press **Match** to fit your bands to it, however many your DAC has.

Match keeps boosts to 6 dB per band and doesn't chase small details above 10 kHz, where measurements are less reliable. Treat it as a good starting point and trust your ears after that. Presets with a small green target icon in the Library have a line. OPRA and crinacle presets don't.

### Library

- Search thousands of headphone presets from AutoEq and OPRA.
- See the curve, the preamp and whether a preset fits your DAC before you open it.
- Star, rename and sort your own presets.
- Import and export Equalizer APO / Peace text, FiiO XML and WolfEQ JSON.

### USER slots

- Switch slots from the toolbar, the tray, the keyboard or a Stream Deck.
- Click the pencil next to a slot to name it.
- Names stay on your PC. Writing a preset to a slot gives the slot that preset's name.

### Lights and shortcuts

| USER slots | K13 R2R lights | Keyboard shortcuts |
| --- | --- | --- |
| <img src="docs/images/slots-1.2.png" alt="The slot menu with a rename button on every slot" /> | <img src="docs/images/lights-1.2.png" alt="The lights editor with effects and colors" /> | <img src="docs/images/shortcuts-1.2.png" alt="Keyboard shortcuts for slots, Software EQ and A/B" /> |

- **Lights:** pick a color and effect for the K13 R2R over Bluetooth, and give each USER slot its own look. Choose **Find my K13** in Settings first. No Windows pairing needed.
- **Shortcuts:** set your own keys in **Settings > Shortcuts**.
- **Stream Deck:** the same page has a short guide that makes a key for each USER slot.
- **Tray:** WolfEQ keeps running in the tray when you close it, with your slots or presets one click away.

### Make it yours

| Sunset | Light |
| --- | --- |
| <img src="docs/images/theme-sunset-1.2.png" alt="WolfEQ with the Sunset accent" /> | <img src="docs/images/theme-light-1.2.png" alt="WolfEQ in light mode" /> |

Pick dark or light and an accent color in **Settings > Look**.

## Software EQ

Using a laptop jack, Bluetooth headphones or a DAC that isn't on the list? Software EQ runs the same editor and presets on any Windows output, through [Equalizer APO](https://sourceforge.net/projects/equalizerapo/).

1. Choose **Software EQ** from the device menu.
2. If you don't have Equalizer APO, choose **Install Equalizer APO**. The installer comes with WolfEQ.
3. In the **Device Selector** that opens, tick the outputs you want to EQ, then close it. Restart Windows if it asks.
4. Back in WolfEQ, tick the same outputs.

You hear changes almost right away, and the EQ keeps playing after you close WolfEQ. Use **Bypass** to turn it off without losing anything.

Good to know:

- Apps that use **ASIO** or **WASAPI exclusive** mode skip Equalizer APO, so they play without EQ.
- A Windows or audio driver update can remove Equalizer APO from an output. Choose **Add outputs** and tick it again.
- Bluetooth headphones show up twice: once for music and once for calls (hands-free). Tick the ones you want.
- WolfEQ leaves the rest of your Equalizer APO config alone. If Peace is running too, WolfEQ warns you so you don't get EQ twice.
- It has 10 bands and uses the same EQ for left and right.

## Troubleshooting

**My DAC isn't found**

- Close FiiO's web control and any other app that might be using the DAC, then unplug it and plug it back in.
- Check that the right model is picked in **Settings > Your device**.
- Still nothing? Choose **Run device diagnostic** there. It only reads, and the report helps us add or fix devices.

**WolfEQ says a different model is connected**

- Pick the model that's plugged in. WolfEQ won't read or save with the wrong one, because the filters would come out wrong.

**I can't hear Software EQ**

- Make sure the output is ticked in both WolfEQ and Equalizer APO's Device Selector, and that Bypass is off.
- Restart Windows if you just installed Equalizer APO.

**Something else**

Ask on [Discord](https://discord.gg/nvkCRtK2Hf) or [open an issue](https://github.com/audioslayer/wolfeq/issues). Include your Windows version, your device and its firmware, the slot you used, and the log from `%LOCALAPPDATA%\WolfEQ\logs\wolfeq.log`.

## Privacy

WolfEQ has no account and never uploads your presets or device info. It goes online to check GitHub for updates, to search AutoEq and OPRA, and to download presets and target lines, including when you select an AutoEq preset in the Library. Your presets and settings are in `%LOCALAPPDATA%\WolfEQ`.

## Command line

<details>
<summary><strong>Commands and exit codes</strong></summary>

```text
WolfEQ.exe --slot 2                        Switch to USER 2
WolfEQ.exe --device "Desk K13" --slot 3    Switch a specific saved device
WolfEQ.exe --list-devices                  List devices
WolfEQ.exe --uac 1                         Switch a KA15 to UAC 1.0 (or 2)
WolfEQ.exe --preset "My Headphones"        Load a preset (Software EQ)
WolfEQ.exe --system-eq-bypass toggle       on, off or toggle (Software EQ)
WolfEQ.exe --help
```

Slot commands play the EQ already stored on the device. They won't run while you have unsaved edits. `--slot` doesn't work in Software EQ mode.

| Exit code | Meaning |
| --- | --- |
| 0 | Done |
| 1 | Failed or disconnected |
| 2 | Wrong arguments or slot |
| 3 | Busy, or you have unsaved edits |
| 4 | Slot switched, but the lights didn't |

The result is also saved to `%LOCALAPPDATA%\WolfEQ\automation-result.json`. In PowerShell, use `Start-Process -Wait -PassThru` to get the exit code.

</details>

## Build from source

You need Windows and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
git clone https://github.com/audioslayer/wolfeq.git
cd wolfeq
dotnet run --project WolfEQ.csproj
```

Run the tests with `dotnet test tests\WolfEQ.Tests\WolfEQ.Tests.csproj`. To build the installer, install [Inno Setup 6](https://jrsoftware.org/isinfo.php) and run `.\build-installer.bat`. On a mapped or network drive, use `deploy.bat` to build and start the app.

## Thanks

WolfEQ is developed on the K13 R2R. Support for other devices builds on [DevicePEQ](https://github.com/jeromeof/devicePEQ), [Contour](https://github.com/Chronosauros/contour) and fiioctl. Headphone presets come from [AutoEq](https://github.com/jaakkopasanen/AutoEq) and OPRA. Thanks also to everyone on Discord who tests builds on their own gear. Licenses are in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

WolfEQ itself is [MIT licensed](LICENSE).

---

<p align="center">
  Built by <a href="https://github.com/audioslayer">Tyson Wolf</a><br />
  <a href="https://discord.gg/nvkCRtK2Hf">Join the Discord</a> · <a href="https://www.buymeacoffee.com/audioslayer">Buy me a coffee</a>
</p>
