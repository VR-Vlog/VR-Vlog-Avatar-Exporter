using System;
using System.Collections.Generic;

// Plays VRVLOG_avatar_animator (AvatarAnimatorData.cs) the way Unity's Animator
// plays the FX, Gesture and Action controllers in VRChat's playable graph
// (M15). No Unity/Editor dependency: the app drives it from a
// MonoBehaviour and the exporter's EditMode tests compare it with Unity 2022.3's
// Animator. Advance allocates nothing.
namespace VRVlog.AvatarAnimator
{
    // One instance per loaded avatar. The host sets parameters (Set), calls
    // Advance once per frame and writes Values to the targets. Values holds
    // every target's value after the last Advance: a target no layer wrote
    // keeps its previous value, starting from its Rest, except that a
    // parameter target goes back to its Rest (M11) and that, with more than
    // one controller playing, a target no controller covers is its Rest
    // (M15). For a morph target
    // that is the Unity BlendShape weight, not the glTF weight. Changed is
    // false after an Advance that skipped a settled frame (see Advance):
    // Values did not change, and the host need not write them.
    //
    // The marks name rules the README explains ("Avatar animator evaluator").
    // M1-M7, M11-M14, M17 and M19 are measured: Tests/AnimatorComparison records Unity's Animator
    // and Tools/Fixtures/AvatarAnimator replays the recordings here.
    // M1 an animated activeSelf is on above .001 in magnitude; M2 an exit
    // time e is crossed when the state's normalized time passes e (e >= 1
    // once, e < 1 at each loop after the start), and the rest of the frame
    // already advances the transition and its destination; M3 a layer whose
    // transition ended this frame starts none until the next; M4 a trigger
    // used by a transition is reset once every layer has stepped; M5 a
    // running transition whose interruption source is not none is
    // interrupted by Any State's transitions first, then by its source's or
    // destination's; ordered, a list stops before the running transition,
    // otherwise the running transition interrupts itself; an interrupted
    // transition blends from a still copy, and its source's time stops. A
    // side that is a state without a motion (or with one of no weight) with
    // Write Defaults holds no value, so a blend with such a side holds one
    // only by the other side's weight, and so does its still copy. Above
    // the base layer, a layer blending from such a copy writes over the
    // layers below (the rest when none wrote the target) by the part of
    // its blend that holds a value: the copy's part, nearing 1 with the
    // progress when the destination holds one (its motion writes the
    // target, or it is a Write Defaults motion that does not while the
    // copy holds a value, or a state with neither a motion nor Write
    // Defaults) and 0 when not. The value it writes that way goes from the
    // copy's toward the destination's only when the destination holds one
    // (measured in the stillCopy cases; the base layer's copy (M17) and a
    // stepped target blend as a copy that holds every value);
    // M6 for a target a state's motion does not write: mid-transition, when
    // the other side's motion writes it, a Write Defaults side gives the
    // rest; otherwise a Write Defaults state leaves it to the layers below
    // (the rest when none wrote it), and a state without Write Defaults
    // gives what the layers below leave (the last frame's value when none
    // wrote it) and applies it with the layer's weight. In a direct tree, whose
    // weights need not sum to 1, a Write Defaults state adds the rest only with
    // what the motions writing the target leave of 1 (none once they reach 1);
    // without Write Defaults the motions that do not write it add that value
    // with their own weights and what all the weights leave of 1 is the rest.
    // A motion whose weights are all 0 is a state without a motion, which gives, with Write Defaults,
    // the layers below (the rest when none wrote it); without, the layer's
    // own last value, held from the start of a transition out of it and
    // approached frame by frame in a transition into it. Unity poses a
    // humanoid layer whole or not at all, so each frame a layer poses or
    // does not (Output, measured in the hands and fxHands cases). It poses
    // when its state does, when the state it moves to does once that has
    // weight, and while the still copy of an interrupted blend (M5) is its
    // source and a part of the blend holds a pose: a side holds one unless
    // it is a state without a motion with Write Defaults, a clip that
    // writes no muscle too, and the muscles are written toward the rest
    // by the part that holds none (Unity can also pose in a frame in which
    // no clip with weight writes a muscle, by what the layer played
    // before: in the later transitions of a layer that was interrupted,
    // and in the states and transitions after a clip that writes a muscle.
    // That is not reproduced: see the decision record of 2026-12-29). A
    // controller covers the muscles of its mask in a frame one of its
    // layers poses whether or not a clip of it writes a muscle. A state poses when a
    // clip with weight of its motion writes a muscle, or when it has
    // neither a motion (of any weight) nor Write Defaults and so holds the
    // layer's own values; a motion writing no muscle, and a Write Defaults
    // state without a motion, do not. A layer that poses writes every
    // muscle it animates: each side gives what its motion writes, the rest
    // where it does not write the muscle or has no motion, and without a
    // motion or Write Defaults the layer's own last value, the rest when it
    // has none. A layer that does not pose writes no muscle, leaves what
    // the layers below wrote, and has no value of a muscle. A layer with a
    // state without Write Defaults keeps a value of every target the
    // controller animates, other than a muscle while it does not pose; M7 a layer under weight 1 blends over the
    // layers below it, or over the rest when none wrote the target; at
    // weight 0 that leaves the layers below (or the rest), and the layer
    // forgets its own values, as if it had never written them.
    // M11 a float parameter a clip animates is a target that M6 and M7
    // blend as a node, with one difference: in a transition into a state
    // without a motion or Write Defaults, the layer's own value of it starts
    // from the layer's last value and takes the rest where the source side
    // had it, instead of the last frame's value. After each frame the
    // parameter is what the layers wrote, or the controller's default when
    // none did; an int, bool or trigger with a curve stays at that default;
    // neither the host nor a Parameter Driver changes such a parameter, and
    // transitions and trees see the value of the frame before.
    // M12 a 2D Freeform Cartesian tree gives each child the smallest, over
    // the other children, of a weight that falls from 1 at its own position
    // to 0 at the other's along the line between the two, not below 0, and
    // then divides by the sum; a child without a motion is not in the tree,
    // and two children at one position do not limit each other.
    // M13 a 2D Simple Directional tree takes the two neighbouring directions
    // around the point (a child in the direction of an earlier one is left
    // out) and gives them and the centre the point's barycentric weights in
    // their triangle; past the line between the two it gives the two their
    // weights divided by their sum. At (0, 0), between neighbours 180 degrees
    // or more apart, or with one direction, the centre takes all. Without a
    // child at (0, 0) the centre's weight is shared equally by the
    // directions; with more than one, the first takes all at (0, 0) and no
    // child has weight anywhere else.
    // M14 a 2D Freeform Directional tree is M12 in polar terms, each child
    // away from (0, 0) starting from 1 minus its angle to the point divided
    // by 180 degrees instead of 1: the line
    // from child i to child j runs over the difference of their lengths
    // divided by the mean of the two, and over the signed angle from i to j;
    // the point's offset from i is its length minus i's, divided by the same
    // mean, and the signed angle from i to it. Against a child at (0, 0) the
    // angle is the other child's to the point, and the point's angle from the
    // centre is 0; at (0, 0) the point's angle from any child is 0. With no
    // weight left, or at (0, 0) without a child there, the children with a
    // motion share equally.
    // M8-M10 stay assumptions: M8 and M10 are VRChat behaviours that plain
    // Unity cannot record, and no recording covers M9. The frame in which
    // transitions see a driver's change is the one the export's check
    // against Unity with the SDK (AvatarAnimatorCrossCheck) measured; whether
    // VRChat itself agrees is not. M8 the behaviours of a state run when the transition into
    // it starts, the machines' (outer first) before the state's; a Parameter
    // Driver's operations wait until every layer has stepped and then apply
    // in that order, reading the values of that moment (a copy too), so no
    // transition sees them before the next frame, in its own layer or a
    // later one, as Unity does when the SDK drives from OnStateEnter; M9 a
    // state without a motion, or with a clip of length 0, is 1 second long;
    // M10 a layer or playable weight blend moves from the frame after the
    // behaviour that starts it, and a blend of 0 seconds applies at once.
    // M15 and M16 are assumptions too, from VRChat's documentation and its
    // SDK's playable graph; 5-3 measures them. M15 Gesture, Action and FX
    // play in that order, each over the ones before: a controller's layers
    // see only its own (M6 and M7 take the rest where none of its layers
    // wrote a target), and the controller's output then blends over what
    // the ones before it gave by its playable weight (1 at the start, 0 for
    // Action), which a Playable Layer Control sets; where it covers nothing
    // the ones before show through. How controllers lie over each other is
    // measured in Unity's playable graph (the turnOver, turnThree and cover
    // cases), for a target other than a muscle or a parameter: a
    // controller's layers start each frame from the values the controller
    // itself left in the last one, before it blended over the ones below,
    // and those are what a state without Write Defaults keeps. A layer with
    // a weight over 0 covers a target where a side of its blend does (the
    // destination once it has weight): a motion covers what a clip of it
    // with weight writes; with Write Defaults it covers nothing more, so a
    // target it does not write shows the controllers below, also one that
    // another state of the controller writes, and a state without a motion
    // covers nothing; without Write Defaults a motion covers every target
    // the layer's mask lets it move, the controller's own or not, with the
    // controller's value of it (the rest when it never wrote it), and a
    // state without a motion covers what the layer's last output covered.
    // The still copy of an interrupted blend covers what that blend did. A
    // layer resting at weight 0 covers nothing. The controller's value of a
    // target it covers blends over the ones below by its playable weight
    // (over the rest when none covers it), and a target no controller
    // covers is the rest. Stacked, a transition out of a state with neither
    // a motion nor Write Defaults blends from the layer's own value of the
    // frame before, so it nears its destination frame by frame; an Animator
    // playing the controller itself holds the value the transition started
    // with (M6; one controller alone in a playable graph is not measured,
    // and plays as in an Animator). A gesture or action controller whose
    // timing the evaluator cannot play as Unity (an additive layer, a synced
    // layer with Timing or of another shape, a blend tree of a kind it does
    // not know, or something that drives its transitions the export left out
    // of it) is skipped, and the others play as if it were not there. In the
    // FX only such a layer is skipped (a synced layer whose source is skipped
    // too): it writes nothing and runs no behaviour, and the FX's other layers
    // play as they do when it writes nothing; the first layer stays the base
    // layer whose mask counts for the FX (M16) even when skipped. What the export
    // left out of the FX that drives transitions names no layer, so the FX is
    // refused for it (Supports). A random with preventRepeats draws another
    // value than the parameter holds, evenly among the others of its range
    // (how VRChat draws again on a repeat is not measured). M16 a layer's
    // mask keeps it off the muscles of the body parts it leaves out and,
    // when it names transforms, off the translation, rotation and scale of
    // the nodes it leaves out (Unity's mask filters no other property), and
    // the FX applies no muscle when its base layer has no mask. The base
    // layer's mask also keeps the whole controller off the muscles of the
    // parts it leaves out and, when it names transforms, off the nodes it
    // leaves out, as VRChat is taken to mask the playable layer
    // with it (an assumption like the FX's; plain Unity does not: its upper
    // layers write there). Measured in Unity (the gestureAction and actionMask cases): a
    // controller writes every muscle it is not kept off, whether or not a clip
    // of it writes one (the stillCopyNoFist cases), at the rest where none of
    // its layers wrote one, over the controllers below. That holds for a frame in which one of its layers
    // poses (M6), whatever that layer's mask is; in a frame none does (the
    // fxHands cases: every layer rests in a state that does not pose), the
    // controller leaves every muscle to the controllers below, and a muscle
    // no controller writes is the rest.
    // M17 a controller's base layer mixes only the sides of a transition
    // that hold a value (M5): between a state without a motion with Write
    // Defaults and a state that holds one, the latter shows whole, from the
    // first frame of the transition into it, and through the transition out
    // of it and the frame in which that ends. A still copy counts as a side
    // that holds a value, the rest where the blend it stopped showed
    // nothing. The layers above the base layer blend by the progress
    // (measured in the baseLayer cases, alone in an Animator and stacked;
    // a transition that ends in the frame it starts, and a stepped target, are not measured).
    // M18 the four quaternion targets of a node's rotation are one turn,
    // which Unity blends whole (measured in a project of its own: see the
    // decision record of 2026-12-29 on rotations, and the rotation cases of
    // AvatarAnimatorCaptureTests). A tree adds its children in order, each
    // with the sign nearer the sum so far (what fills the weight its children
    // leave is added after them, the same way: measured in the turnTree
    // cases). Each side of a transition is scaled to length 1 before the
    // two blend, the destination with the sign nearer the source, and so is
    // the layer's own value before it blends over the layers below by its
    // weight, with the sign nearer theirs. What a layer writes has length 1,
    // so the value a later frame starts from has too. Under a playable
    // weight (M15) a turn the controller covers blends the same way over what
    // lies under the controller (measured in the turnOver...Sweep and
    // turnThree cases). A still copy that holds a turn by a part of its
    // weight only (M5) nears the destination's turn and shows over what lies
    // below by that part, each time as turns blend (measured in the
    // stillCopy...Turn cases). A node whose rotation targets are not all four
    // there, and an Euler target, blend one channel at a time as any float
    // does, and so does a still copy whose channels differ in that part.
    // M19 is what M15's cover rule gives for a target the controller does
    // not animate: a layer in whose blend a side is a state without Write
    // Defaults that plays a motion, or one without a motion after such a
    // side has played, covers what the controllers below wrote of it with
    // its rest, whole at any layer weight over 0 and mixed only by the
    // controller's playable weight. A state with Write Defaults covers none
    // of them. A mask that leaves a transform out keeps the layer from
    // covering it, the base layer's the whole controller (M16); no mask
    // filters another property. Measured in the covers cases on positions,
    // BlendShapes and active flags (rotation and scale in trial cases
    // only); materials, enabled flags and constraint weights follow the
    // same rule, not measured.
    public sealed class AvatarAnimatorEvaluator
    {
        // M9.
        public const double EmptyLength = 1;

        // M1: Animator applies this same test to activeSelf and Renderer.enabled.
        public static bool Active(double value) => Math.Abs((float)value) > .001f;

        // The omitted kinds that change how the controller moves: playing
        // without them would take other transitions than Unity.
        static readonly string[] TimingKinds = AvatarAnimatorData.TransitionOmittedKinds;

        static readonly string[] BlendTypes = { "1d", "direct", "2dSimpleDirectional", "2dFreeformCartesian", "2dFreeformDirectional" };

        // Whether this evaluator plays the data as Unity would. False when the
        // exporter left out something that drives the FX's transitions (the
        // data's Omitted, which names no layer), or a motion no skipped layer
        // plays is a blend tree of a kind it does not know.
        // A layer of the FX (Controllers[0]) that uses what is not implemented
        // yet is skipped (FxLayerSkipReasons), and so is a gesture or action
        // controller the evaluator cannot play (SkipReason); the rest plays as
        // if they were not there (M15), so this is true then. reason is null
        // when true. A morph target blends as an active
        // one does: its value is the Unity weight, which the host maps to the
        // glTF weight with Baked and End. A parameter target is M11.
        public static bool Supports(AvatarAnimatorData data, out string reason)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            reason = TimingReason(data.Omitted) ?? (data.Controllers.Count > 0 ? TimingReason(data.Controllers[0].Omitted) : null);
            if (reason != null) return false;
            var unknown = UnknownTrees(data);
            if (unknown == null) return true;
            // A motion only a skipped layer or controller plays does not count.
            var unplayed = new List<AvatarAnimatorData.Layer>();
            var fxReasons = FxLayerReasons(data, unknown);
            for (var l = 0; l < fxReasons.Length; l++)
                if (fxReasons[l] != null) unplayed.Add(data.Controllers[0].Layers[l]);
            for (var c = 1; c < data.Controllers.Count; c++)
                if (ControllerReason(data, c, unknown) != null) unplayed.AddRange(data.Controllers[c].Layers);
            var skipped = Reached(data, unplayed);
            for (var m = 0; m < data.Motions.Count; m++)
                if (!skipped.Contains(m) && UnsupportedTree(data.Motions[m]))
                {
                    reason = "Blend trees of type " + data.Motions[m].BlendType + " are not supported.";
                    return false;
                }
            return true;
        }

        static string TimingReason(List<AvatarAnimatorData.Omission> omitted)
        {
            foreach (var omission in omitted)
                if (Array.IndexOf(TimingKinds, omission.Kind) >= 0)
                    return "The export left out " + omission.Count + " " + omission.Kind + " entries that drive transitions.";
            return null;
        }

        static bool UnsupportedTree(AvatarAnimatorData.Motion motion) => motion.Type == "blendTree" && Array.IndexOf(BlendTypes, motion.BlendType) < 0;

