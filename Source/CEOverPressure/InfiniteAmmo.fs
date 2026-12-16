namespace CEOverPressure

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open CombatExtended
open CombatExtended.Compatibility
open HarmonyLib
open LudeonTK
open RimWorld
open Verse
open Verse.AI
open Verse.Sound

/// Infinite ammo for Combat Extended guns, turrets, and mortars.
/// A magazine filled without consuming ammo is virtual: it remembers how many of its rounds were free,
/// so unloading never returns more ammo than was loaded.
module internal InfiniteAmmo =
    let same (a: obj | null) (b: obj | null) = obj.ReferenceEquals(a, b)

    let isPlayer (faction: Faction | null) =
        match faction with
        | null -> false
        | faction -> faction.IsPlayer

    let mode () = (Settings.current ()).InfiniteAmmoMode

    let appliesToFaction (faction: Faction | null) =
        let settings = Settings.current ()
        settings.EnableInfiniteAmmo && (not settings.InfiniteAmmoPlayerOnly || isPlayer faction)

    let private ownerFaction (comp: CompAmmoUser) : Faction | null =
        match comp.turret with
        | null ->
            match comp.Holder with
            | null -> null
            | holder -> holder.Faction
        | turret -> turret.Faction

    /// Autoloaders are ammo containers feeding turrets, so their own magazines stay finite.
    let appliesTo (comp: CompAmmoUser) =
        (Settings.current ()).EnableInfiniteAmmo && comp.UseAmmo && not (comp.parent :? Building_AutoloaderCE) && appliesToFaction (ownerFaction comp)

    let defaultAmmo (comp: CompAmmoUser) : AmmoDef | null =
        match comp.CurAmmoSet with
        | null -> null
        | ammoSet when isNull ammoSet.ammoTypes -> null
        | ammoSet ->
            let links = ammoSet.ammoTypes

            // The active verb's, because an underbarrel mode swaps in its own verb and ammo set.
            let defaultProjectile: ThingDef | null =
                match comp.CompEquippable with
                | null -> null
                | equippable ->
                    match equippable.PrimaryVerb with
                    | null -> null
                    | verb -> verb.verbProps.defaultProjectile

            match
                InfiniteAmmoPolicy.defaultIndex links.Count (fun index -> not (isNull defaultProjectile) && same links[index].projectile defaultProjectile)
            with
            | ValueSome index -> links[index].ammo
            | ValueNone -> null

    let preferredAmmo (comp: CompAmmoUser) : AmmoDef | null =
        match comp.SelectedAmmo, comp.CurrentAmmo with
        | NonNull selected, _ -> selected
        | Null, NonNull current -> current
        | Null, Null -> defaultAmmo comp

    let private holderHasAmmo (comp: CompAmmoUser) (ammo: AmmoDef) =
        match comp.Holder with
        | null -> false
        | holder -> not (isNull holder.inventory) && holder.inventory.innerContainer.Contains(ammo :> ThingDef)

    /// Ammo can be loaded for free when it is supplied, carried as a token, or is the default ammo in default reserve mode.
    let canLoadFree (comp: CompAmmoUser) (ammo: AmmoDef | null) (supplied: Thing | null) =
        match ammo with
        | null -> false
        | ammo ->
            InfiniteAmmoPolicy.freeByDefault (mode ()) (fun () -> same ammo (defaultAmmo comp))
            || (not (isNull supplied) && same supplied.def ammo)
            || holderHasAmmo comp ammo

    let saveKey = "ceInfiniteAmmoFreeRounds"

    /// Free rounds per magazine, because an underbarrel with its own magazine keeps it beside the main one on the same comp.
    /// Rounds added any other way, such as by autoloaders or reloads while infinite ammo is off, stay real.
    let private freeRounds = ConditionalWeakTable<CompAmmoUser, Dictionary<string, int>>()

    /// Not the ammo set: a shared underbarrel magazine, such as the incinerator's, changes ammo set without unloading.
    let private magazineKey (comp: CompAmmoUser) =
        match comp.parent.GetComp<CompUnderBarrel>() with
        | null -> InfiniteAmmoPolicy.magazineKey false false
        | underBarrel -> InfiniteAmmoPolicy.magazineKey underBarrel.usingUnderBarrel underBarrel.OneAmmoHolder

    /// Free rounds of the current magazine.
    [<return: Struct>]
    let (|VirtualMagazine|_|) (comp: CompAmmoUser) =
        match freeRounds.TryGetValue comp with
        | true, rounds ->
            let mutable count = 0
            if rounds.TryGetValue(magazineKey comp, &count) then ValueSome count else ValueNone
        | false, _ -> ValueNone

    /// A magazine without free rounds is no longer virtual.
    let private setFree (comp: CompAmmoUser) free =
        if free > 0 then
            freeRounds.GetOrCreateValue(comp)[magazineKey comp] <- free
        else
            match freeRounds.TryGetValue comp with
            | true, rounds -> rounds.Remove(magazineKey comp) |> ignore
            | false, _ -> ()

    let clearVirtual (comp: CompAmmoUser) = setFree comp 0

    let spendFree (comp: CompAmmoUser) firedRounds =
        match comp with
        | VirtualMagazine free -> setFree comp (InfiniteAmmoPolicy.remainingFreeRounds free firedRounds)
        | _ -> ()

    /// Drops the free rounds of a magazine about to become ammo items, so only its real rounds remain.
    let keepRealRounds (comp: CompAmmoUser) =
        match comp with
        | VirtualMagazine free ->
            clearVirtual comp
            comp.CurMagCount <- InfiniteAmmoPolicy.unloadableRounds free comp.CurMagCount
        | _ -> ()

    let exposeVirtualMagazines (comp: CompAmmoUser) =
        match Scribe.mode with
        | LoadSaveMode.Saving ->
            match freeRounds.TryGetValue comp with
            | true, rounds when rounds.Count > 0 ->
                let mutable saved = rounds
                Scribe_Collections.Look(&saved, saveKey, LookMode.Value, LookMode.Value)
            | _ -> ()
        | LoadSaveMode.LoadingVars ->
            let mutable loaded: Dictionary<string, int> | null = null
            Scribe_Collections.Look(&loaded, saveKey, LookMode.Value, LookMode.Value)

            match loaded with
            | NonNull loaded when loaded.Count > 0 -> freeRounds.AddOrUpdate(comp, loaded)
            | _ -> ()
        | _ -> ()

    /// Fills the magazine, completely or as a reload would, without consuming ammo, and counts the added rounds as free.
    let fillFree (comp: CompAmmoUser) (ammo: AmmoDef) full =
        if not (same comp.CurrentAmmo ammo) && comp.CurMagCount > 0 then
            comp.TryUnload(true) |> ignore

        comp.SelectedAmmo <- ammo
        comp.CurrentAmmo <- ammo
        let before = max 0 comp.CurMagCount

        let free =
            match comp with
            | VirtualMagazine free -> free
            | _ -> 0

        comp.CurMagCount <-
            if full then comp.MagSize else InfiniteAmmoPolicy.reloadedCount comp.Props.reloadOneAtATime comp.CurMagCount comp.CurAmmoCount comp.MagSize

        setFree comp (free + max 0 (comp.CurMagCount - before))

        match comp.turret with
        | NonNull turret -> turret.SetReloading(false)
        | Null -> ()

    let private hasBuildingToken (turret: Building_Turret) (ammo: AmmoDef) =
        match turret.Map with
        | Null -> false
        | NonNull map ->
            let adjacent = SimplePool<List<Thing>>.Get()

            try
                GenAdjFast.AdjacentThings8Way(turret, adjacent)

                adjacent.Exists(fun thing ->
                    match thing with
                    | :? Building_AutoloaderCE as loader ->
                        match loader.CompAmmoUser with
                        | NonNull loaderAmmo -> same loaderAmmo.CurrentAmmo ammo && loaderAmmo.CurMagCount > 0
                        | Null -> false
                    | _ -> false)
                || match turret.GetMannable() with
                   | NonNull mannable when not (isNull mannable.ManningPawn) ->
                       let reloader = mannable.ManningPawn

                       map.listerThings
                           .ThingsOfDef(ammo)
                           .Exists(fun thing ->
                               thing.Spawned
                               && not (thing.IsForbidden(reloader))
                               && reloader.CanReserveAndReach(LocalTargetInfo(thing), PathEndMode.ClosestTouch, reloader.NormalMaxDanger()))
                   | _ -> false
            finally
                adjacent.Clear()
                SimplePool<List<Thing>>.Return adjacent

    /// In default reserve mode an empty building magazine refills instantly with the default ammo,
    /// or with the selected alternate ammo while a token for it is reachable.
    let tryRefillBuilding (comp: CompAmmoUser | null) =
        match comp with
        | null -> false
        | comp when mode () = InfiniteAmmoMode.InfiniteDefaultReserve && comp.HasMagazine && comp.CurMagCount <= 0 && appliesTo comp ->
            match comp.turret, defaultAmmo comp with
            | NonNull turret, NonNull fallback ->
                let ammo =
                    match comp.SelectedAmmo with
                    | NonNull selected when not (same selected fallback) && hasBuildingToken turret selected -> selected
                    | _ -> fallback

                fillFree comp ammo false
                true
            | _ -> false
        | _ -> false

    let refillBuildings () =
        if Current.ProgramState = ProgramState.Playing then
            for map in Find.Maps do
                match map.GetComponent<TurretTracker>() with
                | NonNull tracker ->
                    for turret in tracker.Turrets do
                        tryRefillBuilding (turret.GetAmmo()) |> ignore
                | Null -> ()

    /// Stands in for the default ammo a pawn does not carry in default reserve mode. It is never spawned or stored.
    let private placeholders = ConditionalWeakTable<CompAmmoUser, Thing>()

    let placeholder (comp: CompAmmoUser) (ammo: AmmoDef) =
        match placeholders.TryGetValue comp with
        | true, thing when same thing.def ammo && not thing.Destroyed -> thing
        | _ ->
            let thing = ThingMaker.MakeThing(ammo)
            placeholders.AddOrUpdate(comp, thing)
            thing

    let pawnDefaultReserve (comp: CompAmmoUser) = mode () = InfiniteAmmoMode.InfiniteDefaultReserve && isNull comp.turret && appliesTo comp

