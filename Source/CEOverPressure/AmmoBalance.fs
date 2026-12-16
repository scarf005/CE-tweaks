namespace CEOverPressure

open System
open System.Collections.Generic
open System.Reflection
open System.Runtime.CompilerServices
open CombatExtended
open HarmonyLib
open RimWorld
open Verse

/// Ammo balancing for infinite ammo: one round is enough to reload, so ammo is crafted, traded, and carried a round at a time.
/// Def values are captured before their first change and written back when balancing turns off.
module internal AmmoBalance =
    [<Struct>]
    type private RecipeValues =
        { ProductCount: int
          WorkAmount: float32
          Label: string | null
          Description: string | null
          Ingredients: float32 array }

    let private recipes = Dictionary<RecipeDef, RecipeValues>()
    let private stackLimits = Dictionary<AmmoDef, int>()
    let private recoveryChances = Dictionary<ThingDef, float32>()
    let private stockRanges = Dictionary<StockGenerator, struct (IntRange * IntRange)>()

    let private cachedLabelCap = AccessTools.FieldRefAccess<Def, TaggedString>("cachedLabelCap")
    let private tagKinds = AccessTools.FieldRefAccess<StockGenerator_Tag, IntRange>("thingDefCountRange")
    let private categoryKinds = AccessTools.FieldRefAccess<StockGenerator_Category, IntRange>("thingDefCountRange")
    let private category = AccessTools.FieldRefAccess<StockGenerator_Category, ThingCategoryDef | null>("categoryDef")
    let private ammoTradeTags = [| "CE_Ammo"; "CE_MediumAmmo"; "CE_HeavyAmmo"; "CE_PreIndustrialAmmo" |]

    let private original (table: Dictionary<'Key, 'Value>) key (capture: 'Key -> 'Value) =
        if not (table.ContainsKey key) then
            table[key] <- capture key

        table[key]

    let private captureRecipe (recipe: RecipeDef) =
        { ProductCount = recipe.products[0].count
          WorkAmount = recipe.workAmount
          Label = recipe.label
          Description = recipe.description
          Ingredients = [| for ingredient in recipe.ingredients -> ingredient.GetBaseCount() |] }

    let private applyRecipes balancing multiplier =
        for recipe in DefDatabase<RecipeDef>.AllDefsListForReading do
            match recipe.products with
            | NonNull products when products.Count > 0 && (products[0].thingDef :? AmmoDef) && (balancing || recipes.ContainsKey recipe) ->
                let saved = original recipes recipe captureRecipe
                products[0].count <- if balancing then 1 else saved.ProductCount
                recipe.workAmount <- if balancing then saved.WorkAmount * multiplier else saved.WorkAmount

                recipe.label <- if balancing then InfiniteAmmoPolicy.rewriteProductCount saved.Label saved.ProductCount else saved.Label

                recipe.description <- if balancing then InfiniteAmmoPolicy.rewriteProductCount saved.Description saved.ProductCount else saved.Description

                recipe.ingredients
                |> Seq.iteri (fun index ingredient ->
                    if index < saved.Ingredients.Length then
                        let count = saved.Ingredients[index]
                        ingredient.SetBaseCount(if balancing then InfiniteAmmoPolicy.scaledIngredientCount count multiplier else count))

                cachedLabelCap.Invoke(recipe) <- TaggedString()
            | _ -> ()

    /// Applies recovery changes and returns the ammo that projectiles leave behind, such as arrows.
    let private applyRecovery disable =
        let recoverable = HashSet<ThingDef>()

        for def in DefDatabase<ThingDef>.AllDefsListForReading do
            match def.projectile with
            | NonNull projectile when (projectile.preExplosionSpawnThingDef :? AmmoDef) ->
                recoverable.Add projectile.preExplosionSpawnThingDef |> ignore

                if disable || recoveryChances.ContainsKey def then
                    let saved = original recoveryChances def (fun def -> def.projectile.preExplosionSpawnChance)
                    projectile.preExplosionSpawnChance <- if disable then 0.0f else saved
            | _ -> ()

        recoverable

    let private applyStackLimits limitStacks (handling: RecoverableAmmoHandling) =
        let recoverable = applyRecovery (limitStacks && handling = RecoverableAmmoHandling.DisableRecovery)

        for ammo in DefDatabase<AmmoDef>.AllDefsListForReading do
            let limit = limitStacks && not (handling = RecoverableAmmoHandling.KeepStackLimit && recoverable.Contains ammo)

            if limit || stackLimits.ContainsKey ammo then
                let saved = original stackLimits ammo _.stackLimit
                ammo.stackLimit <- if limit then 1 else saved

    let private isAmmoStock (generator: StockGenerator) =
        match generator with
        | :? StockGenerator_Tag as tag -> Array.contains tag.tradeTag ammoTradeTags
        | :? StockGenerator_Category as generator ->
            match category.Invoke(generator) with
            | NonNull def -> def.defName = "Ammo"
            | Null -> false
        | _ -> false

    let private setKinds (generator: StockGenerator) range =
        match generator with
        | :? StockGenerator_Tag as tag -> tagKinds.Invoke(tag) <- range
        | :? StockGenerator_Category as generator -> categoryKinds.Invoke(generator) <- range
        | _ -> ()

    let private captureStock (generator: StockGenerator) =
        match generator with
        | :? StockGenerator_Tag as tag -> struct (generator.countRange, tagKinds.Invoke(tag))
        | :? StockGenerator_Category as categoryGenerator -> struct (generator.countRange, categoryKinds.Invoke(categoryGenerator))
        | _ -> struct (generator.countRange, IntRange.One)

    let private applyTraders balancing =
        for trader in DefDatabase<TraderKindDef>.AllDefsListForReading do
            match trader.stockGenerators with
            | NonNull generators ->
                for generator in generators do
                    if isAmmoStock generator && (balancing || stockRanges.ContainsKey generator) then
                        let struct (count, kinds) = original stockRanges generator captureStock
                        let struct (minCount, maxCount) = InfiniteAmmoPolicy.traderCountRange
                        let struct (minKinds, maxKinds) = InfiniteAmmoPolicy.traderThingDefCountRange
                        generator.countRange <- if balancing then IntRange(minCount, maxCount) else count
                        setKinds generator (if balancing then IntRange(minKinds, maxKinds) else kinds)
            | Null -> ()

    /// Idempotent; runs after CE injects ammo recipes and whenever settings are written.
    let apply () =
        let settings = Settings.current ()
        applyRecipes settings.AmmoBalancingActive settings.AmmoRecipeCostMultiplier
        applyStackLimits settings.AmmoStackLimitActive settings.RecoverableAmmoHandling
        applyTraders settings.AmmoBalancingActive

        Settings.log (fun () ->
            $"[CE-Tweaks] ammo balancing %b{settings.AmmoBalancingActive}: %d{recipes.Count} recipes, %d{stackLimits.Count} ammo defs, %d{stockRanges.Count} stock generators tracked")

    let isLimited (def: ThingDef) =
        match def with
        | :? AmmoDef as ammo -> ammo.stackLimit = 1 && (Settings.current ()).AmmoStackLimitActive
        | _ -> false

    /// Clamps one stack of each limited ammo kind to a single round and returns the remaining stacks of those kinds.
    let surplus (things: seq<Thing>) =
        let kept = HashSet<ThingDef>()

        [| for thing in things do
               if isLimited thing.def then
                   if kept.Add thing.def then thing.stackCount <- 1 else yield thing |]

    let limitInventory (pawn: Pawn) =
        match pawn.inventory with
        | NonNull inventory when InfiniteAmmo.isPlayer pawn.Faction ->
            let extra = surplus (List<Thing>(inventory.innerContainer))

            for thing in extra do
                thing.Destroy()

            match pawn.TryGetComp<CompInventory>() with
            | NonNull comp -> comp.UpdateInventory()
            | Null -> ()
        | _ -> ()

    let refreshSpawnedAmmo () =
        if Current.ProgramState = ProgramState.Playing then
            for map in Find.Maps do
                for ammo in DefDatabase<AmmoDef>.AllDefsListForReading do
                    for thing in map.listerThings.ThingsOfDef(ammo) do
                        thing.DirtyMapMesh(map)

    let dropSaveKey = "ceTweaksLimitedAmmoDrops"

    /// Ammo kinds that non-player pawns already dropped on each map; with a stack limit of 1 one round per kind is loot enough.
    let private droppedKinds = ConditionalWeakTable<Map, HashSet<string>>()

    let claimDrop (map: Map) (def: ThingDef) = droppedKinds.GetValue(map, fun _ -> HashSet()).Add def.defName

    let exposeDrops (map: Map) =
        match Scribe.mode with
        | LoadSaveMode.Saving ->
            match droppedKinds.TryGetValue map with
            | true, kinds when kinds.Count > 0 ->
                let mutable saved = kinds
                Scribe_Collections.Look(&saved, dropSaveKey, LookMode.Value)
            | _ -> ()
        | LoadSaveMode.LoadingVars ->
            let mutable loaded: HashSet<string> | null = null
            Scribe_Collections.Look(&loaded, dropSaveKey, LookMode.Value)

            match loaded with
            | NonNull loaded when loaded.Count > 0 -> droppedKinds.AddOrUpdate(map, loaded)
            | _ -> ()
        | _ -> ()

