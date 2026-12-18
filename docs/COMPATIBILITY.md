# Hardware compatibility

TaskBarBattery only shows battery levels that a device actually reports through standard Windows interfaces. It never estimates or invents a value. A connected device without a reported level is listed in the menu as "battery not reported" and gets no tray icon.

**Rule of thumb:** if *Settings → Bluetooth & devices* shows a battery percentage for a device, TaskBarBattery can show it.

## Supported now (v0.1)

| Connection | How the level is read | Typical devices |
|---|---|---|
| Bluetooth Classic (BR/EDR) | Battery level Windows receives over the hands-free profile (HFP battery indicator / Apple accessory extension) | Most headphones, headsets and earbuds |
| Bluetooth Low Energy | Battery level Windows reads from the standard GATT Battery Service (0x180F) | Many BLE mice, keyboards, pens, earbuds |
| Any device Windows reports a battery level for | The same Windows device property, for devices that aren't paired over Bluetooth | Whatever Windows Settings shows a percentage for |
| USB 2.4 GHz receivers, wired and Bluetooth HID | Standard HID battery usages: Generic Device Controls *Battery Strength* (0x06:0x20), Battery System *Relative/Absolute State of Charge* (0x85:0x64/0x65) | Receivers that follow the HID standard (brand-neutral) |

Both are read from the same device property that Windows Settings uses, so TaskBarBattery doesn't open its own connection to the device and doesn't compete with Windows for it.

## Planned (modular providers)

| Source | Status |
|---|---|
| Direct GATT Battery Service read for BLE devices Windows doesn't show a level for | Phase 2 |
| Xbox wireless controllers (`Windows.Gaming.Input` battery report) | Phase 2. Must be verified on hardware |

## Not supported through standard APIs

TaskBarBattery contains no brand-specific code. Devices that report battery only to their manufacturer's software, over private protocols, can't be read. Most 2.4 GHz receivers work this way, for example:

- **Logitech** Unifying / Bolt / Lightspeed receivers (HID++), including MX and G series *when used via the USB receiver*. Many of them do report battery when paired over **Bluetooth** instead.
- **Razer** HyperSpeed, **Corsair** Slipstream, **SteelSeries** Quantum, **HyperX** and similar 2.4 GHz gaming receivers.
- **Sony DualSense / DualShock** (battery is in a vendor-specific HID report).
- Devices connected by **USB cable** (they don't report a wireless battery level).

**How to check a device:** run `TaskBarBattery.exe --diagnose`. Section 4 lists every HID collection and marks those with a standard battery usage. Section 4b shows the levels that were read. If a device's receiver has no battery usage there, it uses a private protocol.

## Known Windows behaviour

- Windows 11 puts new tray icons in the **^** overflow. TaskBarBattery moves each new device icon onto the taskbar once, using the per-icon `IsPromoted` setting Windows keeps in `HKCU\Control Panel\NotifyIconSettings`. Each device keeps the same icon identity, so the choice is remembered across reconnects and reboots, as long as the exe stays in the same folder.
- Some headsets update their reported level only in 10% steps, or only when audio is connected.