[<HarmonyPatch(typeof<CompAmmoUser>, "PostExposeData")>]
module internal InfiniteAmmoExposePatch =
    let Postfix (__instance: CompAmmoUser) = InfiniteAmmo.exposeVirtualMagazines __instance

[<HarmonyPatch(typeof<CompAmmoUser>, "Notify_ShotFired")>]
module internal InfiniteAmmoShotPatch =
    /// Weapons without a magazine keep the round TryPrepareShot did not split off.
    let Prefix (__instance: CompAmmoUser) (__state: byref<int>) =
        __state <- __instance.CurMagCount
        not (InfiniteAmmo.appliesTo __instance) || __instance.HasMagazine && InfiniteAmmoPolicy.consumesShot (InfiniteAmmo.mode ()) __instance.CurMagCount

    let Postfix (__instance: CompAmmoUser) (__state: int) =
        InfiniteAmmo.spendFree __instance (__state - __instance.CurMagCount)

        if __instance.HasMagazine && __instance.CurMagCount <= 0 then
            InfiniteAmmo.clearVirtual __instance
            InfiniteAmmo.tryRefillBuilding __instance |> ignore

[<HarmonyPatch(typeof<CompAmmoUser>, "TryStartReload")>]
module internal InfiniteAmmoStartReloadPatch =
    let Prefix (__instance: CompAmmoUser) = not (InfiniteAmmo.tryRefillBuilding __instance)