        // Per motion: a blend tree of a kind the evaluator does not know that
        // the motion is or plays among its children (its index), or -1; null
        // when the data has none. The reader refuses such trees, so only data
        // built in memory has one. Worked out once per motion, so a layer
        // looks only at its states' motions.
        static int[] UnknownTrees(AvatarAnimatorData data)
        {
            if (!data.Motions.Exists(UnsupportedTree)) return null;
            var unknown = new int[data.Motions.Count];
            for (var m = 0; m < unknown.Length; m++) unknown[m] = UnsupportedTree(data.Motions[m]) ? m : -1;
            // Up from the children until nothing changes, at most the trees' depth.
            for (var changed = true; changed;)
            {
                changed = false;
                for (var m = 0; m < unknown.Length; m++)
                {
                    if (unknown[m] >= 0 || data.Motions[m].Type != "blendTree") continue;
                    foreach (var child in data.Motions[m].Children)
                        if (child.Motion >= 0 && child.Motion < unknown.Length && unknown[child.Motion] >= 0)
                        {
                            unknown[m] = unknown[child.Motion];
                            changed = true;
                            break;
                        }
                }
            }
            return unknown;
        }

        // The motions the layers' states play, their children too.
        static HashSet<int> Reached(AvatarAnimatorData data, IEnumerable<AvatarAnimatorData.Layer> layers)
        {
            var seen = new HashSet<int>();
            var pending = new Stack<int>();
            foreach (var layer in layers)
                foreach (var state in layer.States)
                    if (state.Motion >= 0) pending.Push(state.Motion);
            while (pending.Count > 0)
            {
                var m = pending.Pop();
                if (!seen.Add(m) || data.Motions[m].Type != "blendTree") continue;
                foreach (var child in data.Motions[m].Children)
                    if (child.Motion >= 0) pending.Push(child.Motion);
            }
            return seen;
        }

        // Why the evaluator cannot play the gesture or action controller, or
        // null when it can: an omission of its own that drives transitions,
        // or a layer it cannot play (LayerReason). A random that prevents
        // repeats is played as one that does not (M15).
        static string ControllerReason(AvatarAnimatorData data, int index, int[] unknown)
        {
            var controller = data.Controllers[index];
            var omitted = TimingReason(controller.Omitted);
            if (omitted != null) return omitted;
            for (var l = 0; l < controller.Layers.Count; l++)
            {
                var reason = LayerReason(data, controller, l, unknown);
                if (reason != null) return reason;
            }
            return null;
        }

        // Why the evaluator cannot play the layer, or null when it can: an
        // additive layer, a synced layer that affects timing or does not match
        // its source, a blend tree of another kind (UnknownTrees).
        static string LayerReason(AvatarAnimatorData data, AvatarAnimatorData.Controller controller, int index, int[] unknown)
        {
            var layer = controller.Layers[index];
            if (layer.Blending != "override") return "Additive layers are not supported.";
            if (layer.SyncedLayer >= 0 && layer.SyncedLayerAffectsTiming) return "Synced layers that affect timing are not supported.";
            if (layer.SyncedLayer >= 0 && (layer.SyncedLayer >= controller.Layers.Count || !AvatarAnimatorData.SyncedShape(layer, controller.Layers[layer.SyncedLayer])))
                return "A synced layer does not match its source layer.";
            if (unknown != null)
                foreach (var state in layer.States)
                    if (state.Motion >= 0 && unknown[state.Motion] >= 0)
                        return "Blend trees of type " + data.Motions[unknown[state.Motion]].BlendType + " are not supported.";
            return null;
        }

        // Per layer of the FX: why the evaluator skips it (LayerReason), or
        // null when it plays it. A synced layer moves with its source, so it
        // is skipped with it. Empty without an FX.
        static string[] FxLayerReasons(AvatarAnimatorData data, int[] unknown)
        {
            if (data.Controllers.Count == 0) return Array.Empty<string>();
            var fx = data.Controllers[0];
            var reasons = new string[fx.Layers.Count];
            for (var l = 0; l < reasons.Length; l++) reasons[l] = LayerReason(data, fx, l, unknown);
            // A source is not synced itself (AvatarAnimatorData.Read), and one out of range has a reason already.
            for (var l = 0; l < reasons.Length; l++)
                if (reasons[l] == null && fx.Layers[l].SyncedLayer >= 0 && reasons[fx.Layers[l].SyncedLayer] != null)
                    reasons[l] = "The source layer of this synced layer is skipped.";
            return reasons;
        }

        // VRChat's playable layers from the bottom: the gesture, the action,
        // then the FX on top (Controllers holds the FX first).
        static readonly string[] PlayOrder = { "gesture", "action", "fx" };

        // A playable's weight before a Playable Layer Control moves it: the
        // action rests at 0 until an emote raises it, the others at 1.
        static double PlayableRest(string playable) => playable == "action" ? 0 : 1;

        // Unity's AvatarMaskBodyPart of the muscle (HumanTrait.MuscleName's
        // order): Body 1, Head 2 (neck, head, eyes, jaw), LeftLeg 3,
        // RightLeg 4, LeftArm 5 and RightArm 6 (shoulder to hand),
        // LeftFingers 7, RightFingers 8.
        internal static int MuscleBodyPart(int muscle) =>
            muscle < 9 ? 1 : muscle < 21 ? 2 : muscle < 29 ? 3 : muscle < 37 ? 4 : muscle < 46 ? 5 : muscle < 55 ? 6 : muscle < 75 ? 7 : 8;

        const int BoolType = 0, IntType = 1, FloatType = 2, TriggerType = 3;

        sealed class Side
        {
            internal double[] Accumulated, AccumulatedWeight, Value;
            // A stepped target's Accumulated is the value of the motion of
            // the most weight, Best that weight.
            internal double[] Best;
            internal int[] Stamp;
            internal int Current;
            internal double Total;
            // M6: whether a clip with weight writes a muscle, which makes the
            // state pose: the muscles it does not write are the rest.
            internal bool Muscles;
        }

        sealed class LayerRun
        {
            internal AvatarAnimatorData.Layer Layer;
            // Index in the evaluator's layers; Controller the index in
            // Data.Controllers; First whether it is its controller's base layer;
            // Skipped whether it is a layer of the FX the evaluator skips
            // (FxLayerSkipReasons): it keeps its index but never steps or writes.
            internal int Index, Source = -1, Controller;
            internal bool First, Skipped;
            // Whether Animated holds every target the controller animates
            // (no mask leaves one out), so the layer may pass them all through.
            internal bool AnimatesAll;
            internal int[] Animated;
            // Out holds this layer's value of Animated[k] after the last Advance.
            internal double[] Out, Snapshot, Held;
            // M11: a parameter's value of its own in an empty state without
            // Write Defaults, which a node takes from Out.
            internal double[] Own;
            internal bool[] OutWritten, SnapshotWritten;
            // M5: how much of the layer's blend holds a value of Animated[k], and that
            // value alone (Mix): a state without a motion with Write Defaults holds none,
            // so a blend with one holds a value by the other side's weight only. Pose is
            // the same of the layer's pose. The still copy of an interrupted blend keeps them.
            // The arrays are null for a layer no still copy of which reads them: a base
            // layer, and one none of whose transitions may be interrupted.
            internal double[] Share, SnapshotShare, Mix, SnapshotMix;
            internal double Pose, SnapshotPose;
            // Whether the source and the destination of the last Output held values (Holds).
            internal bool SourceHolds, NextHolds;
            // M17: how far the values of the last Output were from the source's toward
            // the destination's: the progress, but in a base layer's blend only one side
            // of which holds a value, that side whole. Left is the state the layer's
            // transition left when it ended in this frame's Step (or -1), LeftTime its
            // time and LeftFrozen whether it was a still copy: Output decides whether
            // the blend shows one frame more.
            internal double Blend;
            internal int Left = -1;
            internal double LeftTime;
            internal bool LeftFrozen;
            // M6: whether the layer poses this frame (Output).
            internal bool Poses;
            internal bool Started, Transitioning, Frozen, ActiveFromAny;
            internal int State = -1, Next = -1;
            internal double Time, NextTime, Progress;
            internal float TransitionUnit;
            internal AvatarAnimatorData.Transition Active;
            internal double Weight, WeightFrom, WeightGoal, WeightDuration, WeightElapsed;
            internal bool WeightBlending;
            internal int EnterSerial, EnteredState = -1, SeenEnterSerial, InterruptSerial, SeenInterruptSerial, HeldSerial;
            // Per state: the indexes in Animated of the targets its motion writes.
            internal int[][] StateKeys;
            // Per state, whether its motion has a clip that writes a muscle.
            internal bool[] StateMuscles;
            // The state in which the layer passed the other targets through in
            // the last frame (see Output), or -1. Out does not hold those targets then.
            internal int Passed = -1;
            // The state's and the transition's destination's lengths while the
            // evaluator is settled (see Advance).
            internal double SettledLength, SettledNextLength;
            // Mid-transition: whether a value of the last Output depended on
            // the progress (the two sides gave a target different values).
            internal bool Mixed;
            // While settled: the transitions with an exit time that may be
            // taken once the state's time (WatchTime) or the destination's
            // (WatchNext) crosses it, and the times and progress the frame
            // being skipped reaches.
            internal List<AvatarAnimatorData.Transition> WatchTime, WatchNext;
            internal double PendingTime, PendingNext, PendingProgress;
            // The transition of no length without an exit time by which the
            // layer, resting in a state, entered that state again this frame (or null).
            internal AvatarAnimatorData.Transition Repeated;
            // M18: the turns whose four targets are all in Animated, each as
            // their indexes there (x, y, z, w); per index in Animated its turn
            // here (-1 none); and per turn the Output that last gave it.
            internal int[][] Turns;
            internal int[] TurnOf, TurnSeen;
            // M15, with more than one controller playing (null otherwise): whether
            // the layer's last Output covered Animated[k], and the same of the still
            // copy; whether it covered every target its mask lets it move; and,
            // when its mask or the base layer's names transforms, the translation,
            // rotation and scale targets of the nodes they let it move (null: all
            // of them).
            internal bool[] OutCovered, SnapshotCovered;
            internal bool CoversAll, SnapshotCoversAll;
            internal int[] Unmasked;
        }

        readonly AvatarAnimatorData data;
        readonly Func<int, double> random;
        readonly int[] types;
        readonly double[] parameters;
        readonly double[] rest, values;
        // The values at the start of this frame and of the last one.
        double[] previous, lastPrevious;
        readonly bool[] written;
        // Whether the motions of the controller being played write a target
        // other than a muscle, which a passing layer never writes (M6)
        // (one array per controller), and whether a layer passing every such
        // target through (see Output) has marked them all written this frame;
        // Wrote reads both.
        bool[] isAnimated;
        readonly bool[][] controllerAnimated;
        // Per controller: the muscle targets it writes over the controllers
        // below, its layers' or not (M16), or null when it has no layer.
        readonly bool[][] controllerPose;
        bool animatedWritten;
        // M16: whether a layer of the controller playing poses this frame.
        bool posed;
        // Per controller: the range of its layers in layers (an empty range
        // when it is skipped), why it is skipped (null when it plays) and its
        // playable weight with the Playable Layer Control blend moving it.
        readonly int[] controllerStart, controllerEnd;
        readonly string[] skipReasons;
        // Per layer of the FX: why it is skipped, or null when it plays.
        readonly string[] fxLayerSkipReasons;
        readonly double[] playableWeight, playableFrom, playableGoal, playableDuration, playableElapsed;
        readonly bool[] playableBlending;
        // The controllers that play, from the bottom (PlayOrder).
        readonly int[] played;
        // With more than one controller playing: the values and Written that
        // the controllers below leave, over which the next one blends.
        readonly double[] below;
        readonly bool[] belowWritten;
        // M15, with more than one controller playing: per controller, the
        // values its layers left in the last frame and in the one before,
        // before they blended over the controllers below (its layers start
        // from them, and a state without Write Defaults keeps them); the final
        // values at the start of this frame; whether a controller's own values
        // changed in this frame; per target, whether a layer of the controller
        // playing covers it this frame, and whether one covers every target
        // other than a transform's, and every transform's too; the list of
        // transforms (Unmasked) last marked in covered this frame.
        readonly double[][] own, ownLast;
        readonly double[] last;
        bool ownMoved;
        readonly bool[] covered;
        bool coversProperties, coversTransforms;
        int[] coveredUnmasked;
        // Per target, the share of what lies under every controller (HostShare).
        readonly double[] hostShare;
        // The body parts a trackingControl last set to animation (Animated).
        // Sized for VRChat's ten parts up front, so Advance allocates nothing when it adds one.
        readonly HashSet<string> animatedParts = new HashSet<string>(16);
        // Each value a layer set in values this frame and the last, in layer
        // order: the layer, the value and the same target's entry before it
        // (-1 none). Head holds each target's latest entry (-1 none).
        int[] logLayer, logEarlier, logHead, lastLayer, lastEarlier, lastHead;
        double[] logValue, lastValue;
        int logCount;
        // M11: per parameter, the target of a clip's curves on it, or -1.
        readonly int[] parameterTargets;
        // M11: per target, whether it is a parameter.
        readonly bool[] isParameter;
        // Per target, whether it is stepped (Target.Stepped): wherever two
        // values meet, the one of more weight is taken whole.
        readonly bool[] stepped;
        // M6: per target, whether it is a muscle, and the muscle targets.
        readonly bool[] isMuscle;
        readonly int[] muscleTargets;
        // Per target, whether it is a node's translation, rotation or scale, which a mask filters (M16).
        readonly bool[] isTransform;
        // M4: triggers a transition used, reset once every layer has stepped.
        readonly bool[] spent;
        // M8: the Parameter Drivers that ran this frame, applied once every layer has stepped.
        readonly List<AvatarAnimatorData.Behaviour> drivers;
        readonly LayerRun[] layers;
        // Per motion: the targets it writes, the order of a 1D tree's children
        // by threshold (a Simple Directional tree's directions by angle) and
        // the children's weights while it is evaluated.
        readonly int[][] motionTargets, childOrder;
        // A Simple Directional tree's first child at (0, 0) (-1 none) and
        // whether it has more than one.
        readonly int[] centreChild;
        readonly bool[] centres;
        readonly double[][] childWeights;
        // Per layer, per state: the targets the state's motion writes.
        readonly int[][][] stateTargets;
        readonly Side sideA, sideB;
        readonly AvatarAnimatorData.Transition[] chain;
        int chainCount;
        // Whether the next Advance may skip the layers (see Advance), whether
        // this frame changed a layer's state or weight, and the parameters at
        // the start of this frame.
        bool settled, moved, skips = true;
        readonly double[] startParameters;
        // Per motion: whether every curve it plays has one value at all times.
        readonly bool[] still;
        // M18: the turns, each as its four targets (x, y, z, w). Per clip, the
        // turns all of whose targets it has a track of, each as the indexes of
        // those tracks, and per track whether it is one of them. Per layer and
        // state, the turns all of whose targets the state's motion writes.
        readonly int[][] turns;
        readonly int[][][] clipTurns;
        readonly bool[][] clipTurned;
        readonly int[][][] stateTurns;
        // The two sides of the turn being output, whether the layer has a value
        // of each channel, and the count of Outputs (LayerRun.TurnSeen).
        readonly double[] turnA = new double[4], turnB = new double[4], turnFrom = new double[4], turnShare = new double[4];
        readonly bool[] turnHas = new bool[4];
        int outputs;
        // Per turn, whether the controller playing blends it by its playable weight (Play).
        readonly bool[] turnBlended;

        public AvatarAnimatorEvaluator(AvatarAnimatorData data, Func<double> random)
            : this(data, random == null ? (Func<int, double>)null : _ => random())
        {
        }

