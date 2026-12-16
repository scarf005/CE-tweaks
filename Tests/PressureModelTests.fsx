#load "../Source/CEOverPressure/PressureModel.fs"
#load "../Source/CEOverPressure/IdleReloadPriority.fs"
#load "../Source/CEOverPressure/CiwsGroundFallbackRules.fs"

open System
open System.Globalization
open System.Xml.Linq
open CEOverPressure

let private settings =
    XDocument.Load("Defs/OverpressureSettings.xml").Root.Elements()
    |> Seq.exactlyOne

let private readFloat name =
    settings.Element(XName.Get name).Value
    |> fun value -> Single.Parse(value, CultureInfo.InvariantCulture)

let private parameters =
    { MetresPerCell = readFloat "metresPerCell"
      DamagePerKgTnt = readFloat "damagePerKgTnt"
      RadiusMetresPerKgTnt = readFloat "radiusMetresPerKgTnt"
      YieldExponent = readFloat "yieldExponent"
      DamageYieldWeight = readFloat "damageYieldWeight"
      MinimumYieldKg = readFloat "minimumYieldKg"
      MaximumYieldKg = readFloat "maximumYieldKg"
      MinimumPressureYieldKg = readFloat "minimumPressureYieldKg"
      RangeCoefficientMetres = readFloat "rangeCoefficientMetres"
      MinimumScaledDistance = readFloat "minimumScaledDistance"
      CloseRangeLimit = readFloat "closeRangeLimit"
      CloseCubicCoefficient = readFloat "closeCubicCoefficient"
      CloseOffset = readFloat "closeOffset"
      FarLinearCoefficient = readFloat "farLinearCoefficient"
      FarQuadraticCoefficient = readFloat "farQuadraticCoefficient"
      FarCubicCoefficient = readFloat "farCubicCoefficient"
      FarOffset = readFloat "farOffset"
      PressureUnitKPa = readFloat "pressureUnitKPa" }

let assertNear expected actual tolerance message =
    if abs (expected - actual) > tolerance then
        failwithf "%s: expected %f, got %f" message expected actual

assertNear 0.324f (PressureModel.estimateYieldKg parameters 100 2.5f) 0.001f "reference yield at 100 dmg, 2.5 rad"
assertNear 0.472f (PressureModel.estimateYieldKg parameters 100 5.0f) 0.001f "radius contribution at 5.0 rad"
assertNear 0.0f (PressureModel.estimateYieldKg parameters 0 2.5f) 0.0f "zero damage yield"
assertNear 0.0f (PressureModel.estimateYieldKg parameters 100 -1.0f) 0.0f "negative radius yield"

let private minimumClampedParameters =
    { parameters with
        MinimumYieldKg = 0.5f }

let private maximumClampedParameters =
    { parameters with
        MaximumYieldKg = 0.1f }

assertNear 0.5f (PressureModel.estimateYieldKg minimumClampedParameters 1 0.1f) 0.0f "minimum estimated yield"
assertNear 0.1f (PressureModel.estimateYieldKg maximumClampedParameters 100 2.5f) 0.0f "maximum estimated yield"

let private preparedPressure = PressureModel.prepare parameters 2.2f

assertNear 11892.0f (PressureModel.peakPressureKPa preparedPressure 0.5f) 0.01f "close-range pressure"
assertNear 65.2937f (PressureModel.peakPressureKPa preparedPressure 4.0f) 0.01f "far-range pressure"
assertNear 13.0059f (PressureModel.pressureRangeCells preparedPressure) 0.001f "pressure scan range"

assertNear
    (PressureModel.peakPressureKPa preparedPressure 0.0f)
    (PressureModel.peakPressureKPa preparedPressure 0.01f)
    0.0f
    "minimum scaled distance clamp"

let private belowMinimumPressure = PressureModel.prepare parameters 0.000125f

let private minimumPressure =
    PressureModel.prepare parameters parameters.MinimumPressureYieldKg