[<HarmonyPatch(typeof<CompAmmoUser>, "HasAmmo", MethodType.Getter)>]
module internal InfiniteAmmoHasAmmoPatch =
    let Postfix (__instance: CompAmmoUser) (__result: byref<bool>) =
        if not __result && InfiniteAmmo.mode () = InfiniteAmmoMode.InfiniteDefaultReserve && InfiniteAmmo.appliesTo __instance then
            __result <- not (isNull (InfiniteAmmo.defaultAmmo __instance))

[<HarmonyPatch(typeof<CompAmmoUser>, "LoadAmmo")>]
module internal InfiniteAmmoLoadPatch =
    /// Free ammo to load instead of running Combat Extended's reload, if any.
    let private freeTarget (comp: CompAmmoUser) (ammo: Thing | null) : AmmoDef | null =
        if not (comp.HasMagazine && InfiniteAmmo.appliesTo comp) then
            null
        else
            let requested: AmmoDef | null =
                match ammo with
                | NonNull ammo ->
                    match ammo.def with
                    | :? AmmoDef as supplied -> supplied
                    | _ -> null
                | Null ->
                    match comp.SelectedAmmo with
                    | NonNull selected -> selected
                    | Null -> comp.CurrentAmmo

            if InfiniteAmmo.canLoadFree comp requested ammo then requested
            elif InfiniteAmmo.mode () = InfiniteAmmoMode.InfiniteDefaultReserve then InfiniteAmmo.defaultAmmo comp
            else null

    let Prefix (__instance: CompAmmoUser) (ammo: Thing | null) (emptyMag: bool) =
        match freeTarget __instance ammo with
        | NonNull target ->
            InfiniteAmmo.fillFree __instance target false

            // A turret's gun is held by no container, so the sound plays at the turret as Combat Extended's reload does.
            let holder: Thing =
                match __instance.turret with
                | null -> __instance.parent
                | turret -> turret

            match __instance.parent.def.soundInteract, holder.MapHeld with
            | NonNull sound, NonNull map -> sound.PlayOneShot(SoundInfo.op_Implicit (TargetInfo(holder.PositionHeld, map)))
            | _ -> ()

            false
        | Null ->
            // Applies regardless of settings: a real reload after infinite ammo is disabled can still replace free rounds.
            match __instance with
            | InfiniteAmmo.VirtualMagazine _ when
                InfiniteAmmoPolicy.replacesMagazine
                    __instance.Props.reloadOneAtATime
                    emptyMag
                    __instance.MagAmmoCount
                    (match ammo with
                     | null -> 0
                     | ammo -> ammo.stackCount)
                ->
                InfiniteAmmo.clearVirtual __instance
            | _ -> ()

            true

