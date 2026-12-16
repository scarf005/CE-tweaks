namespace CEOverPressure

open RimWorld
open UnityEngine
open Verse

type CEOverPressureSettings() =
    inherit ModSettings()

    member val EnableOverpressure = false with get, set
    member val EnableAutocannonExplosions = false with get, set
    member val EnableBlastPropagation = true with get, set
    member val EnableIdleWeaponReloading = true with get, set
    member val EnableLogging = false with get, set

    override this.ExposeData() =
        let look (key, fallback) value =
            let mutable saved = value
            Scribe_Values.Look(&saved, key, fallback, false)
            saved

        this.EnableOverpressure <- look ("enableOverpressure", false) this.EnableOverpressure
        this.EnableAutocannonExplosions <- look ("enableAutocannonExplosions", false) this.EnableAutocannonExplosions
        this.EnableBlastPropagation <- look ("enableBlastPropagation", true) this.EnableBlastPropagation
        this.EnableIdleWeaponReloading <- look ("enableIdleWeaponReloading", true) this.EnableIdleWeaponReloading
        this.EnableLogging <- look ("enableLogging", false) this.EnableLogging

type CEOverPressureMod(contents: ModContentPack) as this =
    inherit Mod(contents)

    do LongEventHandler.ExecuteWhenFinished(fun () -> this.GetSettings<CEOverPressureSettings>() |> ignore)

    override this.SettingsCategory() = "CE_Tweaks_SettingsCategory".Translate().ToString()

    override this.DoSettingsWindowContents(canvas: Rect) =
        let listing = Listing_Standard()
        listing.Begin(canvas)

        let settings = this.GetSettings<CEOverPressureSettings>()
        let changed = ref false

        let toggle key (current: bool) (update: bool -> unit) =
            let mutable value = current
            listing.CheckboxLabeled($"CE_Tweaks_{key}_Label".Translate().ToString(), &value, $"CE_Tweaks_{key}_Tooltip".Translate().ToString())

            if value <> current then
                update value
                changed.Value <- true

        toggle "EnableOverpressure" settings.EnableOverpressure (fun value -> settings.EnableOverpressure <- value)
        toggle "EnableAutocannonExplosions" settings.EnableAutocannonExplosions (fun value -> settings.EnableAutocannonExplosions <- value)
        toggle "EnableBlastPropagation" settings.EnableBlastPropagation (fun value -> settings.EnableBlastPropagation <- value)
        toggle "EnableIdleWeaponReloading" settings.EnableIdleWeaponReloading (fun value -> settings.EnableIdleWeaponReloading <- value)
        toggle "EnableLogging" settings.EnableLogging (fun value -> settings.EnableLogging <- value)

        if changed.Value then
            settings.Write()

        listing.End()

module internal Settings =
    let current () = LoadedModManager.GetMod<CEOverPressureMod>().GetSettings<CEOverPressureSettings>()

    /// Logs only when enabled, so disabled logging never formats the message.
    let inline log ([<InlineIfLambda>] message: unit -> string) =
        if (current ()).EnableLogging then
            Log.Message(message ())
