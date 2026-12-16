namespace CEOverPressure

/// How infinite ammo treats reloading and magazines.
type InfiniteAmmoMode =
    /// Reloading consumes no ammo once one compatible round is available.
    | InfiniteReserve = 0
    /// Like InfiniteReserve, but the default ammo needs no round and buildings refill it immediately.
    | InfiniteDefaultReserve = 1
    /// A loaded magazine never depletes.
    | InfiniteMagazine = 2

module internal InfiniteAmmoPolicy =
    let consumesShot mode magazineCount = mode <> InfiniteAmmoMode.InfiniteMagazine || magazineCount <= 0

    let reloadedCount reloadOneAtATime magazineCount roundsPerItem magazineSize =
        if reloadOneAtATime then min (magazineCount + roundsPerItem) magazineSize else magazineSize

    /// A magazine partly filled without consuming ammo returns only its other rounds.
    let unloadableRounds freeRounds magazineCount = max 0 (magazineCount - max 0 freeRounds)

    /// Vehicle saves track real rounds directly. CE saves track free rounds instead.
    let vehicleRefund realRounds shells = max 0 (min realRounds shells)

    let defaultMode = InfiniteAmmoMode.InfiniteDefaultReserve

    let inline freeByDefault mode ([<InlineIfLambda>] isDefault: unit -> bool) = mode = InfiniteAmmoMode.InfiniteDefaultReserve && isDefault ()

    /// Fired rounds come out of the free rounds first, so rounds loaded from real ammo stay unloadable longest.
    let remainingFreeRounds freeRounds firedRounds = max 0 (freeRounds - max 0 firedRounds)

    /// Names the magazine a weapon holds. Only an underbarrel with its own magazine keeps one beside the main magazine;
    /// a shared underbarrel magazine stays the main one under its other ammo set, and caliber switches unload it.
    let magazineKey usingUnderBarrel oneAmmoHolder = if usingUnderBarrel && not oneAmmoHolder then "underBarrel" else "main"

    /// Combat Extended's own reload replaces the loaded rounds, free ones included, unless it loads single rounds
    /// or adds a stack of at most one magazine to a magazine it was not told is empty.
    let replacesMagazine reloadOneAtATime emptyMagazine magazineItems stackCount = not reloadOneAtATime && (emptyMagazine || magazineItems < stackCount)

    /// Index of the ammo to treat as default: the first one firing the weapon's default projectile, else the first one.
    let inline defaultIndex count ([<InlineIfLambda>] firesDefaultProjectile: int -> bool) =
        if count <= 0 then
            ValueNone
        else
            let mutable index = 0

            while index < count && not (firesDefaultProjectile index) do
                index <- index + 1

            ValueSome(if index < count then index else 0)
