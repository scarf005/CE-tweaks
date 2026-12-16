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
- infinite ammo lets guns, turrets, mortars, and Vehicle Framework turrets
  reload without using up ammo
- anti-air-only CIWS turrets, such as the Vanilla Furniture Expanded - Security
  anti-air turret, fire their loaded ammunition at hostile ground targets while
  no projectile or drop pod is in range, and return to anti-air after the
  current burst

Overpressure, autocannon explosions, and CIWS ground fire are disabled by
default and can be enabled independently in Mod Settings. By default only player
CIWS turrets fire at ground targets, and their ground shots miss their target
with the ground accuracy penalty chance, 50% by default. Blast propagation and
idle weapon reloading are enabled by default and can be disabled there.

## Infinite ammo

**Infinite default ammo** is on by default for the player faction. A gun can
reload its default ammo without crafting or carrying any. Carry one round of
another type to reload it repeatedly. Reload time still applies. Change the mode
or turn off **Infinite ammo** in Mod Settings:

- **Infinite reserve**: reloading uses no ammo while one round of that ammo is
  carried, brought to the turret, or in the vehicle's cargo
- **Infinite default ammo**: the default ammo needs no round at all and empty
  turrets and mortars refill instantly; other ammo types still need one round
- **Infinite magazine**: like infinite reserve, and loaded magazines never run
  out (the ammo bar shows ∞)

Unloading a magazine filled this way returns only the rounds that came from real
ammo. By default only the player faction benefits; grenades and thrown weapons
stay consumable unless **Infinite grenades** is enabled.

**Rebalance ammo** makes ammo a one-round token: recipes craft one round at a
configurable cost multiplier, traders stock a few rounds, ammo stacks hold one
round, and other factions drop one round per ammo type on each map. Larger
stacks in an existing save shrink to one round when it is next loaded. Arrows
and other recoverable ammo either keep their stack limit or stop being
recoverable. Changes apply when the Mod Settings window closes.

Not compatible with the separate Combat Extended Infinite Ammo mod.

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
