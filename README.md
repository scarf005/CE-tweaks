# [scarf] Combat Extended Tweaks

Optional gameplay tweaks for
[Combat Extended](https://github.com/CombatExtended-Continued/CombatExtended) on
RimWorld 1.7

## Features

- blast overpressure adds wall-aware, enclosed-space pressure effects, stuns,
  and internal injuries
- realistic autocannon explosions add impact-triggered blast effects to selected
  AP-HE ammunition
- blast propagation carries the excess explosion or overpressure damage of a
  destroyed body part to its parent part
- idle colonists automatically reload their weapons after higher-priority work

Overpressure and autocannon explosions are disabled by default.

## Configuration

`Defs/OverpressureSettings.xml` controls overpressure yield weighting, pressure
behavior, reflection, injury thresholds, and injury bands

Other mods can override yield, pressure, or disable overpressure on a projectile
`ThingDef`

```xml
<modExtensions>
  <li Class="CEOverPressure.OverpressureExtension">
    <tntEquivalentKg>2.2</tntEquivalentKg>
    <pressureMultiplier>1.0</pressureMultiplier>
    <disable>false</disable>
  </li>
</modExtensions>
```

A positive explicit yield also enables overpressure for projectile definitions
that would otherwise be filtered by damage type

Generated autocannon ammunition data:
[docs/AutocannonExplosions.md](docs/AutocannonExplosions.md)

## Build

Set `COMBAT_EXTENDED_DIR` if Combat Extended is installed outside the default
Steam Workshop location

`Source/` targets RimWorld 1.7 and references the local game from
`RIMWORLD_DIR`. RimWorld 1.7 reference assemblies are not public yet, so the
release workflow stops before building.

```sh
just test
just fmt
just build
just install
```
