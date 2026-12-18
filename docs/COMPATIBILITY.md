# Hardware compatibility

TaskBarBattery only shows battery levels that a device actually reports through standard Windows interfaces. It never estimates or invents a value. A connected device without a reported level is listed in the menu as "battery not reported" and gets no tray icon.

**Rule of thumb:** if *Settings → Bluetooth & devices* shows a battery percentage for a device, TaskBarBattery can show it.

## Supported now (v0.1)

| Connection | How the level is read | Typical devices |
|---|---|---|
| Bluetooth Classic (BR/EDR) | Battery level Windows receives over the hands-free profile (HFP battery indicator / Apple accessory extension) | Most headphones, headsets and earbuds |
| Bluetooth Low Energy | Battery level Windows reads from the standard GATT Battery Service (0x180F) | Many BLE mice, keyboards, pens, earbuds |

Both are read from the same device property that Windows Settings uses, so TaskBarBattery doesn't open its own connection to the device and doesn't compete with Windows for it.

## Planned (modular providers)

| Source | Status |
|---|---|
| Direct GATT Battery Service read for BLE devices Windows doesn't show a level for | Phase 2 |
| Xbox wireless controllers (`Windows.Gaming.Input` battery report) | Phase 2. Must be verified on hardware |
| Standard HID battery reporting (Generic Device Controls "Battery Strength") | Experimental; rarely implemented by devices |

## Not supported through standard APIs

These devices report battery only to their manufacturer's software, over private protocols:

- **Logitech** Unifying / Bolt / Lightspeed receivers (HID++), including MX and G series *when used via the USB receiver*. Many of them do report battery when paired over **Bluetooth** instead.
- **Razer** HyperSpeed, **Corsair** Slipstream, **SteelSeries** Quantum, **HyperX** and similar 2.4 GHz gaming receivers.
- **Sony DualSense / DualShock** (battery is in a vendor-specific HID report).
- Devices connected by **USB cable** (they don't report a wireless battery level).

Each of these would need a manufacturer-specific provider (`IBatteryProvider`). The architecture allows adding one without touching the tray code.

## Known Windows behaviour

- Windows 11 puts new tray icons in the **^** overflow. You choose once per icon which ones to show (menu → *Show icons on taskbar…*). Each device keeps the same icon identity, so the choice is remembered across reconnects and reboots, as long as the exe stays in the same folder.
- Some headsets update their reported level only in 10% steps, or only when audio is connected.
