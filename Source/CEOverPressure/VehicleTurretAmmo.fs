namespace CEOverPressure

open System.Reflection
open System.Runtime.CompilerServices
open HarmonyLib
open RimWorld
open Verse
open Verse.Sound

/// Infinite ammo for Vehicle Framework turrets. Vehicle Framework is optional, so its members are bound by reflection
/// and patched by hand only while it is active. Virtual magazines follow the same rule as CE: unloading returns only real rounds.
module internal VehicleTurretAmmo =
    let packageId = "SmashPhil.VehicleFramework"
    let saveKey = "ceInfiniteAmmoVirtualVehicleRealRounds"

    type private Marker = interface end

    [<NoEquality; NoComparison>]
    type private Access =
        { ShellCount: AccessTools.FieldRef<obj, int>
          LoadedAmmo: AccessTools.FieldRef<obj, ThingDef | null>
          SavedAmmo: AccessTools.FieldRef<obj, ThingDef | null>
          Vehicle: AccessTools.FieldRef<obj, Pawn | null>
          TurretDef: AccessTools.FieldRef<obj, Def>
          MagazineCapacity: AccessTools.FieldRef<obj, int>
          Ammunition: AccessTools.FieldRef<obj, ThingFilter | null>
          ReloadSound: AccessTools.FieldRef<obj, SoundDef | null>
          AllowsAmmo: MethodInfo
          Reload: MethodInfo
          ClearChamber: MethodInfo
          ActivateTimer: MethodInfo
          SetTarget: MethodInfo
          EventRegistry: PropertyInfo
          EventTrigger: PropertyInfo
          ExecuteEvents: MethodInfo
          ReloadEvent: FieldInfo }

    let mutable private access: Access voption = ValueNone

    let private bind (turret: System.Type) =
        let required name (member': 'Member | null) =
            match member' with
            | NonNull found -> found
            | Null -> failwith $"{turret.FullName}.{name} not found"

        let turretDef = (required "def" (AccessTools.Field(turret, "def"))).FieldType
        let registry = required "EventRegistry" (AccessTools.Property(turret, "EventRegistry"))
        let trigger = required "EventRegistry[]" (AccessTools.Property(registry.PropertyType, "Item"))

        { ShellCount = AccessTools.FieldRefAccess<int>(turret, "shellCount")
          LoadedAmmo = AccessTools.FieldRefAccess<ThingDef | null>(turret, "loadedAmmo")
          SavedAmmo = AccessTools.FieldRefAccess<ThingDef | null>(turret, "savedAmmoType")
          Vehicle = AccessTools.FieldRefAccess<Pawn | null>(turret, "vehicle")
          TurretDef = AccessTools.FieldRefAccess<Def>(turret, "def")
          MagazineCapacity = AccessTools.FieldRefAccess<int>(turretDef, "magazineCapacity")
          Ammunition = AccessTools.FieldRefAccess<ThingFilter | null>(turretDef, "ammunition")
          ReloadSound = AccessTools.FieldRefAccess<SoundDef | null>(turretDef, "reloadSound")
          AllowsAmmo = required "ContainsAmmoDefOrShell" (AccessTools.Method(turret, "ContainsAmmoDefOrShell", [| typeof<ThingDef> |]))
          Reload = required "Reload" (AccessTools.Method(turret, "Reload", [| typeof<ThingDef> |]))
          ClearChamber = required "TryClearChamber" (AccessTools.Method(turret, "TryClearChamber"))
          ActivateTimer = required "ActivateTimer" (AccessTools.Method(turret, "ActivateTimer", [| typeof<bool> |]))
          SetTarget = required "SetTarget" (AccessTools.Method(turret, "SetTarget", [| typeof<LocalTargetInfo> |]))
          EventRegistry = registry
          EventTrigger = trigger
          ExecuteEvents = required "ExecuteEvents" (AccessTools.Method(trigger.PropertyType, "ExecuteEvents"))
          ReloadEvent = required "VehicleTurretEventDefOf.Reload" (AccessTools.Field(AccessTools.TypeByName "Vehicles.VehicleTurretEventDefOf", "Reload")) }

    let private eligible (a: Access) turret =
        match a.Vehicle.Invoke(turret) with
        | null -> false
        | vehicle -> InfiniteAmmo.appliesToFaction vehicle.Faction

    let private defaultAmmo (a: Access) turret : ThingDef | null =
        match a.Ammunition.Invoke(a.TurretDef.Invoke(turret)) with
        | NonNull filter ->
            match Seq.tryHead filter.AllowedThingDefs with
            | Some ammo -> ammo
            | None -> null
        | Null -> null

    let private hasToken (a: Access) turret (ammo: ThingDef) =
        match a.Vehicle.Invoke(turret) with
        | NonNull vehicle when not (isNull vehicle.inventory) -> vehicle.inventory.innerContainer.Contains(ammo)
        | _ -> false

    let private canLoad (a: Access) turret (ammo: ThingDef) =
        eligible a turret
        && (a.AllowsAmmo.Invoke(turret, [| ammo |]) :?> bool)
        && (InfiniteAmmoPolicy.freeByDefault (InfiniteAmmo.mode ()) (fun () -> InfiniteAmmo.same ammo (defaultAmmo a turret)) || hasToken a turret ammo)

    /// Real rounds in a virtual magazine, keyed weakly by the turret.
    let private realRounds = ConditionalWeakTable<obj, StrongBox<int>>()

    let private markVirtual turret shells =
        let real = realRounds.GetValue(turret, fun _ -> StrongBox shells)
        real.Value <- InfiniteAmmoPolicy.vehicleRefund real.Value shells

    let private raiseReloadEvent (a: Access) turret =
        match a.EventRegistry.GetValue(turret), a.ReloadEvent.GetValue(null) with
        | NonNull registry, NonNull key ->
            match a.EventTrigger.GetValue(registry, [| key |]) with
            | NonNull trigger -> a.ExecuteEvents.Invoke(trigger, [||]) |> ignore
            | Null -> ()
        | _ -> ()

    /// Loads a full magazine without taking ammo from the vehicle's cargo.
    let reloadInternalPrefix (__instance: obj) (ammoDef: ThingDef | null) (__result: byref<bool>) =
        match access, ammoDef with
        | ValueSome a, NonNull ammo when canLoad a __instance ammo ->
            try
                // Vehicle Framework clears the chamber when switching away from the saved ammo; savedAmmoType itself stays its own.
                if not (InfiniteAmmo.same ammo (a.SavedAmmo.Invoke(__instance))) then
                    a.ClearChamber.Invoke(__instance, [||]) |> ignore

                markVirtual __instance (a.ShellCount.Invoke(__instance))
                a.LoadedAmmo.Invoke(__instance) <- ammo
                let turretDef = a.TurretDef.Invoke(__instance)
                a.ShellCount.Invoke(__instance) <- a.MagazineCapacity.Invoke(turretDef)
                raiseReloadEvent a __instance

                match a.ReloadSound.Invoke(turretDef), a.Vehicle.Invoke(__instance) with
                | NonNull sound, NonNull vehicle when vehicle.Spawned -> sound.PlayOneShot(SoundInfo.op_Implicit (TargetInfo(vehicle.Position, vehicle.Map)))
                | _ -> ()

                __result <- true
            with error ->
                Log.Error($"[CE-Tweaks] Virtual reload failed for vehicle turret {__instance}: {error}")
                __result <- false

            false
        | _ -> true

    /// A reload that took ammo from cargo replaces the magazine with real shells.
    let reloadInternalPostfix (__instance: obj) (__result: bool) (__runOriginal: bool) =
        if __runOriginal && __result then
            realRounds.Remove __instance |> ignore

    /// An empty turret without a round of its selected ammo reloads the default ammo in default reserve mode.
    let reloadIfEmptyPrefix (__instance: obj) =
        match access with
        | ValueSome a when a.ShellCount.Invoke(__instance) <= 0 && InfiniteAmmo.mode () = InfiniteAmmoMode.InfiniteDefaultReserve && eligible a __instance ->
            let selected =
                match a.LoadedAmmo.Invoke(__instance) with
                | NonNull loaded -> loaded
                | Null -> a.SavedAmmo.Invoke(__instance)

            match selected, defaultAmmo a __instance with
            | NonNull selected, _ when canLoad a __instance selected -> true
            | _, NonNull fallback ->
                a.Reload.Invoke(__instance, [| fallback |]) |> ignore
                false
            | _ -> true
        | _ -> true

    let consumeChamberedShotPrefix (__instance: obj) =
        match access with
        | ValueSome a -> not (InfiniteAmmo.mode () = InfiniteAmmoMode.InfiniteMagazine && a.ShellCount.Invoke(__instance) > 0 && eligible a __instance)
        | ValueNone -> true

    let consumeChamberedShotPostfix (__instance: obj) =
        match access, realRounds.TryGetValue __instance with
        | ValueSome a, (true, real) ->
            let shells = a.ShellCount.Invoke(__instance)

            if shells <= 0 then realRounds.Remove __instance |> ignore else real.Value <- InfiniteAmmoPolicy.vehicleRefund real.Value shells
        | _ -> ()

    /// Applies regardless of settings, so a virtual magazine never turns into cargo after infinite ammo is disabled.
    let tryClearChamberPrefix (__instance: obj) =
        match access, realRounds.TryGetValue __instance with
        | ValueSome a, (true, real) when not (isNull (a.LoadedAmmo.Invoke(__instance))) && a.ShellCount.Invoke(__instance) > 0 ->
            realRounds.Remove __instance |> ignore

            match InfiniteAmmoPolicy.vehicleRefund real.Value (a.ShellCount.Invoke(__instance)) with
            | real when real > 0 ->
                a.ShellCount.Invoke(__instance) <- real
                true
            | _ ->
                a.LoadedAmmo.Invoke(__instance) <- null
                a.ShellCount.Invoke(__instance) <- 0
                a.ActivateTimer.Invoke(__instance, [| box true |]) |> ignore
                a.SetTarget.Invoke(__instance, [| box LocalTargetInfo.Invalid |]) |> ignore
                false
        | _ -> true

    let exposeDataPostfix (__instance: obj) =
        let mutable real =
            match realRounds.TryGetValue __instance with
            | true, real -> real.Value
            | false, _ -> -1

        Scribe_Values.Look<int>(&real, saveKey, -1, false)

        if Scribe.mode = LoadSaveMode.LoadingVars && real >= 0 then
            realRounds.AddOrUpdate(__instance, StrongBox real)

    /// Binds and patches Vehicle Framework's turret type; raises when a member is missing.
    let patchTurret (harmony: Harmony) (turret: System.Type) =
        access <- ValueSome(bind turret)
        let host = typeof<Marker>.DeclaringType

        let apply (target: string) (prefix: string) (postfix: string) =
            let patchMethod (name: string) : HarmonyMethod | null = if name = "" then null else HarmonyMethod(AccessTools.Method(host, name))

            match AccessTools.Method(turret, target) with
            | NonNull original -> harmony.Patch(original, prefix = patchMethod prefix, postfix = patchMethod postfix) |> ignore
            | Null -> failwith $"{turret.FullName}.{target} not found"

        apply "ReloadInternal" (nameof reloadInternalPrefix) (nameof reloadInternalPostfix)
        apply "ReloadIfEmpty" (nameof reloadIfEmptyPrefix) ""
        apply "ConsumeChamberedShot" (nameof consumeChamberedShotPrefix) (nameof consumeChamberedShotPostfix)
        apply "TryClearChamber" (nameof tryClearChamberPrefix) ""
        apply "ExposeData" "" (nameof exposeDataPostfix)

    let patch (harmony: Harmony) =
        if not (isNull (ModLister.GetActiveModWithIdentifier(packageId, ignorePostfix = true))) then
            try
                match AccessTools.TypeByName "Vehicles.VehicleTurret" with
                | NonNull turret -> patchTurret harmony turret
                | Null -> failwith "Vehicles.VehicleTurret not found"
            with error ->
                access <- ValueNone
                Log.Warning($"[CE-Tweaks] Vehicle Framework turrets keep finite ammo: {error.Message}")
