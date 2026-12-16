namespace CEOverPressure

open System.Collections.Generic
open RimWorld
open UnityEngine
open Verse

type CEOverPressureSettings() =
    inherit ModSettings()

    member val EnableOverpressure = false with get, set
    member val EnableAutocannonExplosions = false with get, set
    member val EnableBlastPropagation = true with get, set
    member val EnableIdleWeaponReloading = true with get, set
    member val EnableInfiniteAmmo = true with get, set
    member val InfiniteAmmoMode = InfiniteAmmoPolicy.defaultMode with get, set
    member val InfiniteAmmoPlayerOnly = true with get, set
    member val EnableInfiniteGrenades = false with get, set
    member val EnableAmmoBalancing = false with get, set
    member val LimitAmmoStacks = true with get, set
    member val AmmoStackGraphic = AmmoStackGraphic.Magazine with get, set
    member val RecoverableAmmoHandling = RecoverableAmmoHandling.KeepStackLimit with get, set
    member val AmmoRecipeCostMultiplier = 5.0f with get, set
    member val EnableCiwsGroundFallback = false with get, set
    member val CiwsGroundFallbackPlayerOnly = true with get, set
    member val CiwsGroundAccuracyPenalty = 0.5f with get, set
    member val EnableLogging = false with get, set

    /// Ammo balancing is part of the infinite ammo feature, so the master toggle gates it.
    member this.AmmoBalancingActive = this.EnableInfiniteAmmo && this.EnableAmmoBalancing

    member this.AmmoStackLimitActive = this.AmmoBalancingActive && this.LimitAmmoStacks

    override this.ExposeData() =
        let look (key, fallback) value =
            let mutable saved = value
            Scribe_Values.Look(&saved, key, fallback, false)
            saved

        this.EnableOverpressure <- look ("enableOverpressure", false) this.EnableOverpressure
        this.EnableAutocannonExplosions <- look ("enableAutocannonExplosions", false) this.EnableAutocannonExplosions
        this.EnableBlastPropagation <- look ("enableBlastPropagation", true) this.EnableBlastPropagation
        this.EnableIdleWeaponReloading <- look ("enableIdleWeaponReloading", true) this.EnableIdleWeaponReloading
        this.EnableInfiniteAmmo <- look ("enableInfiniteAmmo", true) this.EnableInfiniteAmmo
        this.InfiniteAmmoMode <- look ("infiniteAmmoMode", InfiniteAmmoPolicy.defaultMode) this.InfiniteAmmoMode
        this.InfiniteAmmoPlayerOnly <- look ("infiniteAmmoPlayerOnly", true) this.InfiniteAmmoPlayerOnly
        this.EnableInfiniteGrenades <- look ("enableInfiniteGrenades", false) this.EnableInfiniteGrenades
        this.EnableAmmoBalancing <- look ("enableAmmoBalancing", false) this.EnableAmmoBalancing
        this.LimitAmmoStacks <- look ("limitAmmoStacks", true) this.LimitAmmoStacks
        this.AmmoStackGraphic <- look ("ammoStackGraphic", AmmoStackGraphic.Magazine) this.AmmoStackGraphic
        this.RecoverableAmmoHandling <- look ("recoverableAmmoHandling", RecoverableAmmoHandling.KeepStackLimit) this.RecoverableAmmoHandling
        this.AmmoRecipeCostMultiplier <- look ("ammoRecipeCostMultiplier", 5.0f) this.AmmoRecipeCostMultiplier
        this.EnableCiwsGroundFallback <- look ("enableCiwsGroundFallback", false) this.EnableCiwsGroundFallback
        this.CiwsGroundFallbackPlayerOnly <- look ("ciwsGroundFallbackPlayerOnly", true) this.CiwsGroundFallbackPlayerOnly
        this.CiwsGroundAccuracyPenalty <- look ("ciwsGroundAccuracyPenalty", 0.5f) this.CiwsGroundAccuracyPenalty
        this.EnableLogging <- look ("enableLogging", false) this.EnableLogging