assertNear
    (PressureModel.peakPressureKPa minimumPressure 4.0f)
    (PressureModel.peakPressureKPa belowMinimumPressure 4.0f)
    0.0f
    "minimum pressure yield clamp"

assertNear 0.5f (PressureModel.pressureRangeCells belowMinimumPressure) 0.0001f "unclamped pressure scan range"
assertNear 0.0f (PressureModel.peakPressureKPa preparedPressure Single.MaxValue) 0.0f "non-negative far pressure"

let assertEqual expected actual message =
    if expected <> actual then
        failwithf "%s: expected %A, got %A" message expected actual

assertEqual 2.0f (IdleReloadPriority.choose true false 9.1f 2.0f) "idle reload uses idle priority"
assertEqual 0.0f (IdleReloadPriority.choose true true 9.1f 2.0f) "drafted pawns do not reload while idle"
assertEqual 0.0f (IdleReloadPriority.choose false false 9.1f 2.0f) "disabled idle reloading issues no reload job"
assertEqual 0.0f (IdleReloadPriority.choose true false 0.0f 2.0f) "ineligible weapons do not receive a reload priority"

let private isCiwsVerb verb = verb = "CIWS"

assertEqual false (CiwsGroundFallbackRules.needsGroundVerb isCiwsVerb []) "a gun without verbs gets no ground verb"

assertEqual
    true
    (CiwsGroundFallbackRules.needsGroundVerb isCiwsVerb [ "CIWS"; "CIWS" ])
    "a CIWS-only gun gets a ground verb"

assertEqual
    false
    (CiwsGroundFallbackRules.needsGroundVerb isCiwsVerb [ "Shoot"; "CIWS" ])
    "a gun with its own ground verb gets no extra verb"

assertEqual
    true
    (CiwsGroundFallbackRules.servesTurret true true true)
    "a player turret fires at ground targets when the fallback is limited to the player faction"

assertEqual
    false
    (CiwsGroundFallbackRules.servesTurret true true false)
    "a non-player turret keeps to anti-air when the fallback is limited to the player faction"

assertEqual
    true
    (CiwsGroundFallbackRules.servesTurret true false false)
    "a non-player turret fires at ground targets when the fallback serves every faction"

assertEqual false (CiwsGroundFallbackRules.servesTurret false false true) "the disabled fallback serves no turret"

let private enabled () = true
let private disabled () = false

assertEqual
    true
    (CiwsGroundFallbackRules.usesGroundVerb false true enabled)
    "an idle CIWS verb without an aerial target yields to the ground verb"

assertEqual false (CiwsGroundFallbackRules.usesGroundVerb true true enabled) "an aerial target keeps the CIWS verb"
assertEqual false (CiwsGroundFallbackRules.usesGroundVerb false false enabled) "a bursting CIWS verb finishes its burst"

assertEqual
    false
    (CiwsGroundFallbackRules.usesGroundVerb false true disabled)
    "the disabled fallback keeps the CIWS verb"

let private missedShots penalty =
    let rolls = 1000

    Seq.init rolls (fun index -> (float32 index + 0.5f) / float32 rolls)
    |> Seq.filter (CiwsGroundFallbackRules.missesIntendedTarget penalty)
    |> Seq.length

assertEqual 0 (missedShots 0.0f) "no penalty keeps every hit chance"
assertEqual 250 (missedShots 0.25f) "a 25% penalty leaves 75% of hits"
assertEqual 500 (missedShots 0.5f) "the default 50% penalty halves hits"
assertEqual 1000 (missedShots 1.0f) "a full penalty removes every hit on the target"
assertEqual false (CiwsGroundFallbackRules.missesIntendedTarget 0.0f 0.0f) "no penalty never misses the lowest roll"
assertEqual false (CiwsGroundFallbackRules.missesIntendedTarget 0.5f 0.5f) "a roll equal to the penalty hits"

assertEqual
    true
    (CiwsGroundFallbackRules.missesIntendedTarget 1.0f 0.99999994f)
    "a full penalty misses the highest roll"
