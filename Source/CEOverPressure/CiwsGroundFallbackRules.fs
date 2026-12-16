namespace CEOverPressure

/// Game-independent decisions of the CIWS ground fallback.
module internal CiwsGroundFallbackRules =
    /// A turret gun needs a ground verb only when every verb it has is a CIWS verb.
    let needsGroundVerb (isCiwsVerb: 'Verb -> bool) (verbs: 'Verb seq) = not (Seq.isEmpty verbs) && Seq.forall isCiwsVerb verbs

    /// The fallback serves a turret while it is enabled, and only player turrets while it is limited to the player faction.
    let servesTurret enabled playerOnly isPlayerTurret = enabled && (not playerOnly || isPlayerTurret)

    /// The ground verb stands in for an idle CIWS verb only while no CIWS verb has claimed an aerial target.
    let inline usesGroundVerb aerialTargetClaimed ciwsVerbIdle ([<InlineIfLambda>] turretServed: unit -> bool) =
        not aerialTargetClaimed && ciwsVerbIdle && turretServed ()

    /// A fallback shot whose uniform roll in [0, 1) falls below the penalty cannot hit its intended target,
    /// which multiplies the target's hit chance by (1 - penalty).
    let missesIntendedTarget (penalty: float32) (roll: float32) = roll < penalty