        // random gives a number from 0 up to 1 for the parameter it is drawn for.
        public AvatarAnimatorEvaluator(AvatarAnimatorData data, Func<int, double> random)
        {
            this.data = data ?? throw new ArgumentNullException(nameof(data));
            this.random = random ?? throw new ArgumentNullException(nameof(random));
            if (!Supports(data, out var reason)) throw new NotSupportedException(reason);

            types = new int[data.Parameters.Count];
            parameters = new double[data.Parameters.Count];
            spent = new bool[data.Parameters.Count];
            startParameters = new double[data.Parameters.Count];
            for (var i = 0; i < types.Length; i++)
            {
                var p = data.Parameters[i];
                types[i] = p.Type == "bool" ? BoolType : p.Type == "int" ? IntType : p.Type == "float" ? FloatType : TriggerType;
                parameters[i] = Convert(types[i], p.Default);
            }

            var targetCount = data.Targets.Count;
            rest = new double[targetCount];
            parameterTargets = new int[data.Parameters.Count];
            isParameter = new bool[targetCount];
            stepped = new bool[targetCount];
            isMuscle = new bool[targetCount];
            isTransform = new bool[targetCount];
            var muscles = new List<int>();
            hostShare = new double[targetCount];
            for (var i = 0; i < targetCount; i++) hostShare[i] = 1;
            for (var i = 0; i < parameterTargets.Length; i++) parameterTargets[i] = -1;
            for (var i = 0; i < targetCount; i++)
            {
                rest[i] = data.Targets[i].Rest;
                stepped[i] = data.Targets[i].Stepped;
                isMuscle[i] = data.Targets[i].Property == "muscle";
                isTransform[i] = AvatarAnimatorData.IsTransform(data.Targets[i].Property);
                if (isMuscle[i]) muscles.Add(i);
                if (data.Targets[i].Property != "parameter") continue;
                // M11: the controller's default, also when Expression Parameters declares another.
                var parameter = data.Targets[i].Parameter;
                parameterTargets[parameter] = i;
                isParameter[i] = true;
                parameters[parameter] = Convert(types[parameter], rest[i]);
            }
            muscleTargets = muscles.ToArray();
            var turnOf = Turns(data, out turns);
            turnBlended = new bool[turns.Length];
            clipTurns = new int[data.Clips.Count][][];
            clipTurned = new bool[data.Clips.Count][];
            for (var c = 0; c < clipTurns.Length; c++) clipTurns[c] = Grouped(turnOf, data.Clips[c].Tracks.Count, i => data.Clips[c].Tracks[i].Target, out clipTurned[c]);
            values = (double[])rest.Clone();
            previous = (double[])rest.Clone();
            lastPrevious = (double[])rest.Clone();
            written = new bool[targetCount];
            sideA = NewSide(targetCount);
            sideB = NewSide(targetCount);

            motionTargets = new int[data.Motions.Count][];
            childOrder = new int[data.Motions.Count][];
            centreChild = new int[data.Motions.Count];
            centres = new bool[data.Motions.Count];
            childWeights = new double[data.Motions.Count][];
            still = new bool[data.Motions.Count];
            for (var m = 0; m < data.Motions.Count; m++) Still(m);
            for (var m = 0; m < data.Motions.Count; m++)
            {
                MotionTargets(m);
                var children = data.Motions[m].Children;
                childWeights[m] = new double[children.Count];
                var order = new int[children.Count];
                for (var c = 0; c < order.Length; c++) order[c] = c;
                // Stable: children with the same threshold keep their order.
                Array.Sort(order, (x, y) => children[x].Threshold != children[y].Threshold ? children[x].Threshold.CompareTo(children[y].Threshold) : x.CompareTo(y));
                childOrder[m] = order;
                if (data.Motions[m].BlendType == "2dSimpleDirectional") Directions(data.Motions[m], out childOrder[m], out centreChild[m], out centres[m]);
            }

            // The controllers that play, and their layers in one list: the FX's
            // first, so a layer of the FX keeps its index in the controller.
            var controllerCount = data.Controllers.Count;
            controllerStart = new int[controllerCount];
            controllerEnd = new int[controllerCount];
            skipReasons = new string[controllerCount];
            playableWeight = new double[controllerCount];
            playableFrom = new double[controllerCount];
            playableGoal = new double[controllerCount];
            playableDuration = new double[controllerCount];
            playableElapsed = new double[controllerCount];
            playableBlending = new bool[controllerCount];
            controllerAnimated = new bool[controllerCount][];
            var source = new List<AvatarAnimatorData.Layer>();
            var owners = new List<int>();
            // Whether the layer is one of the FX's that is skipped.
            var dropped = new List<bool>();
            var unknown = UnknownTrees(data);
            fxLayerSkipReasons = FxLayerReasons(data, unknown);
            for (var c = 0; c < controllerCount; c++)
            {
                // The FX is not skipped whole: Supports refuses it, or its layers are skipped one by one.
                skipReasons[c] = c > 0 ? ControllerReason(data, c, unknown) : null;
                playableWeight[c] = PlayableRest(data.Controllers[c].Playable);
                controllerStart[c] = source.Count;
                if (skipReasons[c] == null)
                    for (var l = 0; l < data.Controllers[c].Layers.Count; l++)
                    {
                        source.Add(data.Controllers[c].Layers[l]);
                        owners.Add(c);
                        dropped.Add(c == 0 && fxLayerSkipReasons[l] != null);
                    }
                controllerEnd[c] = source.Count;
                controllerAnimated[c] = new bool[targetCount];
            }
            var playing = new List<int>();
            foreach (var playable in PlayOrder)
                for (var c = 0; c < controllerCount; c++)
                    if (data.Controllers[c].Playable == playable && skipReasons[c] == null) playing.Add(c);
            played = playing.ToArray();
            if (played.Length > 1)
            {
                below = new double[targetCount];
                belowWritten = new bool[targetCount];
                covered = new bool[targetCount];
                last = (double[])rest.Clone();
                own = new double[controllerCount][];
                ownLast = new double[controllerCount][];
                foreach (var c in played)
                {
                    own[c] = (double[])rest.Clone();
                    ownLast[c] = (double[])rest.Clone();
                }
            }
            isAnimated = controllerCount > 0 ? controllerAnimated[0] : new bool[targetCount];

            // M16: whether the layer's mask keeps it off the target. A mask moves
            // only the muscles of its body parts and, when it names transforms
            // (Nodes), only the translation, rotation and scale of its nodes;
            // VRChat applies no muscle of an FX whose base layer has no mask, and
            // masks the whole controller with its base layer's mask.
            bool KeptOff(AvatarAnimatorData.Mask mask, int node) => mask?.Nodes != null && mask.Nodes.BinarySearch(node) < 0;
            bool Masked(int c, AvatarAnimatorData.Layer layer, int t)
            {
                var target = data.Targets[t];
                var controller = data.Controllers[c];
                if (target.Property != "muscle")
                    return AvatarAnimatorData.IsTransform(target.Property) && (KeptOff(layer.Mask, target.Node) || KeptOff(controller.Layers[0].Mask, target.Node));
                if (controller.Playable == "fx" && controller.Layers[0].Mask == null) return true;
                var part = MuscleBodyPart(target.Muscle);
                if (controller.Layers[0].Mask != null && !controller.Layers[0].Mask.Humanoid.Contains(part)) return true;
                return layer.Mask != null && !layer.Mask.Humanoid.Contains(part);
            }

            layers = new LayerRun[source.Count];
            stateTargets = new int[source.Count][][];
            stateTurns = new int[source.Count][][];
            var machines = 1;
            var controllerTargets = new HashSet<int>[controllerCount];
            for (var c = 0; c < controllerCount; c++) controllerTargets[c] = new HashSet<int>();
            for (var l = 0; l < source.Count; l++)
            {
                stateTargets[l] = new int[source[l].States.Count][];
                stateTurns[l] = new int[source[l].States.Count][];
                for (var s = 0; s < source[l].States.Count; s++)
                {
                    var motion = source[l].States[s].Motion;
                    // A skipped layer writes nothing, so the controller animates only what the others do.
                    var own = stateTargets[l][s] = motion < 0 || dropped[l] ? Array.Empty<int>() : motionTargets[motion];
                    var whole = Grouped(turnOf, own.Length, i => own[i], out _);
                    stateTurns[l][s] = Array.ConvertAll(whole, group => turnOf[own[group[0]]]);
                    foreach (var t in stateTargets[l][s])
                        if (!Masked(owners[l], source[l], t)) controllerTargets[owners[l]].Add(t);
                }
            }
            // A layer that passes its targets through poses nothing (M6), so
            // no muscle counts as written by it.
            for (var c = 0; c < controllerCount; c++)
                foreach (var t in controllerTargets[c]) controllerAnimated[c][t] = !isMuscle[t];
            controllerPose = new bool[controllerCount][];
            for (var c = 0; c < controllerCount; c++)
            {
                var controller = data.Controllers[c];
                if (controller.Layers.Count == 0) continue;
                controllerPose[c] = new bool[targetCount];
                for (var t = 0; t < targetCount; t++)
                    controllerPose[c][t] = data.Targets[t].Property == "muscle" && !Masked(c, controller.Layers[0], t);
            }
            // M11 holds for a parameter a playing controller animates. One only a
            // skipped controller or layer animates stays a parameter the host and the
            // drivers set, with its declared default, as without that controller or layer.
            var unplayed = new List<AvatarAnimatorData.Layer>();
            for (var c = 0; c < controllerCount; c++)
                if (skipReasons[c] != null) unplayed.AddRange(data.Controllers[c].Layers);
            for (var l = 0; l < fxLayerSkipReasons.Length; l++)
                if (fxLayerSkipReasons[l] != null) unplayed.Add(data.Controllers[0].Layers[l]);
            foreach (var m in Reached(data, unplayed))
                foreach (var t in motionTargets[m])
                {
                    var plays = false;
                    foreach (var targets in controllerTargets) plays |= targets.Contains(t);
                    if (!isParameter[t] || plays) continue;
                    var parameter = data.Targets[t].Parameter;
                    isParameter[t] = false;
                    parameterTargets[parameter] = -1;
                    parameters[parameter] = Convert(types[parameter], data.Parameters[parameter].Default);
                }
            var entries = 0;
            var baseUnmasked = new int[controllerCount][];
            for (var l = 0; l < source.Count; l++)
            {
                var layer = source[l];
                var c = owners[l];
                machines = Math.Max(machines, layer.Machines.Count);
                // M6: a layer with a Write Defaults off state keeps its own value of
                // every target the controller animates, its motions or not.
                var animated = new HashSet<int>();
                var keepsAll = false;
                for (var s = 0; s < layer.States.Count; s++)
                {
                    animated.UnionWith(stateTargets[l][s]);
                    keepsAll |= !layer.States[s].WriteDefaults && !dropped[l];
                }
                if (keepsAll) animated.UnionWith(controllerTargets[c]);
                animated.RemoveWhere(t => Masked(c, layer, t));
                var list = new List<int>(animated);
                list.Sort();
                entries += list.Count;
                var keys = new int[layer.States.Count][];
                var found = new List<int>();
                for (var s = 0; s < keys.Length; s++)
                {
                    // A target the mask keeps the layer off is not among Animated.
                    found.Clear();
                    foreach (var t in stateTargets[l][s])
                    {
                        var k = list.BinarySearch(t);
                        if (k >= 0) found.Add(k);
                    }
                    keys[s] = found.ToArray();
                }
                var first = l == controllerStart[c];
                // A synced layer is interrupted with its source.
                var copies = !first && !dropped[l] && Interruptible(layer.SyncedLayer >= 0 ? data.Controllers[c].Layers[layer.SyncedLayer] : layer);
                // M16: the transforms a mask that names some, the layer's or the base
                // layer's, lets the layer move. The layers only the base layer's
                // filters share one list.
                int[] unmasked = null;
                var shares = first || layer.Mask?.Nodes == null;
                if (below != null && (layer.Mask?.Nodes != null || data.Controllers[c].Layers[0].Mask?.Nodes != null))
                {
                    unmasked = shares ? baseUnmasked[c] : null;
                    if (unmasked == null)
                    {
                        var moves = new List<int>();
                        for (var t = 0; t < targetCount; t++)
                            if (AvatarAnimatorData.IsTransform(data.Targets[t].Property) && !Masked(c, layer, t)) moves.Add(t);
                        unmasked = moves.ToArray();
                        if (shares) baseUnmasked[c] = unmasked;
                    }
                }
                var layerTurns = Grouped(turnOf, list.Count, i => list[i], out _);
                var layerTurnOf = new int[list.Count];
                for (var k = 0; k < layerTurnOf.Length; k++) layerTurnOf[k] = -1;
                for (var g = 0; g < layerTurns.Length; g++)
                    foreach (var k in layerTurns[g]) layerTurnOf[k] = g;
                layers[l] = new LayerRun
                {
                    Turns = layerTurns, TurnOf = layerTurnOf, TurnSeen = new int[layerTurns.Length],
                    Layer = layer, Index = l, Source = layer.SyncedLayer >= 0 && !dropped[l] ? controllerStart[c] + layer.SyncedLayer : -1,
                    Controller = c, First = first, Skipped = dropped[l], AnimatesAll = list.Count == controllerTargets[c].Count, Animated = list.ToArray(),
                    Out = new double[list.Count], Snapshot = new double[list.Count], Held = new double[list.Count], Own = new double[list.Count],
                    OutWritten = new bool[list.Count], SnapshotWritten = new bool[list.Count],
                    OutCovered = below != null ? new bool[list.Count] : null, SnapshotCovered = below != null ? new bool[list.Count] : null, Unmasked = unmasked,
                    Share = copies ? new double[list.Count] : null, SnapshotShare = copies ? new double[list.Count] : null,
                    Mix = copies ? new double[list.Count] : null, SnapshotMix = copies ? new double[list.Count] : null,
                    Weight = first ? 1 : layer.Weight, StateKeys = keys,
                    StateMuscles = Array.ConvertAll(stateTargets[l], targets => Array.Exists(targets, t => isMuscle[t]))
                };
                // Sized for every transition of the layer, so Settles never grows them.
                var transitions = layer.Machines.Count > 0 ? layer.Machines[0].AnyStateTransitions.Count : 0;
                foreach (var state in layer.States) transitions += state.Transitions.Count;
                layers[l].WatchTime = new List<AvatarAnimatorData.Transition>(transitions);
                layers[l].WatchNext = new List<AvatarAnimatorData.Transition>(transitions);
            }
            // A layer sets each target it keeps at most once a frame.
            logLayer = new int[entries]; logEarlier = new int[entries]; logValue = new double[entries];
            lastLayer = new int[entries]; lastEarlier = new int[entries]; lastValue = new double[entries];
            logHead = new int[targetCount]; lastHead = new int[targetCount];
            for (var t = 0; t < targetCount; t++) logHead[t] = lastHead[t] = -1;
            // A resolution passes each machine at most twice (in through Entry, out through Exit).
            chain = new AvatarAnimatorData.Transition[2 * machines + 2];
            // A layer enters at most two states in a frame (its default state and
            // a transition of 0 seconds on the first one), each running a driver
            // at most once, so a frame does not grow the list.
            var driverCount = 0;
            foreach (var layer in source)
            {
                foreach (var machine in layer.Machines)
                    foreach (var behaviour in machine.Behaviours)
                        if (behaviour.Type == "parameterDriver") driverCount++;
                foreach (var state in layer.States)
                    foreach (var behaviour in state.Behaviours)
                        if (behaviour.Type == "parameterDriver") driverCount++;
            }
            drivers = new List<AvatarAnimatorData.Behaviour>(2 * driverCount);
        }

        static Side NewSide(int count) => new Side
        {
            Accumulated = new double[count], AccumulatedWeight = new double[count], Value = new double[count], Best = new double[count], Stamp = new int[count]
        };

        // M18: per target its turn (-1 none), and the turns: the x, y, z and w
        // quaternion rotation targets of a node that has all four, once each.
        static int[] Turns(AvatarAnimatorData data, out int[][] turns)
        {
            var byNode = new Dictionary<int, int[]>();
            var twice = new HashSet<int>();
            for (var t = 0; t < data.Targets.Count; t++)
            {
                var target = data.Targets[t];
                if (target.Property != "rotation" || target.Euler) continue;
                var channel = Array.IndexOf(AvatarAnimatorData.QuaternionChannels, target.Channel);
                if (channel < 0) continue;
                if (!byNode.TryGetValue(target.Node, out var group)) byNode[target.Node] = group = new[] { -1, -1, -1, -1 };
                if (group[channel] >= 0) twice.Add(target.Node);
                group[channel] = t;
            }
            var turnOf = new int[data.Targets.Count];
            for (var t = 0; t < turnOf.Length; t++) turnOf[t] = -1;
            var list = new List<int[]>();
            foreach (var pair in byNode)
            {
                if (twice.Contains(pair.Key) || Array.IndexOf(pair.Value, -1) >= 0) continue;
                foreach (var t in pair.Value) turnOf[t] = list.Count;
                list.Add(pair.Value);
            }
            turns = list.ToArray();
            return turnOf;
        }

        // Of count entries, each of one target, the turns all four of whose
        // targets have an entry: each as those entries' indexes (x, y, z, w).
        // inTurn is whether an entry is in one of them. A target with two
        // entries leaves its turn out.
        int[][] Grouped(int[] turnOf, int count, Func<int, int> target, out bool[] inTurn)
        {
            inTurn = new bool[count];
            Dictionary<int, int[]> found = null;
            for (var i = 0; i < count; i++)
            {
                var t = target(i);
                var turn = turnOf[t];
                if (turn < 0) continue;
                if (found == null) found = new Dictionary<int, int[]>();
                if (!found.TryGetValue(turn, out var group)) found[turn] = group = new[] { -1, -1, -1, -1 };
                var channel = Array.IndexOf(turns[turn], t);
                // -2: twice.
                group[channel] = group[channel] == -1 ? i : -2;
            }
            if (found == null) return Array.Empty<int[]>();
            var list = new List<int[]>();
            foreach (var group in found.Values)
            {
                if (Array.Exists(group, i => i < 0)) continue;
                foreach (var i in group) inTurn[i] = true;
                list.Add(group);
            }
            return list.ToArray();
        }