[<HarmonyPatch(typeof<AmmoInjector>, "Inject")>]
module internal AmmoBalanceInjectPatch =
    let Postfix () = AmmoBalance.apply ()

[<HarmonyPatch>]
module internal AmmoStackGraphicPatch =
    let private subGraphics = AccessTools.FieldRefAccess<Graphic_Collection, Graphic array>("subGraphics")

    let TargetMethods () : MethodBase seq =
        [| AccessTools.Method(typeof<Graphic_StackCount>, "SubGraphicForStackCount")
           AccessTools.Method(typeof<Graphic_StackCountRanged>, "SubGraphicForStackCount") |]

    /// A single round would draw as one tiny cartridge, so limited stacks draw at least the chosen graphic.
    let Postfix (__instance: Graphic_Collection) (def: ThingDef) (__result: byref<Graphic>) =
        if AmmoBalance.isLimited def then
            let graphics = subGraphics.Invoke(__instance)
            let index = Array.IndexOf(graphics, __result)
            let minimum = InfiniteAmmoPolicy.minimumGraphicIndex (Settings.current ()).AmmoStackGraphic graphics.Length

            if index >= 0 && index < minimum then
                __result <- graphics[minimum]

[<HarmonyPatch(typeof<Thing>, "SpawnSetup")>]
module internal AmmoSpawnLimitPatch =
    /// Stacks saved before the limit was enabled are clamped silently instead of by vanilla's truncation error.
    let Prefix (__instance: Thing) =
        if __instance.stackCount > __instance.def.stackLimit && AmmoBalance.isLimited __instance.def then
            __instance.stackCount <- __instance.def.stackLimit