[<HarmonyPatch>]
module internal InfiniteAmmoUnloadPatch =
    let TargetMethod () = AccessTools.Method(typeof<CompAmmoUser>, "TryUnload", [| typeof<Thing>.MakeByRefType(); typeof<bool> |])

    /// Mirrors the early exits of CompAmmoUser.TryUnload, which leave the magazine untouched.
    let private unloads (comp: CompAmmoUser) forceUnload =
        comp.HasMagazine
        && (not (isNull comp.Holder) || not (isNull comp.turret))
        && comp.UseAmmo
        && comp.CurMagCount > 0
        && not (comp.Props.reloadOneAtATime && not forceUnload && InfiniteAmmo.same comp.SelectedAmmo comp.CurrentAmmo && isNull comp.turret)

    /// Applies regardless of settings, so a virtual magazine never turns into real ammo after infinite ammo is disabled.
    /// A magazine left empty unloads nothing, as the original does.
    let Prefix (__instance: CompAmmoUser) (forceUnload: bool) =
        if unloads __instance forceUnload then
            InfiniteAmmo.keepRealRounds __instance

[<HarmonyPatch(typeof<CompVariableAmmoUser>, "TryDoUnload")>]
module internal InfiniteAmmoCaliberUnloadPatch =
    /// Caliber switching drops the whole magazine directly, so only its real rounds may remain.
    let Prefix (__instance: CompVariableAmmoUser) = InfiniteAmmo.keepRealRounds __instance

