namespace CEOverPressure

open System
open System.Collections.Generic
open System.Threading
open HarmonyLib
open Verse

module internal ExplosionDamagePropagation =
    let propagating = new ThreadLocal<bool>()

    let overpressureDamageDefs =
        lazy (HashSet<DamageDef>(DefDatabase<OverpressureSettingsDef>.AllDefsListForReading |> Seq.choose (_.injuryDamageDef >> Option.ofObj)))

    let enabled () = (Settings.current ()).EnableBlastPropagation

    let affects (damageDef: DamageDef) = damageDef.isExplosive || overpressureDamageDefs.Value.Contains(damageDef)

    let finalizeAndAddInjuryMethod =
        AccessTools.Method(
            typeof<DamageWorker_AddInjury>,
            "FinalizeAndAddInjury",
            [| typeof<Pawn>
               typeof<float32>
               typeof<DamageInfo>
               typeof<DamageWorker.DamageResult> |]
        )

    /// Adds the excess as an injury directly, because TakeDamage would reapply the damage factors already in it.
    let finalizeAndAddInjury =
        AccessTools.MethodDelegate<Func<DamageWorker_AddInjury, Pawn, float32, DamageInfo, DamageWorker.DamageResult, float32>>(finalizeAndAddInjuryMethod)

[<HarmonyPatch>]
module internal ExplosionDamagePropagationPatch =
    let TargetMethod () = ExplosionDamagePropagation.finalizeAndAddInjuryMethod

    let Postfix
        (__instance: DamageWorker_AddInjury)
        (pawn: Pawn)
        (totalDamage: float32)
        (dinfo: DamageInfo)
        (result: DamageWorker.DamageResult)
        (__result: float32)
        =
        match dinfo.Def, dinfo.HitPart with
        | null, _
        | _, null -> ()
        | damageDef, hitPart when
            not ExplosionDamagePropagation.propagating.Value
            && ExplosionDamagePropagation.enabled ()
            && ExplosionDamagePropagation.affects damageDef
            && not (__instance :? DamageWorker_Blunt)
            && not (damageDef.harmAllLayersUntilOutside && hitPart.depth = BodyPartDepth.Inside)
            && pawn.health.hediffSet.PartIsMissing(hitPart)
            ->
            let mutable remainingDamage = totalDamage - __result
            let mutable propagatedDamage = dinfo
            ExplosionDamagePropagation.propagating.Value <- true

            try
                while remainingDamage > 1.0f
                      && not pawn.Dead
                      && pawn.health.hediffSet.PartIsMissing(propagatedDamage.HitPart)
                      && propagatedDamage.HitPart.parent <> null do
                    propagatedDamage.SetHitPart(propagatedDamage.HitPart.parent)

                    remainingDamage <-
                        remainingDamage - ExplosionDamagePropagation.finalizeAndAddInjury.Invoke(__instance, pawn, remainingDamage, propagatedDamage, result)
            finally
                ExplosionDamagePropagation.propagating.Value <- false
        | _ -> ()