[<HarmonyPatch(typeof<StartingPawnUtility>, "GenerateStartingPossession")>]
module internal AmmoStartingPossessionPatch =
    let Postfix (__result: Thing | null) =
        match __result with
        | NonNull thing when AmmoBalance.isLimited thing.def -> thing.stackCount <- 1
        | _ -> ()

[<HarmonyPatch>]
module internal AmmoStartingItemsPatch =
    let TargetMethods () : MethodBase seq =
        [| AccessTools.Method(typeof<ScenPart_PlayerPawnsArriveMethod>, "DoDropPods")
           AccessTools.Method(typeof<ScenPart_PlayerPawnsArriveMethod>, "DoGravship") |]

    let Prefix (startingItems: List<Thing>) =
        for thing in AmmoBalance.surplus startingItems do
            startingItems.Remove thing |> ignore
            thing.Destroy()

[<HarmonyPatch(typeof<ScenPart_ScatterThings>, "GenerateIntoMap")>]
module internal AmmoScatterPatch =
    let private thingDef = AccessTools.FieldRefAccess<ScenPart_ThingCount, ThingDef | null>("thingDef")
    let private count = AccessTools.FieldRefAccess<ScenPart_ThingCount, int>("count")

    /// Scattered ammo would spawn as one stack per round, so the scenario count drops to one while the map generates.
    let Prefix (__instance: ScenPart_ScatterThings) (__state: byref<int voption>) =
        match thingDef.Invoke(__instance) with
        | NonNull def when AmmoBalance.isLimited def ->
            __state <- ValueSome(count.Invoke(__instance))
            count.Invoke(__instance) <- 1
        | _ -> __state <- ValueNone

    let Finalizer (__instance: ScenPart_ScatterThings) (__state: int voption) =
        match __state with
        | ValueSome original -> count.Invoke(__instance) <- original
        | ValueNone -> ()

[<HarmonyPatch(typeof<PawnWeaponGenerator>, "TryGenerateWeaponFor")>]
[<HarmonyAfter("CombatExtended.HarmonyCE")>]
module internal AmmoGeneratedPawnPatch =
    let Postfix (pawn: Pawn) = AmmoBalance.limitInventory pawn

[<HarmonyPatch(typeof<Pawn>, "SetFaction")>]
module internal AmmoJoinedPawnPatch =
    let Prefix (__instance: Pawn) (newFaction: Faction | null) (__state: byref<bool>) =
        __state <- not (InfiniteAmmo.isPlayer __instance.Faction) && InfiniteAmmo.isPlayer newFaction

    let Postfix (__instance: Pawn) (__state: bool) =
        if __state then
            AmmoBalance.limitInventory __instance

[<HarmonyPatch(typeof<Pawn_InventoryTracker>, "DropAllNearPawn")>]
module internal AmmoDropLimitPatch =
    /// Downed and killed pawns drop with forbid set; their surplus limited ammo is destroyed instead of scattering one stack per round.
    let Prefix (__instance: Pawn_InventoryTracker) (forbid: bool) =
        match __instance.pawn.MapHeld with
        | NonNull map when forbid && not (InfiniteAmmo.isPlayer __instance.pawn.Faction) ->
            for thing in List<Thing>(__instance.innerContainer) do
                if AmmoBalance.isLimited thing.def then
                    if AmmoBalance.claimDrop map thing.def then thing.stackCount <- 1 else thing.Destroy()
        | _ -> ()

[<HarmonyPatch(typeof<Map>, "ExposeData")>]
module internal AmmoDropSavePatch =
    let Postfix (__instance: Map) = AmmoBalance.exposeDrops __instance