[<HarmonyPatch(typeof<Thing>, "SmeltProducts")>]
module internal InfiniteAmmoSmeltPatch =
    /// Combat Extended smelts a gun's loaded magazine into ammo, so only its real rounds may remain.
    let Prefix (__instance: Thing) =
        match __instance.TryGetComp<CompAmmoUser>() with
        | null -> ()
        | comp -> InfiniteAmmo.keepRealRounds comp

[<HarmonyPatch(typeof<CompAmmoUser>, "TryPrepareShot")>]
module internal InfiniteAmmoPrepareShotPatch =
    /// Weapons without a magazine fire straight from inventory; a token or the default reserve fires without splitting off a round.
    let Prefix (__instance: CompAmmoUser) (__result: byref<bool>) =
        if __instance.HasMagazine || not (InfiniteAmmo.appliesTo __instance) then
            true
        else
            let preferred = InfiniteAmmo.preferredAmmo __instance

            let ammo: AmmoDef | null =
                if InfiniteAmmo.canLoadFree __instance preferred null then
                    preferred
                else
                    match __instance.TryFindAmmoInInventory() with
                    | true, found when not (isNull found) ->
                        match found.def with
                        | :? AmmoDef as found -> found
                        | _ -> null
                    | _ -> null

            match ammo with
            | null -> true
            | ammo ->
                __instance.SelectedAmmo <- ammo
                __instance.CurrentAmmo <- ammo
                __result <- true
                false

[<HarmonyPatch(typeof<CompAmmoUser>, "TryFindAmmoInInventory")>]
module internal InfiniteAmmoFindPatch =
    let Prefix (__instance: CompAmmoUser) (ammoThing: byref<Thing | null>) (__result: byref<bool>) =
        if InfiniteAmmo.pawnDefaultReserve __instance then
            match InfiniteAmmo.defaultAmmo __instance with
            | null -> true
            | fallback when InfiniteAmmo.same __instance.SelectedAmmo fallback ->
                ammoThing <- InfiniteAmmo.placeholder __instance fallback
                __result <- true
                false
            | _ -> true
        else
            true

    let Postfix (__instance: CompAmmoUser) (ammoThing: byref<Thing | null>) (__result: byref<bool>) =
        if not __result && InfiniteAmmo.pawnDefaultReserve __instance then
            match InfiniteAmmo.defaultAmmo __instance with
            | null -> ()
            | fallback ->
                __instance.SelectedAmmo <- fallback
                ammoThing <- InfiniteAmmo.placeholder __instance fallback
                __result <- true

[<HarmonyPatch(typeof<Building_TurretGunCE>, "SpawnSetup")>]
module internal InfiniteAmmoTurretSpawnPatch =
    let Postfix (__instance: Building_TurretGunCE) = InfiniteAmmo.tryRefillBuilding __instance.CompAmmo |> ignore

[<HarmonyPatch(typeof<Command_Reload>, "BuildAmmoOptions")>]
module internal InfiniteAmmoReloadMenuPatch =
    let private others = AccessTools.FieldRefAccess<Command_Reload, List<Command_Reload> | null>("others")

    /// Lists the default ammo a pawn does not carry by adding its placeholder to the cached ammo list while the menu is built.
    let Prefix (__instance: Command_Reload) (__state: byref<struct (List<Thing> * Thing) list>) =
        let commands =
            match others.Invoke(__instance) with
            | NonNull commands -> __instance :: List.ofSeq commands
            | Null -> [ __instance ]

        __state <-
            commands
            |> List.distinct
            |> List.choose (fun command ->
                match command.compAmmo with
                | NonNull comp when InfiniteAmmo.pawnDefaultReserve comp ->
                    match InfiniteAmmo.defaultAmmo comp, comp.CompInventory with
                    | NonNull fallback, NonNull inventory when not (inventory.ammoList.Exists(fun thing -> InfiniteAmmo.same thing.def fallback)) ->
                        let placeholder = InfiniteAmmo.placeholder comp fallback
                        inventory.ammoList.Add placeholder
                        Some(struct (inventory.ammoList, placeholder))
                    | _ -> None
                | _ -> None)

    let Finalizer (__state: struct (List<Thing> * Thing) list) =
        for struct (ammoList, placeholder) in __state do
            ammoList.Remove placeholder |> ignore

