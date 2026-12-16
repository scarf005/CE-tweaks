#load "../Source/CEOverPressure/InfiniteAmmoPolicy.fs"

open CEOverPressure

let assertEqual expected actual message =
    if expected <> actual then
        failwithf "%s: expected %A, got %A" message expected actual

assertEqual
    false
    (InfiniteAmmoPolicy.consumesShot InfiniteAmmoMode.InfiniteMagazine 5)
    "infinite magazine keeps a loaded round"

assertEqual
    true
    (InfiniteAmmoPolicy.consumesShot InfiniteAmmoMode.InfiniteMagazine 0)
    "infinite magazine still consumes from an empty magazine"

assertEqual
    true
    (InfiniteAmmoPolicy.consumesShot InfiniteAmmoMode.InfiniteReserve 5)
    "infinite reserve consumes magazine rounds"

assertEqual
    true
    (InfiniteAmmoPolicy.consumesShot InfiniteAmmoMode.InfiniteDefaultReserve 5)
    "default reserve consumes magazine rounds"

assertEqual 30 (InfiniteAmmoPolicy.reloadedCount false 3 1 30) "magazine reload fills the magazine"
assertEqual 4 (InfiniteAmmoPolicy.reloadedCount true 3 1 5) "single-round reload adds one item's rounds"
assertEqual 5 (InfiniteAmmoPolicy.reloadedCount true 4 3 5) "single-round reload stops at magazine size"

assertEqual 3 (InfiniteAmmoPolicy.unloadableRounds 27 30) "unloading skips rounds filled for free"
assertEqual 0 (InfiniteAmmoPolicy.unloadableRounds 30 30) "a fully free magazine returns nothing"
assertEqual 30 (InfiniteAmmoPolicy.unloadableRounds 0 30) "a magazine without free rounds returns every round"
assertEqual 0 (InfiniteAmmoPolicy.unloadableRounds 10 4) "free rounds beyond the magazine return nothing"
assertEqual 30 (InfiniteAmmoPolicy.unloadableRounds -1 30) "a negative free count keeps every round"
assertEqual 0 (InfiniteAmmoPolicy.unloadableRounds 0 -1) "a negative magazine count returns nothing"

assertEqual 17 (InfiniteAmmoPolicy.remainingFreeRounds 27 10) "fired rounds come out of the free rounds first"
assertEqual 0 (InfiniteAmmoPolicy.remainingFreeRounds 3 5) "free rounds run out before real ones"
assertEqual 27 (InfiniteAmmoPolicy.remainingFreeRounds 27 -2) "a magazine that grew keeps its free rounds"

assertEqual
    13
    (InfiniteAmmoPolicy.unloadableRounds (InfiniteAmmoPolicy.remainingFreeRounds 27 10) 30)
    "real rounds topped up after a free fill stay unloadable"

assertEqual
    (InfiniteAmmoPolicy.magazineKey false true)
    (InfiniteAmmoPolicy.magazineKey true true)
    "a shared underbarrel magazine keeps its free rounds under its other ammo set"

assertEqual
    false
    (InfiniteAmmoPolicy.magazineKey false false = InfiniteAmmoPolicy.magazineKey true false)
    "an underbarrel with its own magazine keeps its free rounds apart"

assertEqual
    true
    (InfiniteAmmoPolicy.replacesMagazine false false 30 75)
    "a real reload from a stack over one magazine replaces it"

assertEqual
    false
    (InfiniteAmmoPolicy.replacesMagazine false false 30 30)
    "a real reload from one magazine's worth tops it up"

assertEqual
    true
    (InfiniteAmmoPolicy.replacesMagazine false true 30 10)
    "a real reload into an emptied magazine replaces it"

assertEqual false (InfiniteAmmoPolicy.replacesMagazine true true 1 5) "single-round reloads keep the loaded rounds"

assertEqual ValueNone (InfiniteAmmoPolicy.defaultIndex 0 (fun _ -> true)) "no ammo types have no default"

assertEqual
    (ValueSome 2)
    (InfiniteAmmoPolicy.defaultIndex 3 ((=) 2))
    "default is the ammo firing the default projectile"

assertEqual (ValueSome 0) (InfiniteAmmoPolicy.defaultIndex 3 (fun _ -> false)) "default falls back to the first ammo"

assertEqual
    (ValueSome 1)
    (InfiniteAmmoPolicy.defaultIndex 3 (fun index -> index >= 1))
    "default is the first matching ammo"

for shells in 0..30 do
    for real in 0..30 do
        assertEqual
            (min real shells)
            (InfiniteAmmoPolicy.vehicleRefund real shells)
            "only remaining real vehicle rounds return to cargo"

assertEqual InfiniteAmmoMode.InfiniteDefaultReserve InfiniteAmmoPolicy.defaultMode "new games need no default ammo"

for mode in System.Enum.GetValues<InfiniteAmmoMode>() do
    for isDefault in [ false; true ] do
        let expected = mode = InfiniteAmmoMode.InfiniteDefaultReserve && isDefault

        assertEqual
            expected
            (InfiniteAmmoPolicy.freeByDefault mode (fun () -> isDefault))
            "only default reserve waives the default token"

for size in 1..30 do
    for real in 0..size do
        for fired in 0..size do
            let free = InfiniteAmmoPolicy.remainingFreeRounds (size - real) fired

            assertEqual
                (min real (size - fired))
                (InfiniteAmmoPolicy.unloadableRounds free (size - fired))
                "free fills never mint real rounds"