type CEOverPressureMod(contents: ModContentPack) as this =
    inherit Mod(contents)

    static let settingsWritten = Event<unit>()

    let mutable scrollPosition = Vector2.zero
    let mutable contentHeight = 0.0f

    do LongEventHandler.ExecuteWhenFinished(fun () -> this.GetSettings<CEOverPressureSettings>() |> ignore)

    /// Raised when the settings window closes, so features can apply settings that change game data.
    static member internal SettingsWritten = settingsWritten.Publish

    override this.SettingsCategory() = "CE_Tweaks_SettingsCategory".Translate().ToString()

    override this.WriteSettings() =
        base.WriteSettings()
        settingsWritten.Trigger()

    override this.DoSettingsWindowContents(canvas: Rect) =
        let view = Rect(0.0f, 0.0f, canvas.width - 16.0f, max canvas.height contentHeight)
        Widgets.BeginScrollView(canvas, &scrollPosition, view)
        let listing = Listing_Standard()
        listing.Begin(view)

        let settings = this.GetSettings<CEOverPressureSettings>()
        let changed = ref false
        let label key = $"CE_Tweaks_{key}_Label".Translate().ToString()
        let tooltip key = $"CE_Tweaks_{key}_Tooltip".Translate().ToString()

        let toggle key (current: bool) (update: bool -> unit) =
            let mutable value = current
            listing.CheckboxLabeled(label key, &value, tooltip key)

            if value <> current then
                update value
                changed.Value <- true

        let radio key active select =
            if listing.RadioButton(label key, active, tooltip = tooltip key) && not active then
                select ()
                changed.Value <- true

        let indented draw =
            listing.Indent()
            listing.ColumnWidth <- listing.ColumnWidth - 12.0f
            draw ()
            listing.ColumnWidth <- listing.ColumnWidth + 12.0f
            listing.Outdent()

        toggle "EnableOverpressure" settings.EnableOverpressure (fun value -> settings.EnableOverpressure <- value)
        toggle "EnableAutocannonExplosions" settings.EnableAutocannonExplosions (fun value -> settings.EnableAutocannonExplosions <- value)
        toggle "EnableBlastPropagation" settings.EnableBlastPropagation (fun value -> settings.EnableBlastPropagation <- value)
        toggle "EnableIdleWeaponReloading" settings.EnableIdleWeaponReloading (fun value -> settings.EnableIdleWeaponReloading <- value)
        toggle "EnableInfiniteAmmo" settings.EnableInfiniteAmmo (fun value -> settings.EnableInfiniteAmmo <- value)

        if settings.EnableInfiniteAmmo then
            indented (fun () ->
                for mode in
                    [| InfiniteAmmoMode.InfiniteReserve
                       InfiniteAmmoMode.InfiniteDefaultReserve
                       InfiniteAmmoMode.InfiniteMagazine |] do
                    radio $"InfiniteAmmoMode_{mode}" (settings.InfiniteAmmoMode = mode) (fun () -> settings.InfiniteAmmoMode <- mode)

                toggle "InfiniteAmmoPlayerOnly" settings.InfiniteAmmoPlayerOnly (fun value -> settings.InfiniteAmmoPlayerOnly <- value)
                toggle "EnableInfiniteGrenades" settings.EnableInfiniteGrenades (fun value -> settings.EnableInfiniteGrenades <- value)
                toggle "EnableAmmoBalancing" settings.EnableAmmoBalancing (fun value -> settings.EnableAmmoBalancing <- value)

                if settings.EnableAmmoBalancing then
                    indented (fun () ->
                        toggle "LimitAmmoStacks" settings.LimitAmmoStacks (fun value -> settings.LimitAmmoStacks <- value)

                        if settings.LimitAmmoStacks then
                            let graphicLabel (graphic: AmmoStackGraphic) = label $"AmmoStackGraphic_{graphic}"

                            if
                                listing.ButtonTextLabeled(
                                    label "AmmoStackGraphic",
                                    graphicLabel settings.AmmoStackGraphic,
                                    tooltip = tooltip "AmmoStackGraphic"
                                )
                            then
                                let options =
                                    [| AmmoStackGraphic.SingleRound
                                       AmmoStackGraphic.Magazine
                                       AmmoStackGraphic.FullBox |]
                                    |> Array.map (fun graphic ->
                                        FloatMenuOption(
                                            graphicLabel graphic,
                                            fun () ->
                                                settings.AmmoStackGraphic <- graphic
                                                settings.Write()
                                        ))

                                Find.WindowStack.Add(FloatMenu(List<FloatMenuOption>(options)))

                            for handling in
                                [| RecoverableAmmoHandling.KeepStackLimit
                                   RecoverableAmmoHandling.DisableRecovery |] do
                                radio $"RecoverableAmmo_{handling}" (settings.RecoverableAmmoHandling = handling) (fun () ->
                                    settings.RecoverableAmmoHandling <- handling)

                        let multiplier =
                            listing.SliderLabeled(
                                "CE_Tweaks_AmmoRecipeCostMultiplier_Label"
                                    .Translate($"%.1f{settings.AmmoRecipeCostMultiplier}".Named("MULTIPLIER"))
                                    .ToString(),
                                settings.AmmoRecipeCostMultiplier,
                                1.0f,
                                20.0f,
                                tooltip = tooltip "AmmoRecipeCostMultiplier"
                            )

                        let rounded = Mathf.Round(multiplier * 10.0f) / 10.0f

                        if rounded <> settings.AmmoRecipeCostMultiplier then
                            settings.AmmoRecipeCostMultiplier <- rounded
                            changed.Value <- true))
        toggle "EnableCiwsGroundFallback" settings.EnableCiwsGroundFallback (fun value -> settings.EnableCiwsGroundFallback <- value)

        if settings.EnableCiwsGroundFallback then
            indented (fun () ->
                toggle "CiwsGroundFallbackPlayerOnly" settings.CiwsGroundFallbackPlayerOnly (fun value -> settings.CiwsGroundFallbackPlayerOnly <- value)

                let penalty = settings.CiwsGroundAccuracyPenalty
                let penaltyLabel = "CE_Tweaks_CiwsGroundAccuracyPenalty_Label".Translate(penalty.ToStringPercent().Named("PENALTY")).ToString()
                let penaltyTooltip = "CE_Tweaks_CiwsGroundAccuracyPenalty_Tooltip".Translate().ToString()
                let selectedPenalty = GenMath.RoundTo(listing.SliderLabeled(penaltyLabel, penalty, 0.0f, 1.0f, tooltip = penaltyTooltip), 0.05f)

                if selectedPenalty <> penalty then
                    settings.CiwsGroundAccuracyPenalty <- selectedPenalty
                    changed.Value <- true)

        toggle "EnableLogging" settings.EnableLogging (fun value -> settings.EnableLogging <- value)

        if changed.Value then
            settings.Write()

        contentHeight <- listing.CurHeight
        listing.End()
        Widgets.EndScrollView()

module internal Settings =
    let current () = LoadedModManager.GetMod<CEOverPressureMod>().GetSettings<CEOverPressureSettings>()

    /// Logs only when enabled, so disabled logging never formats the message.
    let inline log ([<InlineIfLambda>] message: unit -> string) =
        if (current ()).EnableLogging then
            Log.Message(message ())