[<HarmonyPatch(typeof<GizmoAmmoStatus>, "BarLabel", MethodType.Getter)>]
module internal InfiniteAmmoGizmoPatch =
    let Postfix (__instance: GizmoAmmoStatus) (__result: byref<string>) =
        match __instance.compAmmo with
        | null -> ()
        | comp when InfiniteAmmo.mode () = InfiniteAmmoMode.InfiniteMagazine && comp.HasMagazine && comp.CurMagCount > 0 && InfiniteAmmo.appliesTo comp ->
            __result <- "∞"
        | _ -> ()

module internal InfiniteGrenades =
    let keepsItem (verb: Verb) =
        (Settings.current ()).EnableInfiniteGrenades
        && InfiniteAmmo.appliesToFaction (
            match verb.CasterPawn with
            | NonNull caster -> caster.Faction
            | Null -> null
        )

[<HarmonyPatch(typeof<Verb_ShootCEOneUse>, "SelfConsume")>]
module internal InfiniteOneUsePatch =
    let Prefix (__instance: Verb_ShootCEOneUse) = not (InfiniteGrenades.keepsItem __instance)

[<HarmonyPatch(typeof<Verb_ThrowGrenade>, "SelfConsume")>]
module internal InfiniteGrenadePatch =
    let Prefix (__instance: Verb_ThrowGrenade) = not (InfiniteGrenades.keepsItem __instance)

module internal InfiniteAmmoDebugActions =
    /// Fills a magazine the way infinite ammo does, so unloading afterwards returns only the rounds it held before.
    let private fill (comp: CompAmmoUser | null) =
        match comp with
        | NonNull comp when comp.UseAmmo && comp.HasMagazine && (comp.CurMagCount < comp.MagSize || not (InfiniteAmmo.same comp.SelectedAmmo comp.CurrentAmmo)) ->
            match InfiniteAmmo.preferredAmmo comp with
            | NonNull ammo ->
                InfiniteAmmo.fillFree comp ammo true
                true
            | Null -> false
        | _ -> false

    [<DebugAction("CE Tweaks", "Reload all guns, turrets, and mortars", allowedGameStates = AllowedGameStates.PlayingOnMap)>]
    let reloadAll () =
        let map = Find.CurrentMap
        let mutable guns = 0
        let mutable turrets = 0
        let mutable mortars = 0

        for pawn in map.mapPawns.AllPawnsSpawned do
            match pawn.equipment with
            | NonNull equipment when not (isNull equipment.Primary) && fill (equipment.Primary.TryGetComp<CompAmmoUser>()) -> guns <- guns + 1
            | _ -> ()

        match map.GetComponent<TurretTracker>() with
        | NonNull tracker ->
            for turret in tracker.Turrets do
                if fill (turret.GetAmmo()) then
                    if turret.def.building.IsMortar then mortars <- mortars + 1 else turrets <- turrets + 1
        | Null -> ()

        Messages.Message(
            "CE_Tweaks_InfiniteAmmo_DebugReloaded".Translate((box guns).Named("GUNS"), (box turrets).Named("TURRETS"), (box mortars).Named("MORTARS")).Resolve(),
            MessageTypeDefOf.TaskCompletion,
            false
        )

        Settings.log (fun () -> $"[CE-Tweaks] debug reload filled %d{guns} guns, %d{turrets} turrets, %d{mortars} mortars on {map}")
