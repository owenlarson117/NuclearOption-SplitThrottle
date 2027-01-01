# SplitThrottle — Nuclear Option

> **Untested:** the 3D HUD gauges on this branch (`PhysicalHud.cs`) build, but have not been flown in game yet.
> Set `Hud3D = false` to turn them off. The `no-input-framework-hud` branch is the version without them.

Independent engine throttle control for HOTAS dual throttle setups.

Each throttle lever controls its own engine side (left/right). Works with twin-engine jets, quad-engine aircraft, and twin-prop planes. Afterburner effects respond per-engine — one side at full AB, the other at idle.

## Features

- **Automatic activation** — activates on supported aircraft, disables on helicopters/VTOL
- **HOTAS dual throttle** — reads joystick axes directly via Rewired controller API
- **Keyboard fallback** — bind individual engine up/down and sync as BepInEx keybinds (no extra input mod needed)
- **HUD gauges** — drives the game's own HUD throttle gauge from the split throttle; twin-engine aircraft get two gauges (Mirror or Outer layout) with an L/R readout
- **Per-engine afterburner** — visual flame effect matches individual throttle position
- **Configurable** — axis indices, controller name filter, aircraft blacklist, invert options

## Supported Engine Types

| Type | Aircraft |
|------|----------|
| Turbojet | Ifrit, Revoker, Darkreach, etc. |
| DuctedFan | Vortex, Medusa (tiltrotor) |
| ConstantSpeedProp | Cricket |
| PropFan | Brawler |

## Disabled Aircraft (configurable)

Chicane (attack helo), Tarantula, Ibis — these use collective/shared throttle.

## Installation

1. Install [BepInEx 5.x](https://github.com/BepInEx/BepInEx)
2. Drop `SplitThrottle.dll` into `BepInEx/plugins/`
3. Set keybinds in `BepInEx/config/com.noms.splitthrottle.cfg`, or in game with
   [Configuration Manager](https://github.com/BepInEx/BepInEx.ConfigurationManager) (F1)

## HOTAS Setup

Edit `BepInEx/config/com.noms.splitthrottle.cfg`:

```ini
[HOTAS]
LeftAxisIndex = 1       # Joystick axis for left throttle lever
RightAxisIndex = 0      # Joystick axis for right throttle lever
ControllerName = THROTTLE  # Partial name match for your throttle device
InvertLeft = false
InvertRight = false
```

## Keybinds (`[Keybinds]` in the config)

| Setting | Description |
|--------|-------------|
| LeftUp | Hold to increase left engine |
| LeftDown | Hold to decrease left engine |
| RightUp | Hold to increase right engine |
| RightDown | Hold to decrease right engine |
| Sync | Sync both engines to the current main throttle |

## HUD (`[HUD]` in the config)

| Setting | Default | Description |
|--------|---------|-------------|
| ShowSplitReadout | true | L/R readout on the HUD throttle gauge |
| DualGauges | true | Two gauges on twin-engine aircraft |
| DualGaugeLayout | Outer | `Mirror` or `Outer` |
| OuterGaugeScale | 1.25 | Spreads the outer gauge so the pointers don't overlap |
| ReadoutOffsetX / Y | 0 | Nudge the flat HUD readout (HUD pixels) |
| Hud3D | true | Show the split throttle on the 3D HUD too (untested) |
| OuterGaugeScale3D | 1.4 | Same as OuterGaugeScale, for the 3D HUD |

The old standalone overlay is still there as `[General] ShowOverlay` (off by default).

## Requirements

- [BepInEx 5.x](https://github.com/BepInEx/BepInEx)
