namespace CEOverPressure

open System
open System.Collections.Generic
open CombatExtended
open HarmonyLib
open Verse

/// Lets CIWS turrets whose guns only carry CIWS verbs fire their loaded ammunition at ground targets
/// through Combat Extended's own turret targeting, warmup, burst, and cooldown.
module internal CiwsGroundFallback =
    [<Literal>]
    let private PenaltySeedSalt = 0x43495753

    /// Checked on every use, so a turret that changes faction or a setting changed at runtime takes effect at once.
    let servesTurret (turret: Thing) =
        let settings = Settings.current ()

        CiwsGroundFallbackRules.servesTurret settings.EnableCiwsGroundFallback settings.CiwsGroundFallbackPlayerOnly (InfiniteAmmo.isPlayer turret.Faction)

    let private isCiwsVerb (properties: VerbProperties) = typeof<VerbCIWS>.IsAssignableFrom properties.verbClass

    /// Guns of CIWS turrets without a ground verb, mapped to ground verb properties cloned from their primary CIWS verb.
    let private groundVerbProperties =
        lazy
            (let result = Dictionary<ThingDef, VerbProperties>()

             for turret in DefDatabase<ThingDef>.AllDefsListForReading do
                 match turret.building with
                 | NonNull building when typeof<Building_CIWS_CE>.IsAssignableFrom turret.thingClass ->
                     match building.turretGunDef with
                     | NonNull gun when not (result.ContainsKey gun) && CiwsGroundFallbackRules.needsGroundVerb isCiwsVerb gun.Verbs ->
                         let properties = (gun.Verbs |> Seq.tryFind _.isPrimary |> Option.defaultValue gun.Verbs[0]).MemberwiseClone()
                         properties.verbClass <- typeof<Verb_ShootCE>
                         properties.isPrimary <- false
                         result[gun] <- properties
                     | _ -> ()
                 | _ -> ()

             result)

    [<return: Struct>]
    let private (|GroundVerbTracker|_|) (turret: Building_TurretGunCE) =
        let mutable properties = Unchecked.defaultof<VerbProperties>

        match turret.Gun with
        | null -> ValueNone
        | gun when groundVerbProperties.Value.TryGetValue(gun.def, &properties) ->
            match gun.TryGetComp<CompEquippable>() with
            | null -> ValueNone
            | equippable -> ValueSome struct (equippable.verbTracker, properties)
        | _ -> ValueNone

    let private tryFindVerb (verbs: List<Verb>) (properties: VerbProperties) =
        let mutable result = ValueNone
        let mutable index = 0

        while result.IsNone && index < verbs.Count do
            if obj.ReferenceEquals(verbs[index].verbProps, properties) then
                result <- ValueSome verbs[index]

            index <- index + 1

        result

    let tryGroundVerb (turret: Building_TurretGunCE) =
        match turret with
        | GroundVerbTracker(struct (tracker, properties)) -> tryFindVerb tracker.AllVerbs properties
        | _ -> ValueNone

    /// Adds the ground verb to the gun's verb tracker, initialised as VerbTracker.InitVerb and CE's InitGun do.
    /// The gun def stays unchanged, so loading a save drops the saved verb silently and the next target search adds it again.
    let ensureGroundVerb (turret: Building_CIWS_CE) =
        match turret with
        | GroundVerbTracker(struct (tracker, properties)) when (tryFindVerb tracker.AllVerbs properties).IsNone ->
            let verb = Verb_ShootCE()
            verb.loadID <- $"{tracker.directOwner.UniqueVerbOwnerID()}_CETweaksGroundFallback"
            verb.verbProps <- properties
            verb.verbTracker <- tracker
            verb.caster <- turret
            verb.castCompleteCallback <- Action turret.BurstComplete
            tracker.AllVerbs.Add verb
            Settings.log (fun () -> $"[CE-Tweaks] %s{turret.ThingID} can fire at ground targets up to %.0f{properties.range} cells")
        | _ -> ()

    /// Decides once per projectile, from its ID, whether a ground fallback shot passes its intended target.
    let missesIntendedTarget (projectile: ProjectileCE) =
        match projectile.equipmentDef with
        | null -> false
        | gun when groundVerbProperties.Value.ContainsKey gun ->
            CiwsGroundFallbackRules.missesIntendedTarget
                (Settings.current ()).CiwsGroundAccuracyPenalty
                (Rand.ValueSeeded(Gen.HashCombineInt(projectile.thingIDNumber, PenaltySeedSalt)))
        | _ -> false

/// Adds the ground verb to served turrets before CE searches for targets, so its fallback search can use it.
[<HarmonyPatch(typeof<Building_Turret_MultiVerbs>, "TryFindNewTarget")>]
module internal CiwsGroundFallbackTargetPatch =
    let Prefix (__instance: Building_Turret_MultiVerbs) =
        match __instance with
        | :? Building_CIWS_CE as turret when CiwsGroundFallback.servesTurret turret -> CiwsGroundFallback.ensureGroundVerb turret
        | _ -> ()

/// Hands the turret's targeting, warmup, and burst to the ground verb whenever CE would fall back to an idle CIWS verb.
/// The ground verb never enters the saved activeVerb field, so removing the mod cannot leave a dangling verb reference.
[<HarmonyPatch(typeof<Building_Turret_MultiVerbs>, "AttackVerb", MethodType.Getter)>]
module internal CiwsGroundFallbackAttackVerbPatch =
    let Postfix (__instance: Building_Turret_MultiVerbs) (___activeVerb: Verb | null) (__result: byref<Verb | null>) =
        match __result with
        | :? VerbCIWS as verb when
            CiwsGroundFallbackRules.usesGroundVerb (not (isNull ___activeVerb)) (verb.state <> VerbState.Bursting) (fun () ->
                CiwsGroundFallback.servesTurret __instance)
            ->
            match CiwsGroundFallback.tryGroundVerb __instance with
            | ValueSome ground -> __result <- ground
            | ValueNone -> ()
        | _ -> ()

/// Fires the ground verb, the only Verb_ShootCE carrying CIWS verb properties, without CE's aimed-shot delay like the CIWS verbs,
/// so a new aerial target waits at most one ground burst and the turret cooldown.
[<HarmonyPatch(typeof<Verb_ShootCE>, "ShouldAim", MethodType.Getter)>]
module internal CiwsGroundFallbackAimPatch =
    let Prefix (__instance: Verb_ShootCE) (__result: byref<bool>) =
        match __instance.verbProps with
        | :? VerbProperties_CIWS ->
            __result <- false
            false
        | _ -> true

/// Applies the ground accuracy penalty: a penalized fallback shot cannot collide with its intended target.
[<HarmonyPatch(typeof<ProjectileCE>, "CanCollideWith")>]
module internal CiwsGroundFallbackCollisionPatch =
    let Prefix (__instance: ProjectileCE) (thing: Thing) (dist: byref<float32>) (__result: byref<bool>) =
        if obj.ReferenceEquals(thing, __instance.intendedTarget.Thing) && CiwsGroundFallback.missesIntendedTarget __instance then
            dist <- -1.0f
            __result <- false
            false
        else
            true