        // Scales a turn to length 1. One of that length already (to rounding,
        // so that scaling a scaled turn again changes nothing) or of none stays.
        static void Unit(double[] q)
        {
            var square = q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3];
            if (!(square > 0) || Math.Abs(square - 1) <= 1e-12) return;
            var scale = 1 / Math.Sqrt(square);
            for (var c = 0; c < 4; c++) q[c] *= scale;
        }

        int[] MotionTargets(int motion)
        {
            if (motionTargets[motion] != null) return motionTargets[motion];
            var m = data.Motions[motion];
            var set = new HashSet<int>();
            if (m.Type == "clip")
                foreach (var track in data.Clips[m.Clip].Tracks) set.Add(track.Target);
            else
                foreach (var child in m.Children)
                    if (child.Motion >= 0) set.UnionWith(MotionTargets(child.Motion));
            var list = new List<int>(set);
            list.Sort();
            return motionTargets[motion] = list.ToArray();
        }

        // A clip whose curves each hold one value (keys of one value, flat
        // between them), or a tree of such clips.
        void Still(int motion)
        {
            var m = data.Motions[motion];
            var flat = true;
            if (m.Type == "clip")
                foreach (var track in data.Clips[m.Clip].Tracks) flat &= Flat(track.Curves[0]);
            else
                foreach (var child in m.Children)
                    if (child.Motion >= 0)
                    {
                        // Children come in any order, so a child may not be judged yet.
                        Still(child.Motion);
                        flat &= still[child.Motion];
                    }
            still[motion] = flat;
        }

        static bool Flat(Expressions.ExpressionAnimationData.Curve curve)
        {
            var keys = curve.Keys;
            for (var i = 1; i < keys.Count; i++)
            {
                if (keys[i].Value != keys[0].Value) return false;
                var a = keys[i - 1].OutTangent;
                var b = keys[i].InTangent;
                if (a.HasValue && b.HasValue && (a.Value != 0 || b.Value != 0)) return false;
            }
            return true;
        }

        public AvatarAnimatorData Data => data;
        // Told each random operation's parameter and the value it drew (as the
        // parameter takes it); returns the value to write. A host that keeps the
        // results of a performance plays the same ones back, however many times
        // or at whatever frame rate the states draw. Null writes the drawn value.
        public Func<int, double, double> RandomResult { get; set; }
        // False when the last Advance skipped the layers because the evaluator
        // was settled (see Advance): Values and Written are those of the
        // Advance before, so the host need not write them again. True after
        // any other Advance.
        public bool Changed { get; private set; } = true;
        // Whether Advance skips the layers while the evaluator is settled. On
        // by default; off evaluates every frame, which gives the same values.
        public bool SkipsSettledFrames
        {
            get => skips;
            set { skips = value; settled = false; }
        }
        // Each target's value, by the index of Data.Targets.
        public IReadOnlyList<double> Values => values;
        // Whether a layer wrote the target in the last Advance. With more than
        // one controller playing, for a target other than a muscle or a
        // parameter: whether a controller covered it (M15); one none covered
        // is at its Rest in Values.
        public IReadOnlyList<bool> Written => written;
        // Per target, how much of what lies under every controller (VRChat's
        // Base, which is the host's own pose) is left in Values after the last
        // Advance: the product of (1 - playable weight) over the controllers
        // that wrote it (covered it, for a target other than a muscle or a
        // parameter with more than one playing: M15), and 1 when none did. Values blend from the rest
        // there, so a host whose value is h shows Values + (h - rest) * share.
        public IReadOnlyList<double> HostShare => hostShare;
        // VRChat's VRC Animator Tracking Control: whether the last trackingControl
        // a state or state machine entered set this body part (a trackingControl
        // key: head, leftFingers, mouth, ...) to animation. False for tracking,
        // for a part none set (VRChat's default) and for noChange, which keeps
        // what was set before. The host stops its own tracking of an animated part.
        public bool Animated(string part) => part != null && animatedParts.Contains(part);

        // The first parameter of that name, or -1.
        public int ParameterIndex(string name)
        {
            for (var i = 0; i < data.Parameters.Count; i++)
                if (data.Parameters[i].Name == name) return i;
            return -1;
        }

        public double Get(int parameter) => parameters[parameter];

        // As Unity stores it: a bool or trigger is 0 or 1, an int is truncated
        // and a float is single precision. A trigger set to 1 stays set until a
        // transition uses it. M11: a parameter a clip animates does not change.
        public void Set(int parameter, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (parameterTargets[parameter] >= 0) return;
            var converted = Convert(types[parameter], value);
            if (converted != parameters[parameter]) settled = false;
            parameters[parameter] = converted;
        }

        static double Convert(int type, double value)
        {
            switch (type)
            {
                case BoolType:
                case TriggerType: return value != 0 ? 1 : 0;
                case IntType: return Math.Truncate(Math.Max(int.MinValue, Math.Min(int.MaxValue, value)));
                // A double beyond the float range would become Infinity and then NaN in the blends.
                default: return (float)Math.Max(-float.MaxValue, Math.Min(float.MaxValue, value));
            }
        }

        // For tests and diagnostics: the layer's state, the destination of its
        // running transition (-1 when none), its progress and normalized times.
        public int LayerCount => layers.Length;
        public int State(int layer) => layers[layer].State;
        public int NextState(int layer) => layers[layer].Transitioning ? layers[layer].Next : -1;
        public double TransitionProgress(int layer) => layers[layer].Transitioning ? layers[layer].Progress : 0;
        public double NormalizedTime(int layer) => layers[layer].Time;
        public double NextNormalizedTime(int layer) => layers[layer].Transitioning ? layers[layer].NextTime : 0;
        public double LayerWeight(int layer) => layers[layer].Weight;
        // The FX's playable weight (Playable Layer Control); 1 without an FX.
        public double FxWeight => playableWeight.Length > 0 ? playableWeight[0] : 1;
        // Whether a state or state machine entered since the start ran a
        // Playable Layer Control on the FX, whatever weight it sets.
        public bool FxControlled { get; private set; }
        // Per controller of Data.Controllers: its playable weight, why the
        // evaluator skips it (null when it plays), and the index above
        // (State, LayerWeight...) of one of its layers, or -1 when it is
        // skipped (or is a skipped layer of the FX). The FX's layers keep their own indexes.
        public double PlayableWeight(int controller) => playableWeight[controller];
        public string SkipReason(int controller) => skipReasons[controller];
        public int LayerIndex(int controller, int layer)
        {
            if (layer < 0 || layer >= data.Controllers[controller].Layers.Count) throw new ArgumentOutOfRangeException(nameof(layer));
            return skipReasons[controller] != null || layers[controllerStart[controller] + layer].Skipped ? -1 : controllerStart[controller] + layer;
        }
        // Per layer of the FX (Data.Controllers[0].Layers): why the evaluator
        // skips it, or null when it plays it. A skipped layer writes nothing,
        // runs no behaviour and moves no parameter, and the FX's other layers
        // play as when it writes nothing; it keeps its index, at no state. Empty
        // without an FX.
        public IReadOnlyList<string> FxLayerSkipReasons => fxLayerSkipReasons;

        // As Unity's Animator.SetLayerWeight: from the next Advance, ending a
        // Layer Control blend. A controller's base layer stays at 1. The comparison with
        // Unity drives weights through this.
        public void SetLayerWeight(int layer, double weight)
        {
            if (double.IsNaN(weight) || double.IsInfinity(weight)) throw new ArgumentOutOfRangeException(nameof(weight));
            if (layers[layer].First) return;
            settled = false;
            layers[layer].WeightBlending = false;
            layers[layer].Weight = weight;
        }

        // One frame of deltaTime seconds (0 or more). The first call enters
        // every layer's default state, then advances.
        //
        // Settled (#3664): when a frame changed no layer's state or weight, no
        // value and no parameter, no layer is in a weight blend or in a
        // transition whose two sides give different values, every state's
        // motion gives the same values at every time to come, and no
        // transition can start while the parameters stay but at a watched exit
        // time, the next frame would repeat it. Until Set or SetLayerWeight
        // changes something, or a transition ends or a watched exit time comes,
        // Advance then only moves the layers' normalized times and the
        // transitions' progress and leaves Values, Written and the parameters
        // as they are (Changed false).
        public void Advance(double deltaTime)
        {
            if (!(deltaTime >= 0) || double.IsInfinity(deltaTime)) throw new ArgumentOutOfRangeException(nameof(deltaTime));
            if (settled && AdvanceSettled(deltaTime)) return;
            settled = false;
            Changed = true;
            moved = false;
            Array.Copy(parameters, startParameters, parameters.Length);
            if (below == null)
            {
                var swap = lastPrevious; lastPrevious = previous; previous = swap;
                Array.Copy(values, previous, values.Length);
                // A pose is made anew each frame: a muscle nothing writes is the rest, not its last value.
                foreach (var t in muscleTargets) values[t] = rest[t];
            }
            else
            {
                // M15: what no controller covers is the rest; each controller's
                // layers start from its own last values (Play).
                Array.Copy(values, last, values.Length);
                Array.Copy(rest, values, values.Length);
                ownMoved = false;
            }
            Array.Clear(written, 0, written.Length);
            var swapLog = lastLayer; lastLayer = logLayer; logLayer = swapLog;
            swapLog = lastEarlier; lastEarlier = logEarlier; logEarlier = swapLog;
            swapLog = lastHead; lastHead = logHead; logHead = swapLog;
            var swapValue = lastValue; lastValue = logValue; logValue = swapValue;
            for (var t = 0; t < logHead.Length; t++) logHead[t] = -1;
            logCount = 0;
            // M10: a weight blend started by a behaviour moves from the next frame on.
            foreach (var layer in layers) BlendWeight(layer, deltaTime);
            for (var c = 0; c < playableBlending.Length; c++)
            {
                if (!playableBlending[c]) continue;
                moved = true;
                playableElapsed[c] += deltaTime;
                var t = playableDuration[c] > 0 ? Math.Min(1, playableElapsed[c] / playableDuration[c]) : 1;
                playableWeight[c] = playableFrom[c] + (playableGoal[c] - playableFrom[c]) * t;
                if (t >= 1) playableBlending[c] = false;
            }
            for (var t = 0; t < hostShare.Length; t++) hostShare[t] = 1;
            foreach (var c in played) Play(c, deltaTime);
            for (var p = 0; p < spent.Length; p++)
                if (spent[p])
                {
                    spent[p] = false;
                    parameters[p] = 0;
                }
            // M11: the next frame's transitions and trees read what the layers wrote.
            for (var p = 0; p < parameterTargets.Length; p++)
            {
                var t = parameterTargets[p];
                if (t < 0) continue;
                values[t] = types[p] == FloatType && written[t] ? Convert(FloatType, values[t]) : rest[t];
                parameters[p] = values[t];
            }
            // A controller's layers start a parameter and a muscle from the value
            // every controller left, as before (the controllers share them).
            if (below != null)
                foreach (var c in played)
                {
                    var kept = own[c];
                    foreach (var t in parameterTargets)
                        if (t >= 0) kept[t] = values[t];
                    foreach (var t in muscleTargets) kept[t] = values[t];
                }
            // M8: after every layer, so the transitions see the drivers' values from the next frame on.
            foreach (var driver in drivers)
                foreach (var operation in driver.Operations) Drive(operation);
            drivers.Clear();
            settled = skips && Settles();
        }

        // A settled frame: only the normalized times and the transitions'
        // progress move, as Step and Sync move them. False, moving nothing,
        // when in this frame a transition would end or a watched exit time
        // would be crossed: then the frame is evaluated. The check takes the
        // times and progress Step would reach, by the same arithmetic, so it
        // finds the frame in which the evaluator that skips nothing gets there.
        bool AdvanceSettled(double dt)
        {
            foreach (var layer in layers)
            {
                // A layer that enters its state again each frame stays at the transition's offset.
                if (layer.Source >= 0 || layer.State < 0 || layer.Repeated != null) continue;
                var states = layer.Layer.States;
                layer.PendingTime = AdvanceTime(states[layer.State], layer.Time, dt, layer.SettledLength);
                if (Crosses(layer.WatchTime, layer.Time, layer.PendingTime)) return false;
                if (!layer.Transitioning) continue;
                layer.PendingNext = AdvanceTime(states[layer.Next], layer.NextTime, dt, layer.SettledNextLength);
                layer.PendingProgress = AdvanceProgress(layer, dt);
                if (layer.PendingProgress >= 1 || Crosses(layer.WatchNext, layer.NextTime, layer.PendingNext)) return false;
            }
            Changed = false;
            foreach (var layer in layers)
            {
                if (layer.Source >= 0)
                {
                    var source = layers[layer.Source];
                    layer.Time = source.Time;
                    layer.NextTime = source.NextTime;
                    layer.Progress = source.Progress;
                    continue;
                }
                if (layer.State < 0 || layer.Repeated != null) continue;
                layer.Time = layer.PendingTime;
                if (!layer.Transitioning) continue;
                layer.NextTime = layer.PendingNext;
                layer.Progress = layer.PendingProgress;
            }
            return true;
        }

        // Whether TryFire would find one of the transitions' exit times
        // crossed from n0 to n1 (their conditions hold while settled).
        static bool Crosses(List<AvatarAnimatorData.Transition> watched, double n0, double n1)
        {
            foreach (var transition in watched)
                if (Crossing(transition.ExitTime, n0, n1) <= n1) return true;
            return false;
        }

        // Whether the next frame would repeat this one (see Advance).
        bool Settles()
        {
            if (moved || Array.IndexOf(playableBlending, true) >= 0) return false;
            for (var p = 0; p < parameters.Length; p++)
                if (parameters[p] != startParameters[p]) return false;
            if (ownMoved) return false;
            var before = below == null ? previous : last;
            for (var t = 0; t < values.Length; t++)
                if (values[t] != before[t]) return false;
            // A transition whose two sides give every target one value moves
            // only its progress, until it ends; not one interrupted (M5), and
            // not in its first frame, where it may have had no progress yet.
            foreach (var layer in layers)
                if (layer.WeightBlending || (layer.Transitioning && (layer.Frozen || !(layer.Progress > 0) || layer.Mixed))) return false;
            foreach (var layer in layers)
            {
                if (layer.State < 0) continue;
                // A synced layer plays its own motions on its source's time.
                var clock = layer.Source >= 0 ? layers[layer.Source] : layer;
                if (clock.State < 0) return false;
                var timing = clock.Layer.States[clock.State];
                var rate = Rate(timing);
                if (timing.TimeParameter.HasValue && clock.Time != parameters[timing.TimeParameter.Value]) return false;
                var state = layer.Layer.States[layer.State];
                // A layer entering its state again each frame plays it at the same time each frame.
                var repeated = clock.Repeated != null;
                if (repeated && (layer.Source >= 0 || Random(layer.Layer, layer.State))) return false;
                if (!repeated && !Holds(state, layer.Time, clock.Time, rate)) return false;
                double nextRate = 0;
                if (layer.Transitioning)
                {
                    if (!clock.Transitioning) return false;
                    var nextTiming = clock.Layer.States[clock.Next];
                    nextRate = Rate(nextTiming);
                    if (nextTiming.TimeParameter.HasValue && clock.NextTime != parameters[nextTiming.TimeParameter.Value]) return false;
                    if (!Holds(layer.Layer.States[layer.Next], layer.NextTime, clock.NextTime, nextRate)) return false;
                }
                if (layer.Source >= 0) continue;
                var any = layer.Layer.Machines[0].AnyStateTransitions;
                layer.WatchTime.Clear();
                layer.WatchNext.Clear();
                if (repeated)
                {
                    if (!Dormant(layer, any, rate) || !Dormant(layer, state.Transitions, rate)) return false;
                }
                else if (!layer.Transitioning)
                {
                    Watch(layer.WatchTime, any, layer.Time, rate);
                    Watch(layer.WatchTime, state.Transitions, layer.Time, rate);
                }
                else
                {
                    // The transitions Step tries mid-transition (M5); more is only an extra evaluated frame.
                    var source = layer.Active.InterruptionSource;
                    if (source != "none")
                    {
                        Watch(layer.WatchTime, any, layer.Time, rate);
                        if (source != "destination") Watch(layer.WatchTime, state.Transitions, layer.Time, rate);
                        if (source != "source") Watch(layer.WatchNext, layer.Layer.States[layer.Next].Transitions, layer.NextTime, nextRate);
                    }
                    layer.SettledNextLength = StateLength(layer.Layer.States[layer.Next]);
                }
                layer.SettledLength = StateLength(state);
            }
            return true;
        }

        double Rate(AvatarAnimatorData.State timing) => timing.TimeParameter.HasValue ? 0 : timing.Speed * ParameterOr(timing.SpeedParameter, 1);

        // Whether the state's motion gives the same values at every time to
        // come: from time, which moves to the clock's time first (a synced
        // layer before its source takes the source's time a frame late), then
        // at the rate. A clock that moves reaches the clock's time on the way.
        bool Holds(AvatarAnimatorData.State state, double time, double clockTime, double rate) =>
            state.Motion < 0 || still[state.Motion]
            || (rate == 0 ? time == clockTime : Clamped(state.Motion, time + ParameterOr(state.CycleOffsetParameter, state.CycleOffset), rate > 0));

        // The transitions with an exit time Dormant would not let rest: their
        // conditions hold and their time moves toward an exit time not passed.
        void Watch(List<AvatarAnimatorData.Transition> watched, List<AvatarAnimatorData.Transition> transitions, double time, double rate)
        {
            foreach (var transition in transitions)
            {
                if (!transition.HasExitTime || rate <= 0 || !Pass(transition.Conditions)) continue;
                if (transition.ExitTime >= 1 && time >= transition.ExitTime) continue;
                watched.Add(transition);
            }
        }

        // Whether entering the state runs a Parameter Driver that draws a
        // random number: skipping the frame would not draw it.
        static bool Random(AvatarAnimatorData.Layer layer, int state)
        {
            bool Draws(List<AvatarAnimatorData.Behaviour> behaviours)
            {
                foreach (var behaviour in behaviours)
                    foreach (var operation in behaviour.Operations)
                        if (operation.Type == "random") return true;
                return false;
            }
            var s = layer.States[state];
            if (Draws(s.Behaviours)) return true;
            for (var machine = s.Machine; machine >= 0; machine = machine > 0 ? layer.Machines[machine].Parent : -1)
                if (Draws(layer.Machines[machine].Behaviours)) return true;
            return false;
        }

        // A motion whose clips do not loop and whose time has run past their
        // end (forward) or before their start, so it stays at their last or
        // first keys, or whose curves hold one value.
        bool Clamped(int motion, double normalized, bool forward)
        {
            if (still[motion]) return true;
            var m = data.Motions[motion];
            if (m.Type == "clip")
            {
                var clip = data.Clips[m.Clip];
                if (clip.Duration <= 0) return true;
                return !clip.Loop && (forward ? normalized >= 1 : normalized <= 0);
            }
            foreach (var child in m.Children)
                if (child.Motion >= 0 && !Clamped(child.Motion, normalized + child.CycleOffset, forward)) return false;
            return true;
        }

        // Whether none of the transitions can start while the parameters
        // stay. This frame looked at all of them and took none, so one without
        // an exit time stays as it is; one with an exit time waits for a
        // crossing only while its conditions hold and its time moves forward
        // toward an exit time not yet passed (M2).
        bool Dormant(LayerRun layer, List<AvatarAnimatorData.Transition> transitions, double rate)
        {
            foreach (var transition in transitions)
            {
                if (ReferenceEquals(transition, layer.Repeated)) continue;
                if (!transition.HasExitTime || rate <= 0 || !Pass(transition.Conditions)) continue;
                if (transition.ExitTime >= 1 && layer.Time >= transition.ExitTime) continue;
                return false;
            }
            return true;
        }

        void Step(LayerRun layer, double dt)
        {
            var states = layer.Layer.States;
            layer.Repeated = null;
            if (!layer.Started)
            {
                moved = true;
                layer.Started = true;
                var initial = layer.Layer.Machines[0].DefaultState;
                if (initial >= 0)
                {
                    layer.State = initial;
                    layer.Time = 0;
                    Enter(layer, initial);
                }
            }
            if (layer.State < 0) return;

            var n0 = layer.Time;
            var length = StateLength(states[layer.State]);
            // M5: after an interruption the source is a still copy, so its time
            // stops too and its exit times are not crossed again.
            if (!layer.Frozen) layer.Time = AdvanceTime(states[layer.State], n0, dt, length);
            double next0 = 0;
            if (layer.Transitioning)
            {
                next0 = layer.NextTime;
                layer.NextTime = AdvanceTime(states[layer.Next], next0, dt, StateLength(states[layer.Next]));
                layer.Progress = AdvanceProgress(layer, dt);
                if (layer.Progress >= 1)
                {
                    // M3: a layer whose transition ended this frame starts none until the next.
                    moved = true;
                    if (layer.First)
                    {
                        layer.Left = layer.State;
                        layer.LeftTime = layer.Time;
                        layer.LeftFrozen = layer.Frozen;
                    }
                    Complete(layer);
                    return;
                }
            }
            var any = layer.Layer.Machines[0].AnyStateTransitions;
            if (!layer.Transitioning)
            {
                if (!TryFire(layer, any, true, -1, n0, layer.Time, dt, length))
                    TryFire(layer, states[layer.State].Transitions, false, -1, n0, layer.Time, dt, length);
                return;
            }
            // M5: Any State's transitions interrupt first, unless nothing may.
            var source = layer.Active.InterruptionSource;
            if (source == "none") return;
            var ordered = layer.Active.OrderedInterruption;
            if (TryFire(layer, any, true, ordered && layer.ActiveFromAny ? IndexOf(any, layer.Active) : -1, n0, layer.Time, dt, length))
                return;
            var nextLength = StateLength(states[layer.Next]);
            switch (source)
            {
                case "source":
                    TrySource(layer, ordered, n0, dt, length);
                    break;
                case "destination":
                    TryFire(layer, states[layer.Next].Transitions, false, -1, next0, layer.NextTime, dt, nextLength);
                    break;
                case "sourceThenDestination":
                    if (!TrySource(layer, ordered, n0, dt, length))
                        TryFire(layer, states[layer.Next].Transitions, false, -1, next0, layer.NextTime, dt, nextLength);
                    break;
                case "destinationThenSource":
                    if (!TryFire(layer, states[layer.Next].Transitions, false, -1, next0, layer.NextTime, dt, nextLength))
                        TrySource(layer, ordered, n0, dt, length);
                    break;
            }
        }

        // The source state's own transitions; a transition from Any State
        // has had its source checked already.
        bool TrySource(LayerRun layer, bool ordered, double n0, double dt, double length)
        {
            if (layer.ActiveFromAny) return false;
            var own = layer.Layer.States[layer.State].Transitions;
            return TryFire(layer, own, false, ordered ? IndexOf(own, layer.Active) : -1, n0, layer.Time, dt, length);
        }

        static int IndexOf(List<AvatarAnimatorData.Transition> list, AvatarAnimatorData.Transition transition)
        {
            for (var i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], transition)) return i;
            return -1;
        }

        // The first transition of the list that may be taken now. until >= 0
        // limits the list to the entries before it (ordered interruption);
        // otherwise the running transition may start again.
        bool TryFire(LayerRun layer, List<AvatarAnimatorData.Transition> list, bool fromAny, int until,
            double n0, double n1, double dt, double sourceLength)
        {
            var count = until >= 0 ? until : list.Count;
            for (var i = 0; i < count; i++)
            {
                var transition = list[i];
                // Unity never takes a transition with neither an exit time nor a condition.
                if (!transition.HasExitTime && transition.Conditions.Count == 0) continue;
                double overshoot = 0;
                if (transition.HasExitTime)
                {
                    var at = Crossing(transition.ExitTime, n0, n1);
                    if (!(at <= n1)) continue;
                    // M2: the part of the frame after the crossing already runs the transition.
                    overshoot = n1 > n0 ? (n1 - at) / (n1 - n0) * dt : 0;
                }
                if (!Pass(transition.Conditions)) continue;
                chainCount = 0;
                chain[chainCount++] = transition;
                var machine = layer.Layer.States[layer.State].Machine;
                var destination = Resolve(layer.Layer, transition, fromAny ? 0 : machine, 0);
                if (destination < 0) continue;
                // Mid-transition, "self" is the source of the running transition.
                if (fromAny && !transition.CanTransitionToSelf && destination == layer.State) continue;
                Fire(layer, transition, destination, fromAny, sourceLength, overshoot);
                return true;
            }
            return false;
        }

        // M2: the first normalized time after n0 at which exit time e is
        // reached: e itself for e >= 1, the next k + e for e < 1 (every loop).
        // The starting time does not count, so e = 0 waits for the end of the
        // first loop. NaN when e >= 1 is already behind.
        static double Crossing(double exitTime, double n0, double n1)
        {
            if (exitTime >= 1) return n0 < exitTime ? exitTime : double.NaN;
            return Math.Max(Math.Floor(n0 - exitTime) + 1, 0) + exitTime;
        }

        // The state a transition ends in, following Entry and Exit, or -1 when
        // it leads nowhere. owner is the machine the transition leaves from.
        int Resolve(AvatarAnimatorData.Layer layer, AvatarAnimatorData.Transition transition, int owner, int depth)
        {
            if (transition.ToState.HasValue) return transition.ToState.Value;
            if (transition.ToMachine.HasValue) return ResolveEntry(layer, transition.ToMachine.Value, depth + 1);
            return ResolveExit(layer, owner, depth + 1);
        }

        int ResolveEntry(AvatarAnimatorData.Layer layer, int machine, int depth)
        {
            if (depth >= chain.Length - 1) return -1;
            var m = layer.Machines[machine];
            foreach (var entry in m.EntryTransitions)
                if (Pass(entry.Conditions))
                {
                    chain[chainCount++] = entry;
                    return Resolve(layer, entry, machine, depth);
                }
            return m.DefaultState;
        }

        // Leaving machine: the root goes back through its Entry; another
        // machine takes its parent's first transition out of it that passes,
        // else its parent's Entry.
        int ResolveExit(AvatarAnimatorData.Layer layer, int machine, int depth)
        {
            if (depth >= chain.Length - 1) return -1;
            if (machine == 0) return ResolveEntry(layer, 0, depth);
            var m = layer.Machines[machine];
            foreach (var exit in m.ExitTransitions)
                if (Pass(exit.Conditions))
                {
                    chain[chainCount++] = exit;
                    return Resolve(layer, exit, m.Parent, depth);
                }
            return ResolveEntry(layer, m.Parent, depth);
        }

        // M3: Animator rounds each division and the sum to single precision.
        // For a relative duration it first puts the step in units of the
        // source state's length. Folding the divisions together can move
        // the first frame on which the next transition may start.
        static double AdvanceProgress(LayerRun layer, double dt)
        {
            var units = (float)((float)dt / layer.TransitionUnit);
            var step = (float)(units / (float)layer.Active.Duration);
            return (float)(layer.Progress + step);
        }

        void Fire(LayerRun layer, AvatarAnimatorData.Transition transition, int destination, bool fromAny,
            double sourceLength, double overshoot)
        {
            var unit = transition.HasFixedDuration ? 1f : (float)sourceLength;
            var instant = (float)transition.Duration <= 0 || unit <= 0;
            // A layer that enters its own state again at once, each frame (an Any
            // State transition that may go to itself, say), repeats the frame
            // exactly; Settles decides whether the frames to come are the same.
            if (!layer.Transitioning && destination == layer.State && !transition.HasExitTime && instant && layer.Repeated == null)
                layer.Repeated = transition;
            else moved = true;
            // M4: the triggers the transitions passed are used up at the end of the frame.
            for (var c = 0; c < chainCount; c++)
                foreach (var condition in chain[c].Conditions)
                    if (types[condition.Parameter] == TriggerType) spent[condition.Parameter] = true;
            // M5: a transition that starts itself again does not run its destination's
            // behaviours again, so they run once as before (not measured in Unity).
            var restart = layer.Transitioning && ReferenceEquals(transition, layer.Active) && destination == layer.Next;
            if (layer.Transitioning)
            {
                // M5: the interrupted blend continues as a still copy.
                Snap(layer);
                layer.Frozen = true;
                layer.InterruptSerial++;
            }
            layer.Transitioning = true;
            layer.Active = transition;
            layer.ActiveFromAny = fromAny;
            layer.Next = destination;
            layer.NextTime = transition.Offset;
            layer.Progress = 0;
            layer.TransitionUnit = unit;
            if (restart)
            {
                layer.EnterSerial++;
                layer.EnteredState = -1;
            }
            else Enter(layer, destination);
            if (overshoot > 0)
            {
                var states = layer.Layer.States;
                layer.NextTime = AdvanceTime(states[destination], layer.NextTime, overshoot, StateLength(states[destination]));
                // Unity takes this part from the normalized time past the exit
                // time, so the last digits differ here (2026-12-30 decision).
                if (!instant) layer.Progress = AdvanceProgress(layer, overshoot);
            }
            // M3: a transition of no length ends now; the next waits a frame.
            if (instant || layer.Progress >= 1) Complete(layer);
        }

        // A layer that passed keeps no Out, so rebuild it before copying.
        void Snap(LayerRun layer)
        {
            if (layer.Passed >= 0) Rebuild(layer);
            Array.Copy(layer.Out, layer.Snapshot, layer.Out.Length);
            Array.Copy(layer.OutWritten, layer.SnapshotWritten, layer.OutWritten.Length);
            layer.SnapshotPose = layer.Pose;
            if (layer.OutCovered != null)
            {
                Array.Copy(layer.OutCovered, layer.SnapshotCovered, layer.OutCovered.Length);
                layer.SnapshotCoversAll = layer.CoversAll;
            }
            if (layer.Share == null) return;
            Array.Copy(layer.Share, layer.SnapshotShare, layer.Share.Length);
            Array.Copy(layer.Mix, layer.SnapshotMix, layer.Mix.Length);
        }

        static void Complete(LayerRun layer)
        {
            layer.State = layer.Next;
            layer.Time = layer.NextTime;
            layer.Next = -1;
            layer.Transitioning = false;
            layer.Frozen = false;
            layer.Active = null;
        }

        // A synced layer moves with its source; the behaviours of its copied
        // machines and of its own states run when the source enters them. A
        // source later in the list is a frame ahead of it.
        void Sync(LayerRun layer)
        {
            var source = layers[layer.Source];
            // A source later in the list moved in the last frame.
            if (source.InterruptSerial != layer.SeenInterruptSerial || source.EnterSerial != layer.SeenEnterSerial || source.State != layer.State
                || source.Next != layer.Next || source.Transitioning != layer.Transitioning || source.Frozen != layer.Frozen)
                moved = true;
            if (source.InterruptSerial != layer.SeenInterruptSerial)
            {
                layer.SeenInterruptSerial = source.InterruptSerial;
                Snap(layer);
            }
            layer.State = source.State;
            layer.Next = source.Next;
            layer.Time = source.Time;
            layer.NextTime = source.NextTime;
            layer.Progress = source.Progress;
            layer.Transitioning = source.Transitioning;
            layer.Frozen = source.Frozen;
            if (source.EnterSerial != layer.SeenEnterSerial)
            {
                layer.SeenEnterSerial = source.EnterSerial;
                if (source.EnteredState >= 0) RunBehaviours(layer.Layer, source.EnteredState);
            }
        }

        void Enter(LayerRun layer, int state)
        {
            layer.EnterSerial++;
            layer.EnteredState = state;
            RunBehaviours(layer.Layer, state);
        }

        // M8: the behaviours of the machines holding the state, outer first,
        // then the state's own.
        void RunBehaviours(AvatarAnimatorData.Layer layer, int state)
        {
            var s = layer.States[state];
            RunMachineBehaviours(layer, s.Machine);
            foreach (var behaviour in s.Behaviours) Run(behaviour);
        }

        void RunMachineBehaviours(AvatarAnimatorData.Layer layer, int machine)
        {
            if (machine < 0) return;
            var m = layer.Machines[machine];
            // Parents come before their children, so this ends.
            if (m.Parent < machine) RunMachineBehaviours(layer, m.Parent);
            foreach (var behaviour in m.Behaviours) Run(behaviour);
        }

        void Run(AvatarAnimatorData.Behaviour behaviour)
        {
            switch (behaviour.Type)
            {
                case "parameterDriver":
                    drivers.Add(behaviour);
                    break;
                case "layerControl":
                    var controller = Controller(behaviour.Playable);
                    // A controller's base layer stays at 1, as with SetLayerWeight.
                    if (controller >= 0 && behaviour.Layer > 0 && behaviour.Layer < controllerEnd[controller] - controllerStart[controller])
                    {
                        var target = layers[controllerStart[controller] + behaviour.Layer];
                        // M10: a 0 s blend takes the goal at once.
                        target.WeightBlending = behaviour.BlendDuration > 0;
                        target.WeightFrom = target.Weight;
                        target.WeightGoal = behaviour.GoalWeight;
                        target.WeightDuration = behaviour.BlendDuration;
                        target.WeightElapsed = 0;
                        if (!target.WeightBlending)
                        {
                            // A layer that has already stepped this frame plays the new weight from the next.
                            if (target.Weight != behaviour.GoalWeight) moved = true;
                            target.Weight = behaviour.GoalWeight;
                        }
                    }
                    break;
                case "playableLayerControl":
                    if (behaviour.Playable == "fx") FxControlled = true;
                    // The weight of a skipped controller moves too, unseen.
                    var playable = -1;
                    for (var c = 0; c < data.Controllers.Count; c++)
                        if (data.Controllers[c].Playable == behaviour.Playable) playable = c;
                    if (playable >= 0)
                    {
                        playableBlending[playable] = behaviour.BlendDuration > 0;
                        playableFrom[playable] = playableWeight[playable];
                        playableGoal[playable] = behaviour.GoalWeight;
                        playableDuration[playable] = behaviour.BlendDuration;
                        playableElapsed[playable] = 0;
                        if (!playableBlending[playable])
                        {
                            // A controller that has already played this frame plays the new weight from the next.
                            if (playableWeight[playable] != behaviour.GoalWeight) moved = true;
                            playableWeight[playable] = behaviour.GoalWeight;
                        }
                    }
                    break;
                case "trackingControl":
                    // Moves nothing the targets show; the host reads it (Animated).
                    foreach (var pair in behaviour.Tracking)
                        if (pair.Value == "animation") animatedParts.Add(pair.Key);
                        else if (pair.Value == "tracking") animatedParts.Remove(pair.Key);
                    break;
            }
        }

        // The index in Data.Controllers of the playing controller of the playable, or -1.
        int Controller(string playable)
        {
            foreach (var c in played)
                if (data.Controllers[c].Playable == playable) return c;
            return -1;
        }

        // M15: one controller's layers, each over the ones below it in the
        // controller (M6, M7), and then the controller over what the
        // controllers below it left, by its playable weight: a target it
        // covers takes its value, blended at a weight under 1 from what
        // the controllers below left, or from the rest when none covered it;
        // a target it does not cover keeps theirs. Its own layers do not see
        // the controllers below: there, a target none of its layers wrote
        // is the rest, or the controller's own value of the last frame (M6).
        void Play(int c, double dt)
        {
            // A single controller has nothing below: it plays over the rest as before.
            var stacked = below != null;
            isAnimated = controllerAnimated[c];
            posed = false;
            if (stacked)
            {
                // Its layers start from its own values of the last frame, as a
                // single controller does, not from what the controllers below
                // left, nor from what the ones above it showed.
                Array.Copy(values, below, values.Length);
                previous = own[c];
                lastPrevious = ownLast[c];
                Array.Copy(previous, values, values.Length);
                Array.Copy(written, belowWritten, written.Length);
                Array.Clear(written, 0, written.Length);
                Array.Clear(covered, 0, covered.Length);
                coversProperties = coversTransforms = false;
                coveredUnmasked = null;
            }
            for (var l = controllerStart[c]; l < controllerEnd[c]; l++)
            {
                var layer = layers[l];
                if (layer.Skipped) continue;
                if (layer.Source >= 0) Sync(layer);
                else Step(layer, dt);
                Output(layer);
            }
            if (animatedWritten)
            {
                animatedWritten = false;
                for (var t = 0; t < written.Length; t++) written[t] |= isAnimated[t];
            }
            if (stacked)
            {
                // Its own values, for its next frame; and from here on a target
                // other than a muscle or a parameter counts as written where the
                // controller covers it (see Covers), not where a layer set a value.
                var kept = ownLast[c];
                for (var t = 0; t < values.Length; t++)
                {
                    kept[t] = values[t];
                    if (isMuscle[t] || isParameter[t]) continue;
                    if (values[t] != previous[t]) ownMoved = true;
                    written[t] = covered[t] || (isTransform[t] ? coversTransforms : coversProperties);
                }
                ownLast[c] = own[c];
                own[c] = kept;
            }
            var weight = Math.Max(0, playableWeight[c]);
            // What lies under the controller is left by 1 - weight where it writes.
            var left = weight < 1 ? 1 - weight : 0;
            // M16: the muscles the controller covers in a frame one of its layers
            // poses, where none of them wrote one too; in a frame none does, it
            // leaves every muscle to what lies under it.
            var pose = posed ? controllerPose[c] : null;
            // M18: a turn the controller wrote takes the sign nearer what it blends over below.
            if (weight < 1)
                for (var g = 0; g < turns.Length; g++)
                {
                    var turn = turns[g];
                    turnBlended[g] = written[turn[0]] && written[turn[1]] && written[turn[2]] && written[turn[3]];
                    if (!turnBlended[g]) continue;
                    double dot = 0;
                    foreach (var t in turn) dot += values[t] * (stacked && belowWritten[t] ? below[t] : rest[t]);
                    if (dot < 0)
                        foreach (var t in turn) values[t] = -values[t];
                }
            if (!stacked)
                for (var t = 0; t < values.Length; t++)
                    if (written[t])
                    {
                        if (weight < 1) values[t] = Blend(t, rest[t], values[t], weight);
                        hostShare[t] = left;
                    }
                    // Alone it plays over the rest as before, but over the host's pose its muscles
                    // cover the host's even where no clip moves them (M16): the rest under its weight.
                    else if (pose != null && pose[t]) hostShare[t] = left;
            if (stacked)
                for (var t = 0; t < values.Length; t++)
                {
                    if (!written[t] && pose != null && pose[t])
                    {
                        values[t] = rest[t];
                        written[t] = true;
                    }
                    if (written[t])
                    {
                        if (weight < 1) values[t] = Blend(t, belowWritten[t] ? below[t] : rest[t], values[t], weight);
                        hostShare[t] *= left;
                    }
                    else
                    {
                        values[t] = below[t];
                        written[t] = belowWritten[t];
                    }
                }
            // And has length 1 after the blend.
            if (weight < 1)
                for (var g = 0; g < turns.Length; g++)
                {
                    if (!turnBlended[g]) continue;
                    var turn = turns[g];
                    for (var i = 0; i < 4; i++) turnA[i] = values[turn[i]];
                    Unit(turnA);
                    for (var i = 0; i < 4; i++) values[turn[i]] = turnA[i];
                }
        }

        // VRChat's Avatar Parameter Driver.
        void Drive(AvatarAnimatorData.Operation operation)
        {
            var parameter = operation.Parameter;
            var type = types[parameter];
            double value;
            switch (operation.Type)
            {
                case "set":
                    value = operation.Value;
                    break;
                case "add":
                    value = parameters[parameter] + operation.Value;
                    break;
                case "random":
                    if (type == BoolType || type == TriggerType)
                        value = random(parameter) < operation.Chance ? 1 : 0;
                    else if (type == IntType)
                    {
                        var low = (int)operation.ValueMin;
                        var high = (int)operation.ValueMax;
                        var held = parameters[parameter];
                        if (high < low) value = low;
                        else if (operation.PreventRepeats && high > low && held >= low && held <= high)
                        {
                            // One of the range's other values, the held one left out.
                            var drawn = low + Math.Min(high - low - 1, (int)Math.Floor(random(parameter) * (high - low)));
                            value = drawn >= held ? drawn + 1 : drawn;
                        }
                        else value = low + Math.Min(high - low, (int)Math.Floor(random(parameter) * (high - low + 1.0)));
                    }
                    else
                        value = operation.ValueMin + random(parameter) * (operation.ValueMax - operation.ValueMin);
                    if (RandomResult != null) value = RandomResult(parameter, Convert(type, value));
                    break;
                default: // copy
                    value = parameters[operation.Source.Value];
                    if (operation.ConvertRange)
                    {
                        var span = operation.SourceMax - operation.SourceMin;
                        var t = span != 0 ? Math.Max(0, Math.Min(1, (value - operation.SourceMin) / span)) : 0;
                        value = operation.DestMin + (operation.DestMax - operation.DestMin) * t;
                    }
                    break;
            }
            // M11: a parameter a clip animates does not change.
            if (!double.IsNaN(value) && !double.IsInfinity(value) && parameterTargets[parameter] < 0) parameters[parameter] = Convert(type, value);
        }

        void BlendWeight(LayerRun layer, double dt)
        {
            if (!layer.WeightBlending) return;
            moved = true;
            layer.WeightElapsed += dt;
            var t = layer.WeightDuration > 0 ? Math.Min(1, layer.WeightElapsed / layer.WeightDuration) : 1;
            layer.Weight = layer.WeightFrom + (layer.WeightGoal - layer.WeightFrom) * t;
            if (t >= 1) layer.WeightBlending = false;
        }

        bool Pass(List<AvatarAnimatorData.Condition> conditions)
        {
            foreach (var condition in conditions)
            {
                var value = parameters[condition.Parameter];
                var threshold = (double)(float)condition.Threshold;
                bool pass;
                switch (condition.Mode)
                {
                    case "if": pass = value != 0; break;
                    case "ifNot": pass = value == 0; break;
                    case "greater": pass = value > threshold; break;
                    case "less": pass = value < threshold; break;
                    case "equals": pass = value == Math.Truncate(threshold); break;
                    default: pass = value != Math.Truncate(threshold); break;
                }
                if (!pass) return false;
            }
            return true;
        }

        double ParameterOr(int? parameter, double fallback) => parameter.HasValue ? parameters[parameter.Value] : fallback;

        double AdvanceTime(AvatarAnimatorData.State state, double time, double dt, double length)
        {
            if (state.TimeParameter.HasValue) return parameters[state.TimeParameter.Value];
            var speed = state.Speed * ParameterOr(state.SpeedParameter, 1);
            return (float)((float)time + (float)(dt * speed / length));
        }

        // Seconds per normalized time unit at the parameters' current values.
        double StateLength(AvatarAnimatorData.State state) => state.Motion < 0 ? EmptyLength : MotionLength(state.Motion);

        double MotionLength(int motion)
        {
            var m = data.Motions[motion];
            if (m.Type == "clip")
            {
                var duration = data.Clips[m.Clip].Duration;
                return duration > 0 ? duration : EmptyLength;
            }
            var weights = Weights(motion);
            double sum = 0, total = 0;
            for (var c = 0; c < weights.Length; c++)
            {
                var w = weights[c];
                if (w == 0) continue;
                var child = m.Children[c].Motion;
                var length = child < 0 ? EmptyLength : MotionLength(child);
                var scale = m.Children[c].TimeScale;
                sum += Math.Abs(w) * (scale != 0 ? length / Math.Abs(scale) : length);
                total += Math.Abs(w);
            }
            // Weights of motion are rewritten by the recursion above only for
            // other motions, so they still hold this tree's.
            return total > 0 ? sum / total : EmptyLength;
        }

        // A tree's children's weights at the current parameter values.
        double[] Weights(int motion)
        {
            var m = data.Motions[motion];
            var weights = childWeights[motion];
            Array.Clear(weights, 0, weights.Length);
            if (weights.Length == 0) return weights;
            if (m.BlendType == "direct")
            {
                double sum = 0;
                // Unity reads a negative direct weight as 0.
                for (var c = 0; c < weights.Length; c++) sum += weights[c] = Math.Max(0, parameters[m.Children[c].DirectParameter.Value]);
                if (m.NormalizedBlendValues && sum > 0)
                    for (var c = 0; c < weights.Length; c++) weights[c] /= sum;
                return weights;
            }
            var children = m.Children;
            if (m.BlendType == "2dFreeformCartesian")
            {
                // M12.
                double x = parameters[m.Parameters[0]], y = parameters[m.Parameters[1]], sum = 0;
                for (var i = 0; i < weights.Length; i++)
                {
                    if (children[i].Motion < 0) continue;
                    double w = 1, fromX = x - children[i].X, fromY = y - children[i].Y;
                    for (var j = 0; j < weights.Length && w > 0; j++)
                    {
                        if (j == i || children[j].Motion < 0) continue;
                        double toX = children[j].X - children[i].X, toY = children[j].Y - children[i].Y, distance = toX * toX + toY * toY;
                        if (distance > 0) w = Math.Min(w, 1 - (fromX * toX + fromY * toY) / distance);
                    }
                    sum += weights[i] = Math.Max(0, w);
                }
                if (sum > 0)
                    for (var c = 0; c < weights.Length; c++) weights[c] /= sum;
                return weights;
            }
            if (m.BlendType == "2dSimpleDirectional")
            {
                // M13.
                double x = parameters[m.Parameters[0]], y = parameters[m.Parameters[1]], centre = 1;
                var directions = childOrder[motion];
                if (centres[motion])
                {
                    if (x == 0 && y == 0) weights[centreChild[motion]] = 1;
                    return weights;
                }
                if ((x != 0 || y != 0) && directions.Length >= 2)
                    for (var k = 0; k < directions.Length; k++)
                    {
                        int a = directions[k], b = directions[(k + 1) % directions.Length];
                        double ax = children[a].X, ay = children[a].Y, bx = children[b].X, by = children[b].Y;
                        double det = ax * by - ay * bx, fromA = ax * y - ay * x, toB = x * by - y * bx;
                        // Neighbours 180 degrees or more apart leave the point to the centre.
                        if (det <= 0 || fromA <= 0 || toB < 0) continue;
                        double wa = toB / det, wb = fromA / det, sum = wa + wb;
                        // Past the line between the two, the centre has no weight.
                        if (sum > 1) { wa /= sum; wb /= sum; sum = 1; }
                        weights[a] = wa;
                        weights[b] = wb;
                        centre = 1 - sum;
                        break;
                    }
                if (centreChild[motion] >= 0) weights[centreChild[motion]] += centre;
                else
                    foreach (var d in directions) weights[d] += centre / directions.Length;
                return weights;
            }
            if (m.BlendType == "2dFreeformDirectional")
            {
                // M14.
                double x = parameters[m.Parameters[0]], y = parameters[m.Parameters[1]], sum = 0;
                var length = Math.Sqrt(x * x + y * y);
                int playing = 0;
                var centre = false;
                for (var i = 0; i < weights.Length; i++)
                {
                    if (children[i].Motion < 0) continue;
                    playing++;
                    double xi = children[i].X, yi = children[i].Y, li = Math.Sqrt(xi * xi + yi * yi);
                    centre |= li == 0;
                    // A child away from the centre starts from its angle to the point: 1 in its direction, 0 opposite.
                    var w = li > 0 && length > 0 ? 1 - Math.Abs(Angle(xi, yi, x, y)) / Math.PI : 1;
                    for (var j = 0; j < weights.Length && w > 0; j++)
                    {
                        if (j == i || children[j].Motion < 0 || (children[j].X == xi && children[j].Y == yi)) continue;
                        double xj = children[j].X, yj = children[j].Y, lj = Math.Sqrt(xj * xj + yj * yj), mean = (li + lj) / 2;
                        double between, toPoint;
                        if (li == 0 || lj == 0)
                        {
                            // A child at the centre has no direction: the angle is the other child's to the point.
                            var away = li == 0 ? j : i;
                            between = length > 0 ? Math.Abs(Angle(children[away].X, children[away].Y, x, y)) : 0;
                            toPoint = li == 0 ? 0 : between;
                        }
                        else
                        {
                            between = Angle(xi, yi, xj, yj);
                            toPoint = length > 0 ? Angle(xi, yi, x, y) : 0;
                        }
                        double radial = (lj - li) / mean, distance = radial * radial + between * between;
                        w = Math.Min(w, 1 - ((length - li) / mean * radial + toPoint * between) / distance);
                    }
                    sum += weights[i] = Math.Max(0, w);
                }
                // With no weight anywhere, or at (0, 0) without a child there, the children share equally.
                if (sum == 0 || (length == 0 && !centre))
                    for (var c = 0; c < weights.Length; c++) weights[c] = children[c].Motion < 0 ? 0 : 1.0 / playing;
                else
                    for (var c = 0; c < weights.Length; c++) weights[c] /= sum;
                return weights;
            }
            // 1D: between the two neighbouring thresholds, clamped at the ends.
            var p = parameters[m.Parameters[0]];
            var order = childOrder[motion];
            if (p <= children[order[0]].Threshold) { weights[order[0]] = 1; return weights; }
            var last = order[order.Length - 1];
            if (p >= children[last].Threshold) { weights[last] = 1; return weights; }
            for (var i = 0; i + 1 < order.Length; i++)
            {
                double low = children[order[i]].Threshold, high = children[order[i + 1]].Threshold;
                if (p >= low && p < high)
                {
                    var t = (p - low) / (high - low);
                    weights[order[i]] = 1 - t;
                    weights[order[i + 1]] = t;
                    break;
                }
            }
            return weights;
        }

        // The signed angle from a to b, in radians.
        static double Angle(double ax, double ay, double bx, double by) => Math.Atan2(ax * by - ay * bx, ax * bx + ay * by);

        // A 2D tree's children with a motion away from (0, 0), by angle, a
        // child in the direction of an earlier one left out; and its child
        // with a motion at (0, 0) (-1 none) and whether it has more than one.
        static void Directions(AvatarAnimatorData.Motion m, out int[] directions, out int centre, out bool centres)
        {
            var children = m.Children;
            var kept = new List<int>();
            centre = -1;
            centres = false;
            for (var c = 0; c < children.Count; c++)
            {
                if (children[c].Motion < 0) continue;
                double x = children[c].X, y = children[c].Y;
                if (x == 0 && y == 0)
                {
                    if (centre == -1) centre = c;
                    else centres = true;
                    continue;
                }
                var same = false;
                foreach (var k in kept) same |= children[k].X * y - children[k].Y * x == 0 && children[k].X * x + children[k].Y * y > 0;
                if (!same) kept.Add(c);
            }
            // Stable: children at one angle cannot both be kept.
            kept.Sort((a, b) => Math.Atan2(children[a].Y, children[a].X).CompareTo(Math.Atan2(children[b].Y, children[b].X)));
            directions = kept.ToArray();
        }

        // The state's value of each target its motion writes: the children's
        // values weighted, a child that does not write a target giving the
        // default (Rest with Write Defaults, else the previous value).
        void Evaluate(Side side, LayerRun layer, int state, double time)
        {
            var s = layer.Layer.States[state];
            var targets = stateTargets[layer.Index][state];
            side.Current++;
            side.Total = 0;
            side.Muscles = false;
            foreach (var t in targets)
            {
                side.Accumulated[t] = 0;
                side.AccumulatedWeight[t] = 0;
                side.Best[t] = 0;
                side.Stamp[t] = side.Current;
            }
            if (s.Motion < 0) return;
            var normalized = time + ParameterOr(s.CycleOffsetParameter, s.CycleOffset);
            Accumulate(side, s.Motion, 1, normalized);
            // A motion with no weight at all writes nothing, as a state without a
            // motion: with Write Defaults the layers below, without the layer's own
            // last value (measured in directFallback).
            if (side.Total <= 0)
            {
                side.Current++;
                side.Muscles = false;
                return;
            }
            foreach (var t in targets)
            {
                // With Write Defaults a target only children of weight 0 write is
                // not written, as by a motion without it: the layers below keep
                // it, and a muscle is the rest when a weighted child writes
                // another muscle (measured in zeroWeight and zeroWeightMuscle;
                // stepped targets not measured, so they stay as before). A
                // muscle is not written without Write Defaults either: only a
                // clip with weight writes one (M6).
                if ((s.WriteDefaults || isMuscle[t]) && side.AccumulatedWeight[t] <= 0 && !stepped[t])
                {
                    side.Stamp[t] = side.Current - 1;
                    continue;
                }
                // Without Write Defaults, a child that does not write the target
                // gives what the layers below leave this frame (measured in treeFallback).
                var fallback = s.WriteDefaults || (isMuscle[t] && side.Muscles) ? rest[t] : Wrote(t) ? values[t] : previous[t];
                // With Write Defaults the rest fills only what the writing motions
                // leave of 1, so direct weights summing over 1 do not add the rest
                // again. Without it the motions that do not write the target give
                // the fallback with their weight, and what all the weights leave
                // of 1 is the rest (both measured in directFallback).
                var missing = s.WriteDefaults ? Math.Max(0, 1 - side.AccumulatedWeight[t]) : side.Total - side.AccumulatedWeight[t];
                var unweighted = s.WriteDefaults ? 0 : Math.Max(0, 1 - side.Total);
                // The motions that do not write a stepped target give the
                // fallback with their weight together (not measured in a tree whose
                // weights do not sum to 1, so it stays as before).
                side.Value[t] = stepped[t] ? (side.Best[t] >= side.Total - side.AccumulatedWeight[t] ? side.Accumulated[t] : fallback)
                    : side.Accumulated[t] + missing * fallback + unweighted * rest[t];
            }
            // M18: a turn is filled whole, by the same weights: the fallback and
            // then the rest join the sum with the sign nearer it, as a child does.
            foreach (var g in stateTurns[layer.Index][state])
            {
                var turn = turns[g];
                if (side.Stamp[turn[0]] != side.Current || side.Stamp[turn[1]] != side.Current || side.Stamp[turn[2]] != side.Current || side.Stamp[turn[3]] != side.Current) continue;
                double dot = 0;
                for (var c = 0; c < 4; c++)
                {
                    var t = turn[c];
                    turnA[c] = side.Accumulated[t];
                    turnB[c] = s.WriteDefaults ? rest[t] : Wrote(t) ? values[t] : previous[t];
                    dot += turnA[c] * turnB[c];
                }
                var sign = dot < 0 ? -1 : 1;
                for (var c = 0; c < 4; c++)
                {
                    var given = side.AccumulatedWeight[turn[c]];
                    turnA[c] += sign * (s.WriteDefaults ? Math.Max(0, 1 - given) : side.Total - given) * turnB[c];
                }
                var left = s.WriteDefaults ? 0 : Math.Max(0, 1 - side.Total);
                if (left > 0)
                {
                    dot = 0;
                    for (var c = 0; c < 4; c++) dot += turnA[c] * rest[turn[c]];
                    sign = dot < 0 ? -1 : 1;
                    for (var c = 0; c < 4; c++) turnA[c] += sign * left * rest[turn[c]];
                }
                for (var c = 0; c < 4; c++) side.Value[turn[c]] = turnA[c];
            }
        }

        void Accumulate(Side side, int motion, double weight, double normalized)
        {
            var m = data.Motions[motion];
            if (m.Type == "clip")
            {
                side.Total += weight;
                var clip = data.Clips[m.Clip];
                var local = normalized + (clip.Loop ? clip.CycleOffset : 0);
                var time = clip.Duration <= 0 ? 0 : (clip.Loop ? local - Math.Floor(local) : Math.Max(0, Math.Min(1, local))) * clip.Duration;
                var tracks = clip.Tracks;
                var turned = clipTurned[m.Clip];
                for (var i = 0; i < tracks.Count; i++)
                {
                    if (turned[i]) continue;
                    var track = tracks[i];
                    var t = track.Target;
                    side.AccumulatedWeight[t] += weight;
                    side.Muscles |= isMuscle[t];
                    if (!stepped[t]) side.Accumulated[t] += weight * track.Curves[0].Evaluate(time);
                    // The first of equal weights stays.
                    else if (weight > side.Best[t])
                    {
                        side.Best[t] = weight;
                        side.Accumulated[t] = track.Curves[0].Evaluate(time);
                    }
                }
                // M18: a turn is added whole, with the sign nearer the sum so far.
                foreach (var turn in clipTurns[m.Clip])
                {
                    double dot = 0;
                    for (var c = 0; c < 4; c++)
                    {
                        var track = tracks[turn[c]];
                        turnA[c] = track.Curves[0].Evaluate(time);
                        dot += side.Accumulated[track.Target] * turnA[c];
                    }
                    var signed = dot < 0 ? -weight : weight;
                    for (var c = 0; c < 4; c++)
                    {
                        var t = tracks[turn[c]].Target;
                        side.AccumulatedWeight[t] += weight;
                        side.Accumulated[t] += signed * turnA[c];
                    }
                }
                return;
            }
            var weights = Weights(motion);
            for (var c = 0; c < weights.Length; c++)
            {
                var w = weights[c];
                if (w == 0) continue;
                var child = m.Children[c];
                // Recursion rewrites only other trees' weights (no tree holds itself).
                // Children share the tree's normalized time; a time scale only
                // changes the tree's length (MotionLength).
                if (child.Motion < 0) side.Total += weight * w;
                else Accumulate(side, child.Motion, weight * w, normalized + child.CycleOffset);
            }
        }

        // M17: in the frame a base layer's transition ends in a state that holds no
        // value, out of a side that held one, the layer still shows that side.
        void Output(LayerRun layer)
        {
            var left = layer.Left;
            layer.Left = -1;
            if (left < 0 || layer.State < 0 || layer.Transitioning)
            {
                Blended(layer);
                return;
            }
            var states = layer.Layer.States;
            var state = layer.State;
            var time = layer.Time;
            Evaluate(sideB, layer, state, time);
            var lingers = Holds(sideB, states[state]) <= 0;
            if (lingers && !layer.LeftFrozen)
            {
                Evaluate(sideA, layer, left, layer.LeftTime);
                lingers = Holds(sideA, states[left]) > 0;
            }
            if (!lingers)
            {
                Blended(layer);
                return;
            }
            // The blend once more, whole on the side that held a value (Blend is 0).
            layer.State = left;
            layer.Time = layer.LeftTime;
            layer.Next = state;
            layer.NextTime = time;
            layer.Transitioning = true;
            layer.Frozen = layer.LeftFrozen;
            Blended(layer);
            layer.State = state;
            layer.Time = time;
            layer.Next = -1;
            layer.Transitioning = false;
            layer.Frozen = false;
        }

        // M6 and M7 decide what a side or a layer that does not write a target leaves.
        void Blended(LayerRun layer)
        {
            var animated = layer.Animated;
            outputs++;
            layer.Mixed = false;
            layer.Poses = false;
            if (layer.State < 0)
            {
                Array.Clear(layer.OutWritten, 0, layer.OutWritten.Length);
                Forget(layer);
                return;
            }
            if (!layer.Frozen) Evaluate(sideA, layer, layer.State, layer.Time);
            if (layer.Transitioning) Evaluate(sideB, layer, layer.Next, layer.NextTime);
            var weight = layer.First ? 1 : layer.Weight;
            var states = layer.Layer.States;
            // M5: how much of the blend holds a pose.
            layer.SourceHolds = layer.Frozen || Holds(sideA, states[layer.State]) > 0;
            layer.NextHolds = layer.Transitioning && Holds(sideB, states[layer.Next]) > 0;
            layer.Pose = layer.Frozen ? layer.SnapshotPose : layer.SourceHolds ? 1 : 0;
            layer.Blend = layer.Transitioning ? Math.Min(1, layer.Progress) : 0;
            if (layer.Transitioning)
            {
                var held = layer.NextHolds ? 1 : 0;
                // M17: the base layer mixes only the sides that hold a value, and a still copy is one.
                if (layer.First && layer.SourceHolds != layer.NextHolds) layer.Blend = held;
                // The part moves with the progress, which only a still copy reads: the
                // frames to come differ when the transition may be interrupted (a source
                // that does not hold the transition itself counts as one that may).
                var running = (layer.Source >= 0 ? layers[layer.Source] : layer).Active;
                if (held != layer.Pose && layer.Share != null && (running == null || running.InterruptionSource != "none"))
                    layer.Mixed = true;
                layer.Pose += (held - layer.Pose) * Math.Min(1, layer.Progress);
            }
            // M6: the layer poses when its state, or the state it moves to once that has
            // weight, does; with the still copy of an interrupted blend, when any of the
            // blend holds a pose (a layer that keeps no such part, the base layer, always: M17).
            layer.Poses = layer.Frozen ? layer.Share == null || layer.Pose > 0
                : Poses(sideA, states[layer.State]) || (layer.Transitioning && layer.Blend > 0 && Poses(sideB, states[layer.Next]));
            posed |= layer.Poses;
            if (layer.OutCovered != null)
            {
                // M15: a side that is a motion without Write Defaults covers every
                // target the layer's mask lets it move, the controller's or not.
                var all = layer.Frozen ? layer.SnapshotCoversAll : CoversAll(sideA, layer, layer.State);
                if (layer.Transitioning && layer.Blend > 0) all |= CoversAll(sideB, layer, layer.Next);
                layer.CoversAll = all;
                if (all && weight > 0)
                {
                    coversProperties = true;
                    if (layer.Unmasked == null) coversTransforms = true;
                    else if (layer.Unmasked != coveredUnmasked)
                    {
                        // Many layers share the base layer's list: once is enough.
                        coveredUnmasked = layer.Unmasked;
                        foreach (var t in coveredUnmasked) covered[t] = true;
                    }
                }
            }
            // A layer resting in a motion state without Write Defaults at full weight passes
            // every target its motion does not write through unchanged: the value stays what
            // the layers below leave, the target counts as written and the layer's own value
            // of it is that value. A controller of many such layers (one per menu toggle) would
            // visit layers × targets every frame (#3664), so such a layer only visits its
            // motion's targets, marks the rest written at once, and rebuilds its own values
            // from the last frame's log in the first frame it stops passing.
            var passes = !layer.Transitioning && !layer.Frozen && weight >= 1 && layer.AnimatesAll
                && states[layer.State].Motion >= 0 && sideA.Total > 0 && !states[layer.State].WriteDefaults && !layer.StateMuscles[layer.State];
            if (layer.Passed >= 0 && !passes) Rebuild(layer);
            if (passes)
            {
                // Such a state is without Write Defaults and no mask leaves a target out,
                // so Animated holds every target the controller animates.
                animatedWritten = true;
                if (layer.Passed != layer.State) moved = true;
                layer.Passed = layer.State;
                foreach (var k in layer.StateKeys[layer.State]) OutputTarget(layer, k, weight);
                return;
            }
            var serial = layer.Source >= 0 ? layer.SeenEnterSerial : layer.EnterSerial;
            if (layer.Transitioning && layer.HeldSerial != serial)
            {
                layer.HeldSerial = serial;
                // A muscle the layer holds no value of is the rest (M6).
                for (var k = 0; k < animated.Length; k++)
                    layer.Held[k] = layer.OutWritten[k] ? layer.Out[k] : isMuscle[animated[k]] ? rest[animated[k]] : previous[animated[k]];
            }
            // M7: a layer resting at weight 0 forgets its own values, as one that never
            // wrote. Mid-transition they stay, as an interruption copies them (not measured
            // in Unity). Forgetting values kept from an earlier frame changes what the next
            // frame writes, so that frame is evaluated (#3664).
            var forgets = weight <= 0 && !layer.Transitioning;
            if (forgets && Array.IndexOf(layer.OutWritten, true) >= 0) moved = true;
            for (var k = 0; k < animated.Length; k++) OutputTarget(layer, k, weight);
            if (!forgets) return;
            Array.Clear(layer.OutWritten, 0, layer.OutWritten.Length);
            Forget(layer);
        }

        void Forget(LayerRun layer)
        {
            if (layer.OutCovered == null) return;
            Array.Clear(layer.OutCovered, 0, layer.OutCovered.Length);
            layer.CoversAll = false;
        }

        // M15: whether one side of the layer's blend covers Animated[k], a
        // target other than a muscle, over the controllers below: a motion
        // covers what a clip of it with weight writes and, without Write
        // Defaults, every other target too; a state without a motion (or with
        // one of no weight) covers nothing with Write Defaults and, without,
        // what the layer's last Output covered.
        bool Covers(Side side, LayerRun layer, int state, int t, int k)
        {
            var s = layer.Layer.States[state];
            if (s.Motion >= 0 && side.Total > 0) return !s.WriteDefaults || side.Stamp[t] == side.Current;
            return !s.WriteDefaults && layer.OutCovered[k];
        }

        bool CoversAll(Side side, LayerRun layer, int state)
        {
            var s = layer.Layer.States[state];
            return !s.WriteDefaults && ((s.Motion >= 0 && side.Total > 0) || layer.CoversAll);
        }

        // Keeps whether the layer covers Animated[k] this frame: its source
        // (the still copy's part) or, once that has weight, its destination.
        void Cover(LayerRun layer, int k, double weight)
        {
            if (layer.OutCovered == null) return;
            var t = layer.Animated[k];
            var covers = layer.Frozen ? layer.SnapshotCovered[k] : Covers(sideA, layer, layer.State, t, k);
            if (layer.Transitioning && layer.Blend > 0) covers |= Covers(sideB, layer, layer.Next, t, k);
            layer.OutCovered[k] = covers;
            if (covers && weight > 0) covered[t] = true;
        }

        bool Wrote(int t) => written[t] || (animatedWritten && isAnimated[t]);

        // A passing layer's own value of a target its motion did not write, as
        // of the last frame: what the layers below it in its controller left
        // then (the value at the start of that frame when none wrote it).
        void Rebuild(LayerRun layer)
        {
            var animated = layer.Animated;
            var own = layer.StateKeys[layer.Passed];
            layer.Passed = -1;
            moved = true;
            for (int k = 0, j = 0; k < animated.Length; k++)
            {
                // Keys are in ascending order, as Animated is.
                if (j < own.Length && own[j] == k) { j++; continue; }
                var t = animated[k];
                var e = lastHead[t];
                while (e >= 0 && (lastLayer[e] >= layer.Index || layers[lastLayer[e]].Controller != layer.Controller)) e = lastEarlier[e];
                var kept = e >= 0 ? lastValue[e] : lastPrevious[t];
                layer.Out[k] = kept;
                if (layer.Share != null)
                {
                    layer.Mix[k] = isMuscle[t] ? rest[t] : kept;
                    layer.Share[k] = 1;
                }
                // A passing layer poses nothing, so it has no value of a muscle (OutputMuscle).
                layer.OutWritten[k] = !isMuscle[t];
                if (layer.OutCovered != null) layer.OutCovered[k] = !isMuscle[t];
                if (isParameter[t]) layer.Own[k] = kept;
            }
        }

        void OutputTarget(LayerRun layer, int k, double weight)
        {
            var t = layer.Animated[k];
            if (isMuscle[t])
            {
                OutputMuscle(layer, k, weight);
                return;
            }
            var turn = layer.TurnOf[k];
            if (turn >= 0)
            {
                // M18: once for its four channels.
                if (layer.TurnSeen[turn] == outputs) return;
                layer.TurnSeen[turn] = outputs;
                OutputTurn(layer, layer.Turns[turn], weight);
                return;
            }
            OutputChannel(layer, k, weight);
        }

        // M5: whether Animated[k] comes from a still copy that holds a value of the
        // target by a part of its weight only. Toward a motion without Write Defaults
        // that does not write the target (not measured), the copy blends as one that
        // holds every value, as before.
        bool Partial(LayerRun layer, int k)
        {
            var states = layer.Layer.States;
            var t = layer.Animated[k];
            return layer.Frozen && layer.Share != null && !stepped[t] && layer.SnapshotShare[k] < 1
                && (Writes(sideB, layer, layer.Next, t) || states[layer.Next].WriteDefaults || states[layer.Next].Motion < 0 || sideB.Total <= 0);
        }

        // A target other than a muscle, by itself.
        void OutputChannel(LayerRun layer, int k, double weight)
        {
            var states = layer.Layer.States;
            var t = layer.Animated[k];
            if (Partial(layer, k))
            {
                // What the layers below leave: this frame's value, else the last frame's.
                var through = Wrote(t) ? values[t] : previous[t];
                // What a side that holds no value of the target leaves (SideValue).
                var below = Wrote(t) ? values[t] : rest[t];
                var progress = Math.Min(1, layer.Progress);
                var next = states[layer.Next];
                var copied = layer.SnapshotShare[k];
                var writes = Writes(sideB, layer, layer.Next, t);
                var hasB = SideValue(sideB, layer, layer.Next, t, k, through, layer.Progress > 0 && (writes || copied > 0), out var to);
                // The destination holds a value where its motion writes the target; a motion
                // that does not, with Write Defaults, holds the rest once the copy holds a
                // value; a state without a motion or Write Defaults, the layer's own.
                var holds = hasB && (writes || (next.Motion >= 0 && sideB.Total > 0 ? next.WriteDefaults && copied > 0 : !next.WriteDefaults));
                var part = copied + ((holds ? 1 : 0) - copied) * progress;
                var copy = holds ? layer.SnapshotMix[k] + (to - layer.SnapshotMix[k]) * progress : layer.SnapshotMix[k];
                var shown = below + part * (copy - below);
                layer.Mixed = true;
                layer.Out[k] = shown;
                layer.OutWritten[k] = true;
                layer.Share[k] = part;
                layer.Mix[k] = copy;
                Cover(layer, k, weight);
                if (isParameter[t])
                    layer.Own[k] = layer.Progress > 0 && next.Motion < 0 && !next.WriteDefaults ? rest[t] + (to - rest[t]) * progress : shown;
                Write(layer, t, shown, weight);
                return;
            }
            var has = Sides(layer, k, out var value, out var b, out var share);
            var a = value;
            if (layer.Transitioning)
            {
                var progress = layer.Blend;
                // Unity takes an object reference only from the motions that
                // write it, the rest of Write Defaults not counting: when one
                // side's motion alone writes a stepped target and the other
                // side is a Write Defaults motion, the writing side shows while
                // it has any weight (measured in
                // AvatarAnimatorCrossCheckTests.TransformAndMaterialSlotMatchUnity;
                // an empty state or one without Write Defaults is not measured).
                var writesA = Writes(sideA, layer, layer.State, t);
                var writesB = Writes(sideB, layer, layer.Next, t);
                if (stepped[t] && !layer.Frozen && writesA != writesB && RestsByDefault(layer, writesA ? layer.Next : layer.State))
                    value = writesB ? (progress > 0 ? b : value) : (progress < 1 ? value : b);
                else value = Blend(t, value, b, progress);
            }
            Keep(layer, k, value, a, b, has, share);
            Cover(layer, k, weight);
            // M11: moving into an empty state without Write Defaults, a
            // parameter's own value takes the rest where the source had it:
            // it starts from the layer's last value and nears the rest.
            if (isParameter[t])
                layer.Own[k] = layer.Transitioning && layer.Progress > 0 && states[layer.Next].Motion < 0 && !states[layer.Next].WriteDefaults
                    ? rest[t] + (b - rest[t]) * Math.Min(1, layer.Progress) : layer.Out[k];
            if (has) Write(layer, t, value, weight);
        }

        // What the layer's state gives Animated[k], other than a muscle, and
        // mid-transition what the state it moves to gives it (b); how much of
        // the blend holds a value of the target (share, M5); whether the layer
        // has a value of the target.
        bool Sides(LayerRun layer, int k, out double value, out double b, out double share)
        {
            var states = layer.Layer.States;
            var t = layer.Animated[k];
            // What the layers below leave: this frame's value, else the last frame's.
            var through = Wrote(t) ? values[t] : previous[t];
            // Mid-transition the layer holds a target either side's motion writes.
            var bound = layer.Transitioning && layer.Progress > 0 && (sideB.Stamp[t] == sideB.Current
                || (layer.Frozen ? layer.SnapshotWritten[k] : sideA.Stamp[t] == sideA.Current));
            bool has;
            b = 0;
            if (layer.Frozen)
            {
                value = layer.Snapshot[k];
                has = layer.SnapshotWritten[k];
                if (!has) value = through;
                share = layer.Share != null ? layer.SnapshotShare[k] : 1;
            }
            else
            {
                has = SideValue(sideA, layer, layer.State, t, k, through, bound, out value);
                share = layer.SourceHolds ? 1 : 0;
            }
            if (!layer.Transitioning) return has;
            var hasB = SideValue(sideB, layer, layer.Next, t, k, through, bound, out b);
            share += ((layer.NextHolds ? 1 : 0) - share) * Math.Min(1, layer.Progress);
            // M6: an empty source without Write Defaults holds the layer's
            // values from when the transition started. That is an Animator
            // playing the controller itself; stacked (M15), such a source gives
            // what SideValue did, the layer's own value of the frame before (the
            // controller's, where the layer has none), so the blend nears the
            // destination frame by frame (the coverKeptNone cases). A parameter
            // holds the value either way (the parameterHoldStacked case).
            if ((own == null || isParameter[t]) && !layer.Frozen && states[layer.State].Motion < 0 && !states[layer.State].WriteDefaults) value = layer.Held[k];
            // M11: a parameter's own value nears the rest by the progress (OutputChannel).
            if (value != b || (isParameter[t] && b != rest[t] && states[layer.Next].Motion < 0 && !states[layer.Next].WriteDefaults))
                layer.Mixed = true;
            return has | hasB;
        }

        // Keeps the layer's own value of Animated[k]: value, the blend of a, its
        // state's, and mid-transition b, the one of the state it moves to. For a
        // still copy to come (M5), also how much of the blend holds a value and
        // the value of the sides that hold one alone (the other side gave what
        // lies below).
        void Keep(LayerRun layer, int k, double value, double a, double b, bool has, double share)
        {
            if (has || layer.Transitioning)
            {
                layer.Out[k] = value;
                layer.OutWritten[k] = has;
            }
            if (layer.Share == null) return;
            var t = layer.Animated[k];
            layer.Share[k] = share;
            var mix = layer.Transitioning && layer.SourceHolds && layer.NextHolds ? value
                : layer.SourceHolds ? a : layer.Transitioning && layer.NextHolds ? b : rest[t];
            // A side without weight yet is not in the blend: the rest (measured in stillCopyNoneToShape).
            layer.Mix[k] = share > 0 ? mix : rest[t];
        }

        // M5 for a turn (M18): a still copy that holds the turn by a part of its
        // weight only (Partial, for its four channels). The copy nears the
        // destination's turn where that holds one, and the layer shows it over
        // what lies below by the part of the blend that holds a value, both as
        // turns blend (measured in the stillCopy...Turn cases; what holds a value
        // is decided as for any target, in OutputChannel). Leaves the turn in turnA. False,
        // with nothing kept, when the channels differ in how much of them the
        // copy holds or in whether the destination holds them.
        bool PartialTurn(LayerRun layer, int[] keys, double weight)
        {
            var animated = layer.Animated;
            var next = layer.Layer.States[layer.Next];
            var progress = Math.Min(1, layer.Progress);
            var copied = layer.SnapshotShare[keys[0]];
            var held = false;
            for (var c = 0; c < 4; c++)
            {
                var k = keys[c];
                var t = animated[k];
                if (layer.SnapshotShare[k] != copied) return false;
                var through = Wrote(t) ? values[t] : previous[t];
                var writes = Writes(sideB, layer, layer.Next, t);
                var hasB = SideValue(sideB, layer, layer.Next, t, k, through, layer.Progress > 0 && (writes || copied > 0), out turnA[c]);
                var holds = hasB && (writes || (next.Motion >= 0 && sideB.Total > 0 ? next.WriteDefaults && copied > 0 : !next.WriteDefaults));
                if (c > 0 && holds != held) return false;
                held = holds;
                turnFrom[c] = layer.SnapshotMix[k];
                turnB[c] = Wrote(t) ? values[t] : rest[t];
            }
            var part = copied + ((held ? 1 : 0) - copied) * progress;
            Unit(turnFrom);
            if (held)
            {
                Unit(turnA);
                var side = turnFrom[0] * turnA[0] + turnFrom[1] * turnA[1] + turnFrom[2] * turnA[2] + turnFrom[3] * turnA[3] < 0 ? -1 : 1;
                for (var c = 0; c < 4; c++) turnFrom[c] += (side * turnA[c] - turnFrom[c]) * progress;
                Unit(turnFrom);
            }
            var over = turnB[0] * turnFrom[0] + turnB[1] * turnFrom[1] + turnB[2] * turnFrom[2] + turnB[3] * turnFrom[3] < 0 ? -1 : 1;
            for (var c = 0; c < 4; c++) turnA[c] = turnB[c] + part * (over * turnFrom[c] - turnB[c]);
            Unit(turnA);
            layer.Mixed = true;
            for (var c = 0; c < 4; c++)
            {
                var k = keys[c];
                layer.Out[k] = turnA[c];
                layer.OutWritten[k] = true;
                layer.Share[k] = part;
                layer.Mix[k] = turnFrom[c];
                turnHas[c] = true;
                Cover(layer, k, weight);
            }
            return true;
        }

        // M18: a turn, keys its four indexes in Animated.
        void OutputTurn(LayerRun layer, int[] keys, double weight)
        {
            var animated = layer.Animated;
            var partial = 0;
            for (var c = 0; c < 4; c++)
                if (Partial(layer, keys[c])) partial++;
            var has = partial == 4 && PartialTurn(layer, keys, weight);
            if (partial > 0 && !has)
            {
                // The channels differ in what holds a value of them: one at a time.
                for (var c = 0; c < 4; c++) OutputChannel(layer, keys[c], weight);
                return;
            }
            if (partial == 0)
            {
                for (var c = 0; c < 4; c++) has |= turnHas[c] = Sides(layer, keys[c], out turnA[c], out turnB[c], out turnShare[c]);
                Unit(turnA);
                for (var c = 0; c < 4; c++) turnFrom[c] = turnA[c];
                if (layer.Transitioning)
                {
                    Unit(turnB);
                    // M17: the base layer shows whole a side that alone holds a value (Blend).
                    var progress = layer.Blend;
                    // A destination that equals the source leaves it as it is, whatever the progress (Settles).
                    var side = turnA[0] * turnB[0] + turnA[1] * turnB[1] + turnA[2] * turnB[2] + turnA[3] * turnB[3] < 0 ? -1 : 1;
                    for (var c = 0; c < 4; c++) turnA[c] += (side * turnB[c] - turnA[c]) * progress;
                    Unit(turnA);
                }
                for (var c = 0; c < 4; c++)
                {
                    Keep(layer, keys[c], turnA[c], turnFrom[c], turnB[c], turnHas[c], turnShare[c]);
                    Cover(layer, keys[c], weight);
                }
            }
            if (!has) return;
            if (weight < 1)
            {
                // M7, whole: over the layers below, or over the rest when none wrote it.
                double dot = 0;
                for (var c = 0; c < 4; c++)
                {
                    var t = animated[keys[c]];
                    turnB[c] = Wrote(t) ? values[t] : rest[t];
                    dot += turnB[c] * turnA[c];
                }
                var side = dot < 0 ? -1 : 1;
                for (var c = 0; c < 4; c++) turnA[c] = turnB[c] + (side * turnA[c] - turnB[c]) * Math.Max(0, weight);
                Unit(turnA);
            }
            for (var c = 0; c < 4; c++)
                if (turnHas[c]) Set(layer, animated[keys[c]], turnA[c]);
        }

        // M6: a layer poses whole or not at all. One that does not poses
        // writes no muscle and has no value of one; one that does writes
        // every muscle it animates, each side giving its value or the rest.
        void OutputMuscle(LayerRun layer, int k, double weight)
        {
            var t = layer.Animated[k];
            if (!layer.Poses)
            {
                layer.OutWritten[k] = false;
                if (layer.Mix != null) layer.Mix[k] = rest[t];
                return;
            }
            double value, mix;
            // M5: the still copy of an interrupted blend nears the destination's value where
            // that holds a pose, and the layer writes it by how much of the blend holds one.
            if (layer.Frozen && layer.Mix != null)
            {
                mix = layer.SnapshotMix[k];
                if (layer.NextHolds) mix += (SideMuscle(sideB, layer, layer.Next, t, k, false) - mix) * Math.Min(1, layer.Progress);
                value = rest[t] + layer.Pose * (mix - rest[t]);
                layer.Mixed = true;
            }
            else
            {
                // The base layer's still copy: the rest where it holds none.
                value = !layer.Frozen ? SideMuscle(sideA, layer, layer.State, t, k, layer.Transitioning)
                    : layer.SnapshotWritten[k] ? layer.Snapshot[k] : rest[t];
                // The pose of the sides that hold one alone (the other side gave the rest).
                mix = layer.SourceHolds ? value : rest[t];
                if (layer.Transitioning)
                {
                    var b = SideMuscle(sideB, layer, layer.Next, t, k, false);
                    if (value != b) layer.Mixed = true;
                    value = Blend(t, value, b, layer.Blend);
                    if (layer.NextHolds) mix = layer.SourceHolds ? value : b;
                }
            }
            if (layer.Mix != null) layer.Mix[k] = layer.Pose > 0 ? mix : rest[t];
            layer.Out[k] = value;
            layer.OutWritten[k] = true;
            Write(layer, t, value, weight);
        }

        // One side's value of a muscle in a layer that poses: what its motion
        // writes; the rest where the motion does not write it, and in a state
        // without a motion with Write Defaults; without both, the layer's own
        // last value (held from the start of a transition out of the state),
        // the rest when it has none.
        double SideMuscle(Side side, LayerRun layer, int state, int t, int k, bool leaving)
        {
            var s = layer.Layer.States[state];
            if (s.Motion >= 0 && side.Stamp[t] == side.Current) return side.Value[t];
            if ((s.Motion >= 0 && side.Total > 0) || s.WriteDefaults) return rest[t];
            if (leaving && s.Motion < 0) return layer.Held[k];
            return layer.OutWritten[k] ? layer.Out[k] : rest[t];
        }

        // Whether a state poses: its motion when a clip with weight writes a
        // muscle; without a motion (or with none of any weight), a state
        // without Write Defaults, which holds the layer's own values.
        static bool Poses(Side side, AvatarAnimatorData.State s) => s.Motion >= 0 && side.Total > 0 ? side.Muscles : !s.WriteDefaults;

        // M5: whether a side of a blend holds values of its own (1) or none (0): a state
        // without a motion (or with one of no weight) with Write Defaults leaves every
        // target to what lies below.
        static double Holds(Side side, AvatarAnimatorData.State s) => s.WriteDefaults && (s.Motion < 0 || side.Total <= 0) ? 0 : 1;

        // M7: over the layers below, or over the rest when none of them wrote it.
        void Write(LayerRun layer, int t, double value, double weight)
        {
            var below = Wrote(t) ? values[t] : rest[t];
            Set(layer, t, weight >= 1 ? value : Blend(t, below, value, Math.Max(0, weight)));
        }

        void Set(LayerRun layer, int t, double value)
        {
            values[t] = value;
            written[t] = true;
            logLayer[logCount] = layer.Index;
            logValue[logCount] = values[t];
            logEarlier[logCount] = logHead[t];
            logHead[t] = logCount++;
        }

        static bool Writes(Side side, LayerRun layer, int state, int t) => layer.Layer.States[state].Motion >= 0 && side.Stamp[t] == side.Current;

        // Whether a transition of the layer may be interrupted (M5), which leaves a still copy.
        static bool Interruptible(AvatarAnimatorData.Layer layer)
        {
            foreach (var state in layer.States)
                foreach (var transition in state.Transitions)
                    if (transition.InterruptionSource != "none") return true;
            foreach (var machine in layer.Machines)
                foreach (var transition in machine.AnyStateTransitions)
                    if (transition.InterruptionSource != "none") return true;
            return false;
        }

        static bool RestsByDefault(LayerRun layer, int state) => layer.Layer.States[state].Motion >= 0 && layer.Layer.States[state].WriteDefaults;

        // From a toward b by weight w; a stepped target takes b only past
        // half, where b has more weight than a (measured in Unity for a
        // transition whose two sides both write it, not for a layer weight).
        double Blend(int t, double a, double b, double w) => stepped[t] ? (w > 0.5 ? b : a) : a + (b - a) * w;

        // M6: one side's value of a target its motion does not write, a
        // muscle apart (OutputMuscle). With Write Defaults: what the layers
        // below leave, or the rest when none wrote it. Without, a motion
        // passes the layers below through, and a state without a motion gives
        // the layer's own last value: a layer resting there keeps applying it,
        // one moving there blends toward it frame by frame.
        bool SideValue(Side side, LayerRun layer, int state, int t, int k, double through, bool bound, out double value)
        {
            var s = layer.Layer.States[state];
            if (s.Motion >= 0 && side.Stamp[t] == side.Current)
            {
                value = side.Value[t];
                return true;
            }
            if (s.Motion >= 0 && side.Total > 0)
            {
                // With Write Defaults, one side of a transition whose other
                // side writes the target gives the rest; otherwise the layers
                // below keep the target, and with Write Defaults it is the
                // rest when none of them wrote it.
                value = s.WriteDefaults && (bound || !Wrote(t)) ? rest[t] : through;
                return true;
            }
            if (!s.WriteDefaults)
            {
                // A layer that never wrote the target has no value of its own.
                value = layer.OutWritten[k] ? (isParameter[t] ? layer.Own[k] : layer.Out[k]) : through;
                return layer.OutWritten[k];
            }
            // Write Defaults: the layers below, or the rest when none wrote it.
            value = Wrote(t) ? values[t] : rest[t];
            return true;
        }
    }
}
