using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using VRVlog.AvatarAnimator;
using VRVlog.Expressions;

namespace VRVlog.AvatarAnimator.Comparison
{
    // The cases AvatarAnimatorEvaluator is compared with Unity's Animator on.
    // This file has no Unity reference: AvatarAnimatorEvaluatorComparisonTests
    // plays every case in Unity and records Unity's values frame by frame, and
    // Tools/run-avatar-animator-evaluator-tests.ps1 replays those recordings
    // (Tools/Fixtures/AvatarAnimator) against the evaluator without Unity.
    public static class AvatarAnimatorComparison
    {
        public const double ValueTolerance = 1e-4;
        // Unity's muscles are read back from the bones (HumanPoseHandler) in floats.
        public const double MuscleTolerance = 1e-3;

        public sealed class Case
        {
            public string Name;
            public double Seconds;
            public readonly AvatarAnimatorData Data = new AvatarAnimatorData();
            // Parameter values set before the first frame that starts at or after Time.
            public readonly List<(double Time, int Parameter, double Value)> Inputs = new List<(double, int, double)>();
            // Layer weights set (Animator.SetLayerWeight) before the first frame that starts at or after Time.
            public readonly List<(double Time, int Layer, double Weight)> LayerWeights = new List<(double, int, double)>();
            // Targets Unity plays as GameObject.activeSelf; the others are a
            // float (Transform.localPosition.x) so blends compare exactly. A
            // morph target is a SkinnedMeshRenderer's blend shape, and a
            // muscle target a muscle of a humanoid rig, which Unity reads
            // back with HumanPoseHandler.
            public readonly HashSet<int> ActiveTargets = new HashSet<int>();
            public bool Humanoid => Data.Targets.Any(t => t.Property == "muscle");
        }

        // The x target of the turn a quaternion rotation target is of (a
        // case's turn is four targets in a row: x, y, z and w of one node,
        // which Unity plays as that Transform's localRotation), or -1.
        public static int Turn(AvatarAnimatorData data, int t)
        {
            var target = data.Targets[t];
            return target.Property == "rotation" && !target.Euler ? t - Array.IndexOf(AvatarAnimatorData.QuaternionChannels, target.Channel) : -1;
        }

        // Unity's Quaternion.Euler: x, y, z and w of the turn by the angles in degrees,
        // as the floats Unity keeps. The last digits of a sine differ between
        // platforms, and a recording is replayed only against the very data it
        // was made from, so the case's data must not hold them.
        public static double[] Quaternion(double x, double y, double z)
        {
            double Half(double degrees) => degrees * Math.PI / 360;
            double sx = Math.Sin(Half(x)), cx = Math.Cos(Half(x)), sy = Math.Sin(Half(y)), cy = Math.Cos(Half(y)), sz = Math.Sin(Half(z)), cz = Math.Cos(Half(z));
            return Array.ConvertAll(new[] { sx * cy * cz + cx * sy * sz, cx * sy * cz - sx * cy * sz, cx * cy * sz - sx * sy * cz, cx * cy * cz + sx * sy * sz }, v => (double)(float)v);
        }

        public static readonly string[] Timings = { "60", "30", "jitter" };

        // The deltaTime of each frame, Seconds long in all.
        public static double[] Steps(Case c, string timing)
        {
            var steps = new List<double>();
            uint seed = 12345;
            var total = 0.0;
            while (total < c.Seconds - 1e-9)
            {
                double dt;
                if (timing == "60") dt = 1.0 / 60;
                else if (timing == "30") dt = 1.0 / 30;
                else
                {
                    seed = seed * 1664525 + 1013904223;
                    dt = 1.0 / 90 + (1.0 / 20 - 1.0 / 90) * (seed >> 8) / (double)(1 << 24);
                }
                // Unity takes deltaTime as a float.
                dt = (float)dt;
                steps.Add(dt);
                total += dt;
            }
            return steps.ToArray();
        }

        // The inputs to set before each frame.
        public static List<(int Parameter, double Value)>[] Inputs(Case c, double[] steps) => PerFrame(c.Inputs, steps);

        // The layer weights to set before each frame.
        public static List<(int Layer, double Weight)>[] LayerWeights(Case c, double[] steps) => PerFrame(c.LayerWeights, steps);

        static List<(int, double)>[] PerFrame(List<(double Time, int Index, double Value)> timed, double[] steps)
        {
            var result = new List<(int, double)>[steps.Length];
            var start = 0.0;
            var next = 0;
            var ordered = timed.OrderBy(input => input.Time).ToList();
            for (var i = 0; i < steps.Length; i++)
            {
                result[i] = new List<(int, double)>();
                while (next < ordered.Count && ordered[next].Time <= start + 1e-9)
                {
                    result[i].Add((ordered[next].Index, ordered[next].Value));
                    next++;
                }
                start += steps[i];
            }
            return result;
        }

        // The evaluator's values and parameters after each frame, in the
        // shape Unity's recording has. With a host pose (HostPose), a muscle
        // is what the host shows with its pose under the controllers:
        // Values + (host - rest) * HostShare.
        public static void Play(Case c, string timing, out double[][] values, out double[][] parameters, double[] host = null)
        {
            var data = AvatarAnimatorData.Read(AvatarAnimatorData.Write(c.Data));
            var evaluator = new AvatarAnimatorEvaluator(data, () => 0);
            var steps = Steps(c, timing);
            var inputs = Inputs(c, steps);
            var weights = LayerWeights(c, steps);
            values = new double[steps.Length][];
            parameters = new double[steps.Length][];
            for (var i = 0; i < steps.Length; i++)
            {
                foreach (var (parameter, value) in inputs[i]) evaluator.Set(parameter, value);
                foreach (var (layer, weight) in weights[i]) evaluator.SetLayerWeight(layer, weight);
                evaluator.Advance(steps[i]);
                values[i] = new double[data.Targets.Count];
                for (var t = 0; t < values[i].Length; t++)
                    values[i][t] = c.ActiveTargets.Contains(t) ? (AvatarAnimatorEvaluator.Active(evaluator.Values[t]) ? 1 : 0)
                        : host != null && data.Targets[t].Property == "muscle" ? evaluator.Values[t] + (host[t] - data.Targets[t].Rest) * evaluator.HostShare[t]
                        : evaluator.Values[t];
                parameters[i] = new double[data.Parameters.Count];
                for (var p = 0; p < parameters[i].Length; p++) parameters[i][p] = evaluator.Get(p);
            }
        }

        // Null when the evaluator plays what Unity recorded; otherwise the first
        // difference and how many values differ.
        public static string Mismatch(Case c, string timing, double[][] unityValues, double[][] unityParameters, double[] host = null)
        {
            Play(c, timing, out var values, out var parameters, host);
            if (values.Length != unityValues.Length) return "frame count " + values.Length + " against Unity's " + unityValues.Length;
            string first = null;
            var differences = 0;
            var steps = Steps(c, timing);
            var time = 0.0;
            for (var i = 0; i < values.Length; i++)
            {
                time += steps[i];
                // A turn as a Transform takes it: of length 1, and on the side
                // of Unity's quaternion, as q and -q are one rotation.
                for (var t = 0; t < values[i].Length; t++)
                {
                    if (Turn(c.Data, t) != t) continue;
                    double length = 0, dot = 0;
                    for (var k = 0; k < 4; k++)
                    {
                        length += values[i][t + k] * values[i][t + k];
                        dot += values[i][t + k] * unityValues[i][t + k];
                    }
                    if (length == 0) continue;
                    // The evaluator gives a turn at length 1 (M18): another length is a difference.
                    if (!(Math.Abs(Math.Sqrt(length) - 1) <= ValueTolerance))
                    {
                        differences++;
                        first = first ?? string.Format(CultureInfo.InvariantCulture, "frame {0} (t={1:0.####}) target {2}: the evaluator's turn has length {3:R}", i, time, t, Math.Sqrt(length));
                    }
                    for (var k = 0; k < 4; k++) values[i][t + k] *= (dot < 0 ? -1 : 1) / Math.Sqrt(length);
                }
                for (var t = 0; t < values[i].Length; t++)
                    if (!(Math.Abs(values[i][t] - unityValues[i][t]) <= (c.Data.Targets[t].Property == "muscle" ? MuscleTolerance : ValueTolerance)))
                    {
                        differences++;
                        first = first ?? string.Format(CultureInfo.InvariantCulture, "frame {0} (t={1:0.####}) target {2}: evaluator {3:R}, Unity {4:R}", i, time, t, values[i][t], unityValues[i][t]);
                    }
                for (var p = 0; p < parameters[i].Length; p++)
                    if (!(Math.Abs(parameters[i][p] - unityParameters[i][p]) <= ValueTolerance))
                    {
                        differences++;
                        first = first ?? string.Format(CultureInfo.InvariantCulture, "frame {0} (t={1:0.####}) parameter {2}: evaluator {3:R}, Unity {4:R}", i, time, c.Data.Parameters[p].Name, parameters[i][p], unityParameters[i][p]);
                    }
            }
            return first == null ? null : c.Name + "/" + timing + ": " + differences + " differences, first at " + first;
        }

        // A pose the host holds under the controllers, as VRChat's Base:
        // per muscle target a value away from its rest, each muscle its own.
        public static double[] HostPose(Case c)
        {
            var host = new double[c.Data.Targets.Count];
            var k = 0;
            for (var t = 0; t < host.Length; t++)
                if (c.Data.Targets[t].Property == "muscle") host[t] = c.Data.Targets[t].Rest + .15 + .1 * (k++ % 3);
            return host;
        }

        // A recording: the case's data, so a stale recording is found, and
        // Unity's values and parameters after each frame.
        public static string Recording(Case c, double[][] values, double[][] parameters)
        {
            var b = new StringBuilder();
            b.Append("{\"data\":");
            Serialize(AvatarAnimatorData.Write(c.Data), b);
            b.Append(",\"values\":");
            Serialize(values, b);
            b.Append(",\"parameters\":");
            Serialize(parameters, b);
            b.Append("}\n");
            return b.ToString();
        }

        public static string Serialize(object value) { var b = new StringBuilder(); Serialize(value, b); return b.ToString(); }

        static void Serialize(object value, StringBuilder b)
        {
            switch (value)
            {
                case null: b.Append("null"); break;
                case string s:
                    b.Append('"');
                    foreach (var ch in s)
                    {
                        if (ch == '"' || ch == '\\') b.Append('\\').Append(ch);
                        else if (ch < ' ') b.Append("\\u").Append(((int)ch).ToString("x4"));
                        else b.Append(ch);
                    }
                    b.Append('"');
                    break;
                case bool flag: b.Append(flag ? "true" : "false"); break;
                case IDictionary dictionary:
                    b.Append('{');
                    var firstEntry = true;
                    foreach (DictionaryEntry entry in dictionary)
                    {
                        if (!firstEntry) b.Append(',');
                        firstEntry = false;
                        Serialize((string)entry.Key, b);
                        b.Append(':');
                        Serialize(entry.Value, b);
                    }
                    b.Append('}');
                    break;
                case IEnumerable list:
                    b.Append('[');
                    var firstItem = true;
                    foreach (var item in list)
                    {
                        if (!firstItem) b.Append(',');
                        firstItem = false;
                        Serialize(item, b);
                    }
                    b.Append(']');
                    break;
                default: b.Append(Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture)); break;
            }
        }

        public static IEnumerable<Case> Cases()
        {
            yield return Toggle();
            yield return Fade();
            yield return ExitTime();
            yield return ExitTimeLoop();
            yield return Triggers();
            yield return AnyState();
            yield return Interruption();
            yield return AnyStateInterruption();
            yield return AnyStateInterruption("source");
            yield return AnyStateInterruption("source", ordered: true);
            yield return AnyStateInterruption("destination");
            yield return AnyStateRunning("anyStateRestart");
            yield return AnyStateRunning("anyStateOrdered");
            yield return AnyStateRunning("anyStateUnordered");
            yield return AnyStateRunning("anyStateBeforeDestination");
            yield return ExitTimeRestart(false);
            yield return ExitTimeRestart(true);
            yield return WriteDefaultsOff();
            yield return Layers();
            yield return Trees();
            yield return FreeformCartesian();
            yield return SimpleDirectional();
            yield return FreeformDirectional();
            yield return Machines();
            yield return StateOptions();
            yield return Chain();
            yield return Synced();
            yield return ActiveThreshold();
            yield return ToggleOverRamp();
            yield return LayersBack();
            yield return MixedWriteDefaults();
            yield return ParameterCurves();
            yield return ParameterHold();
            yield return ParameterHold(true);
            yield return ParameterPass();
            yield return LayerZero();
            yield return Hands();
            yield return MaskParts();
            yield return NodeMask();
            yield return GestureAction();
            yield return ActionMask();
            yield return ActionOverHands();
            yield return HumanoidNodeMask();
            yield return HandsOverEmpty("handsOverEmpty", true);
            yield return HandsOverEmpty("handsOverNoMotion", false);
            yield return HandsUnderThumb();
            yield return HandsUnderThumbHalf();
            yield return TreeFallback();
            yield return DirectFallback("");
            yield return DirectFallback("Off");
            yield return DirectFallback("Nested");
            yield return ZeroWeight("zeroWeight", true);
            yield return ZeroWeight("zeroWeightOff", false);
            yield return ZeroWeightMuscle();
            yield return ZeroWeightTransition();
            yield return FrozenMuscles();
            yield return FxHands("fxHandsEmpty", true, false);
            yield return FxHands("fxHandsEmptyDefaults", true, true);
            yield return FxHands("fxHandsNoMotionDefaults", false, true);
            yield return FxHandsInterrupted("fxHandsInterrupted", true, true);
            yield return FxHandsInterrupted("fxHandsInterruptedToEmpty", true, false);
            yield return FxHandsInterrupted("fxHandsInterruptedFromEmpty", false, true);
            yield return FxHandsInterrupted("fxHandsInterruptedEmpty", false, false);
            yield return FxHandsToNoMotion();
            yield return FxHandsTree("fxHandsTree", false);
            yield return FxHandsTree("fxHandsTreeDefaults", true);
            yield return FxHandsTreePoint();
            yield return FxHandsMaskedNoMotion();
            yield return FxHandsInterruptedFace();
            yield return FxHandsFace("fxHandsFace", false, false);
            yield return FxHandsFace("fxHandsFaceDefaults", false, true);
            yield return FxHandsFace("fxHandsFaceMasked", true, false);
            yield return FxHandsFace("fxHandsFaceMaskedDefaults", true, true);
            yield return FxHandsChange("fxHandsChange", true);
            yield return FxHandsChange("fxHandsChangeNoMotion", false);
            yield return FxHandsInterruptedFaceToEmpty();
            // The still copy of a blend with a state without a motion (see StillCopy).
            const string afterAFrame = ".3=1 .31=2";
            const string afterAFrameTo = "0>1:.31=1:source; 0>2:.29=2";
            const string midway = "0>2:.29=2; 0>1:.31=1:source:ordered";
            const string midwayAt = ".3=1 .45=2";
            yield return StillCopy("stillCopyNoneToClip", "N W W", afterAFrameTo, afterAFrame);
            yield return StillCopy("stillCopyNoneToNone", "N W N", afterAFrameTo, afterAFrame);
            yield return StillCopy("stillCopyNoneToEmpty", "N W E", afterAFrameTo, afterAFrame);
            yield return StillCopy("stillCopyNoneToFist", "N W X", afterAFrameTo, afterAFrame);
            yield return StillCopy("stillCopyNoneToShape", "N M M", afterAFrameTo, afterAFrame);
            yield return StillCopy("stillCopyNoneToActive", "N A A A", "0>1:.31=1:source; 0>3:.29=3", ".3=1 .31=3");
            yield return StillCopy("stillCopyNoneOverDefaults", "N W W", afterAFrameTo, afterAFrame, handDefaults: true);
            yield return StillCopy("stillCopyNoneAgain", "N W W", "0>1:.31=1:source; 1>0:.13=0; 0>2:.29=2", ".3=1 .4=9", 1);
            yield return StillCopy("stillCopyClipToClip", "N W W", midway, midwayAt);
            yield return StillCopy("stillCopyClipToNone", "N W N", midway, midwayAt);
            yield return StillCopy("stillCopyClipToEmpty", "N W E", midway, midwayAt);
            yield return StillCopy("stillCopyClipOverDefaults", "N W W", midway, midwayAt, handDefaults: true);
            yield return StillCopy("stillCopyShapeToShape", "N M M", midway, midwayAt);
            yield return StillCopy("stillCopyEmptyToClip", "N E W", midway, midwayAt);
            yield return StillCopy("stillCopyNoneNoneToClip", "N N W", midway, midwayAt);
            yield return StillCopy("stillCopyNoneNoneToNone", "N N N", midway, midwayAt);
            yield return StillCopy("stillCopyFromClipToClip", "W N W", midway, midwayAt);
            yield return StillCopy("stillCopyFromClipToNone", "W N N", midway, midwayAt);
            // It ends with the interrupting transition: a layer that played a clip that writes
            // fingers is not reproduced after it (see the decision record of 2026-12-29).
            yield return StillCopy("stillCopyFistToClip", "N X W", midway, midwayAt, .7);
            yield return StillCopy("stillCopyTwice", "N W W W", "0>3:.29=3; 0>2:.31=2:source:ordered; 0>1:.33=1:source:ordered", ".3=1 .4=2 .5=3");
            yield return StillCopy("stillCopyNoFist", "W W W", afterAFrameTo, afterAFrame, fist: false);
            yield return StillCopy("stillCopyNoFistNone", "N W W", afterAFrameTo, afterAFrame, fist: false);
            yield return StillCopy("stillCopyNoFistNoneToNone", "N W N", afterAFrameTo, afterAFrame, fist: false);
            yield return StillCopy("stillCopyNoFistRightHand", "W W W", afterAFrameTo, afterAFrame, fist: false, rightOnly: true);
            yield return StillCopyHand();
            yield return FxRestsWithoutDefaults();
            // A base layer's blend of a state without a motion and a clip (M17).
            yield return BaseLayerNone("baseLayerNone", false, false);
            yield return BaseLayerNone("baseLayerNoneBack", false, true);
            yield return BaseLayerNone("baseLayerNoneUnder", true, false);
            yield return BaseLayerNoneInterrupted("baseLayerNoneInterrupted", .31);
            yield return BaseLayerNoneInterrupted("baseLayerNoneInterruptedMidway", .45);
            yield return BaseLayerStacked("baseLayerFx", "fx", false, false);
            yield return BaseLayerStacked("baseLayerFxUnder", "fx", true, false);
            yield return BaseLayerStacked("baseLayerFxEmpty", "fx", false, false, empty: true);
            yield return BaseLayerStacked("baseLayerFxInterrupted", "fx", false, true);
            yield return BaseLayerStacked("baseLayerGesture", "gesture", false, false);
            yield return BaseLayerStacked("baseLayerGestureInterrupted", "gesture", false, true);
            yield return BaseLayerHand("baseLayerHand", null, false, false);
            yield return BaseLayerHand("baseLayerHandToPoint", "point", false, false);
            yield return BaseLayerHand("baseLayerHandToNone", "none", false, false);
            yield return BaseLayerHand("baseLayerHandMidwayToPoint", "point", false, true);
            yield return BaseLayerHand("baseLayerHandMidwayToNone", "none", false, true);
            yield return BaseLayerHand("baseLayerHandNoneToPoint", "point", true, false);
            yield return BaseLayerHand("baseLayerHandNoneToNone", "none", true, false);
            // A node's rotation under two controllers (see TurnStacked).
            foreach (var top in new[] { "unbound", "defaults", "kept", "none", "noneUpper", "writes" })
                foreach (var below in new[] { true, false })
                    foreach (var sweep in new[] { false, true })
                        yield return TurnStacked("turn" + (below ? "Over" : "Alone") + char.ToUpperInvariant(top[0]) + top.Substring(1) + (sweep ? "Sweep" : ""), below, top, sweep);
            yield return TurnStacked("turnOverWritesSweepHumanoid", true, "writes", true, humanoid: true);
            yield return TurnStacked("turnOverKeptHumanoid", true, "kept", false, humanoid: true);
            yield return TurnStackedThree("turnThreeUnbound", "unbound");
            yield return TurnStackedThree("turnThreeKept", "kept");
            yield return TurnStackedThree("turnThreeHalf", "half");
            // The weight a tree's children leave of a rotation (see TurnTree).
            yield return TurnTree("turnTreeFirst", "N T T", new[] { .4, .3, .3 }, new[] { .2, .5, .3 }, true, false);
            yield return TurnTree("turnTreeMiddle", "T N T", new[] { .3, .4, .3 }, new[] { .5, .2, .3 }, true, false);
            yield return TurnTree("turnTreeLast", "T T N", new[] { .3, .3, .4 }, new[] { .5, .3, .2 }, true, false);
            yield return TurnTree("turnTreeUnder", "T T", new[] { .3, .3 }, new[] { .2, .1 }, true, false);
            yield return TurnTree("turnTreeOver", "T T", new[] { .8, .6 }, new[] { 1, .5 }, true, false);
            yield return TurnTree("turnTreeThree", "T T T", new[] { .3, .3, .2 }, new[] { .1, .2, .3 }, true, false);
            yield return TurnTree("turnTreeFirstOff", "N T T", new[] { .4, .3, .3 }, new[] { .2, .5, .3 }, false, false);
            yield return TurnTree("turnTreeLastOff", "T T N", new[] { .3, .3, .4 }, new[] { .5, .3, .2 }, false, false);
            yield return TurnTree("turnTreeUnderOff", "T T", new[] { .3, .3 }, new[] { .2, .1 }, false, false);
            yield return TurnTree("turnTreeFirstLower", "N T T", new[] { .4, .3, .3 }, new[] { .2, .5, .3 }, true, true);
            yield return TurnTree("turnTreeUnderLower", "T T", new[] { .3, .3 }, new[] { .2, .1 }, true, true);
            yield return TurnTree("turnTreeFirstLowerOff", "N T T", new[] { .4, .35, .25 }, new[] { .2, .45, .35 }, false, true);
            yield return TurnTree("turnTreeUnderLowerOff", "T T", new[] { .3, .3 }, new[] { .2, .1 }, false, true);
            // The still copy of a blend that holds a rotation by a part of its weight.
            yield return StillCopy("stillCopyNoneToTurn", "N R R", afterAFrameTo, afterAFrame);
            yield return StillCopy("stillCopyTurnToTurn", "N R R", midway, midwayAt);
            yield return StillCopy("stillCopyTurnToNone", "N R N", midway, midwayAt);
            yield return StillCopy("stillCopyTurnToEmpty", "N R E", midway, midwayAt);
            yield return StillCopy("stillCopyTurnToClip", "N R W", midway, midwayAt);
            yield return StillCopy("stillCopyNoneNoneToTurn", "N N R", midway, midwayAt);
            yield return StillCopy("stillCopyFromTurnToTurn", "R N R", midway, midwayAt);
            yield return StillCopy("stillCopyFromTurnToNone", "R N N", midway, midwayAt);
            yield return StillCopy("stillCopyTurnTwice", "N R R R", "0>3:.29=3; 0>2:.31=2:source:ordered; 0>1:.33=1:source:ordered", ".3=1 .4=2 .5=3");
            yield return StillCopy("stillCopyTurnToTurnOverTurn", "N R R", midway, midwayAt, gestureTurns: true);
            yield return StillCopy("stillCopyTurnToNoneOverTurn", "N R N", midway, midwayAt, gestureTurns: true);
            yield return StillCopy("stillCopyNoneToTurnOverTurnDefaults", "N R R", afterAFrameTo, afterAFrame, handDefaults: true, gestureTurns: true);
            yield return StillCopy("stillCopyTurnToTurnOverTurnDefaults", "N R R", midway, midwayAt, handDefaults: true, gestureTurns: true);
            yield return StillCopy("stillCopyTurnToNoneOverTurnDefaults", "N R N", midway, midwayAt, handDefaults: true, gestureTurns: true);
            yield return StillCopy("stillCopyTurnToClipOverTurnDefaults", "N R W", midway, midwayAt, handDefaults: true, gestureTurns: true);
            yield return StillCopy("stillCopyNoneNoneToTurnOverTurnDefaults", "N N R", midway, midwayAt, handDefaults: true, gestureTurns: true);
            yield return StillCopy("stillCopyFromTurnToNoneOverTurnDefaults", "R N N", midway, midwayAt, handDefaults: true, gestureTurns: true);
            yield return BaseLayerTurn("baseLayerTurn", false, .9, 0);
            yield return BaseLayerTurn("baseLayerTurnUnder", true, .9, 0);
            yield return BaseLayerTurn("baseLayerTurnInterrupted", false, .31, 2);
            yield return BaseLayerTurn("baseLayerTurnInterruptedMidway", false, .45, 2);
            yield return BaseLayerTurn("baseLayerTurnUnderInterruptedMidway", true, .45, 2);
            // What a controller covers of the one below it, of a target it animates too (see CoverOwn).
            foreach (var top in new[] { "keptEmpty", "keptNone", "onThenOff", "offThenOn", "bothLeave", "treeZero", "upperZero", "upperHalf", "upperZeroKept", "upperHalfKept", "upperKept", "keptMasked",
                         "noneKeptOn", "copyKept", "copyDefaults", "copyKeptUpper", "copyDefaultsUpper" })
                yield return CoverOwn("cover" + char.ToUpperInvariant(top[0]) + top.Substring(1), top);
            yield return CoverOwn("coverKeptEmptySweep", "keptEmpty", true);
            yield return CoverOwn("coverUpperHalfKeptSweep", "upperHalfKept", true);
            yield return CoverLowerKept("coverLowerKept", false);
            yield return CoverLowerKept("coverLowerKeptNone", true);
            yield return CoverThree("coverThreeKept");
            yield return CoverOwn("keptNoneAlone", "keptNone", alone: true);
            yield return CoverOwn("noneKeptOnAlone", "noneKeptOn", alone: true);
            yield return CoverOwn("coverKeptNoneAgain", "keptNoneAgain");
            yield return CoverOwn("keptNoneAgainAlone", "keptNoneAgain", alone: true);
            // What a controller covers, of the controllers below it, of a target it does not animate (M19).
            foreach (var c in Covers()) yield return c;
        }

        public static Case Find(string name) => Cases().Single(c => c.Name == name);

        // M19: an FX over a Gesture that writes the first target (a position, a
        // BlendShape or whether an object is active), which the FX does not
        // animate; its clips write the second. A layer of the FX that keeps values
        // (a state without Write Defaults playing a motion, or one without a motion
        // entered from such a state) covers the first target with its rest, at any
        // weight over 0 and whole; one that does not leaves it as the Gesture wrote
        // it. A mask that leaves the transform out keeps the layer off it, the base
        // layer's the whole controller. The Action's weight mixes what it covers.
        static IEnumerable<Case> Covers()
        {
            int Five(Builder c, int o) => c.Constant(1, true, (o, 5));
            int Six(Builder c, int o) => c.Constant(1, true, (o, 6));
            int[] Only(Builder c, params int[] targets) => targets.Select(t => c.Case.Data.Targets[t].Node).ToArray();
            var none = new int[0];
            // The layer goes between a state that keeps values and another kind of state.
            foreach (var kind in new[] { "position", "morph" })
            {
                var k = kind == "morph" ? "Morph" : "";
                yield return Cover("coversOffToOn" + k, kind, (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, Six(c, o), true));
                yield return Cover("coversOffToNoneOff" + k, kind, (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, -1, false));
                yield return Cover("coversWeightHalf" + k, kind, (c, m, o, sw) => { c.Layer("Base"); c.State(c.Layer("Rest", .5), "Off", Five(c, o), false); });
                yield return Cover("coversActionBlend" + k, kind, (c, m, o, sw) => CoverControl(c, sw),
                    action: (c, m, o, sw) => c.State(c.Layer("Act"), "Off", Six(c, o), false));
            }
            yield return Cover("coversOnToOff", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Six(c, o), true, Five(c, o), false));
            yield return Cover("coversOffToNoneOn", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, -1, true));
            yield return Cover("coversNoneOnToOff", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, -1, true, Five(c, o), false));
            yield return Cover("coversOffToOff", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, Six(c, o), false));
            yield return Cover("coversOffToEmptyOn", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, c.Constant(1, true), true));
            yield return Cover("coversOffToOnSecond", "position", (c, m, o, sw) => { c.Layer("Base"); CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, Six(c, o), true); });
            yield return Cover("coversOffToOnMoving", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, Six(c, o), true), moving: true);
            yield return Cover("coversOffToOffMoving", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, Six(c, o), false), moving: true);
            yield return Cover("coversBothOff", "position", (c, m, o, sw) => c.State(c.Layer("Rest"), "Off", Five(c, o), false), gestureOff: true, moving: true);
            yield return Cover("coversTree", "position", (c, m, o, sw) =>
                c.State(c.Layer("Rest"), "Off", c.Tree("1d", c.Parameter("Blend", "float", .5), (Five(c, o), 0, 1), (Six(c, o), 1, 1)), false));
            // The weight of the layer that keeps values.
            yield return Cover("coversWeightZero", "position", (c, m, o, sw) => { c.Layer("Base"); c.State(c.Layer("Rest", 0), "Off", Five(c, o), false); });
            yield return Cover("coversWeightChange", "position", (c, m, o, sw) =>
            {
                c.Layer("Base");
                c.State(c.Layer("Rest"), "Off", Five(c, o), false);
                c.Weight(.5, 1, .5).Weight(1.0, 1, 0).Weight(1.3, 1, .25);
            });
            yield return Cover("coversHalfUnderOn", "position", (c, m, o, sw) =>
            {
                c.Layer("Base");
                c.State(c.Layer("Rest", .5), "Off", Five(c, o), false);
                c.State(c.Layer("On"), "On", Six(c, o), true);
            });
            // Masks: the layer's own, the base layer's, and what no mask leaves out.
            yield return Cover("coversSecondMasked", "position", (c, m, o, sw) => { c.Layer("Base"); c.State(c.Layer("Rest", mask: Mask(none, Only(c, o))), "Off", Five(c, o), false); });
            yield return Cover("coversBaseMasked", "position", (c, m, o, sw) => { c.Layer("Base", mask: Mask(none, Only(c, o))); c.State(c.Layer("Rest"), "Off", Five(c, o), false); });
            yield return Cover("coversBaseMaskedOnState", "position", (c, m, o, sw) =>
            {
                c.State(c.Layer("Base", mask: Mask(none, Only(c, o))), "On", Six(c, o), true);
                c.State(c.Layer("Rest"), "Off", Five(c, o), false);
            });
            yield return Cover("coversFirstMaskedSecondOff", "position", (c, m, o, sw) =>
            {
                c.State(c.Layer("Rest", mask: Mask(none, Only(c, o))), "Off", Five(c, o), false);
                c.State(c.Layer("Rest2"), "Off", c.Constant(1, true), false);
            });
            yield return Cover("coversSecondMaskedThirdOff", "position", (c, m, o, sw) =>
            {
                c.Layer("Base");
                c.State(c.Layer("Rest", mask: Mask(none, Only(c, o))), "Off", Five(c, o), false);
                c.State(c.Layer("Rest2"), "Off", c.Constant(1, true), false);
            });
            yield return Cover("coversBaseMaskedAll", "position", (c, m, o, sw) => { c.Layer("Base", mask: Mask(none, none)); c.State(c.Layer("Rest"), "Off", Five(c, o), false); });
            yield return Cover("coversMaskIncludes", "position", (c, m, o, sw) => c.State(c.Layer("Rest", mask: Mask(none, Only(c, m, o))), "Off", Five(c, o), false));
            yield return Cover("coversFirstMasked", "position", (c, m, o, sw) => c.State(c.Layer("Rest", mask: Mask(none, Only(c, o))), "Off", Five(c, o), false));
            yield return Cover("coversFirstMaskedMorph", "morph", (c, m, o, sw) => c.State(c.Layer("Rest", mask: Mask(none, Only(c, o))), "Off", Five(c, o), false));
            yield return Cover("coversPartsOnlyMask", "position", (c, m, o, sw) => c.State(c.Layer("Rest", mask: Mask(new[] { 7 })), "Off", Five(c, o), false));
            // Whether an object is active.
            yield return Cover("coversActive", "active", (c, m, o, sw) => c.State(c.Layer("Rest"), "Off", Five(c, o), false));
            yield return Cover("coversActiveOn", "active", (c, m, o, sw) => c.State(c.Layer("Rest"), "On", Five(c, o), true));
            yield return Cover("coversActiveMasked", "active", (c, m, o, sw) => c.State(c.Layer("Rest", mask: Mask(none, Only(c, o))), "Off", Five(c, o), false));
            // The FX animates the first target too, in a state it is not in: M15 as before.
            yield return Cover("coversOwnSameLayer", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, c.Constant(1, true, (m, 7)), false));
            yield return Cover("coversOwnOtherLayer", "position", (c, m, o, sw) =>
            {
                c.State(c.Layer("Rest"), "Off", Five(c, o), false);
                CoverTwo(c, c.Layer("Writer"), sw, -1, true, c.Constant(1, true, (m, 7)), true);
            });
            // The Action between them, blended in by the FX, and the FX over the Action.
            yield return Cover("coversActionZero", "position", (c, m, o, sw) => c.State(c.Layer("Rest"), "On", Five(c, o), true),
                action: (c, m, o, sw) => c.State(c.Layer("Act"), "Off", Six(c, o), false));
            yield return Cover("coversActionBlendOn", "position", (c, m, o, sw) => CoverControl(c, sw),
                action: (c, m, o, sw) => c.State(c.Layer("Act"), "On", Six(c, o), true));
            yield return Cover("coversFxOverAction", "position", (c, m, o, sw) => { CoverControl(c, sw); c.State(c.Layer("Rest"), "Off", Five(c, o), false); },
                action: (c, m, o, sw) => c.State(c.Layer("Act"), "On", c.Constant(1, true, (m, 8)), true));
            yield return Cover("coversFxOnOverAction", "position", (c, m, o, sw) => { CoverControl(c, sw); c.State(c.Layer("Rest"), "On", Five(c, o), true); },
                action: (c, m, o, sw) => c.State(c.Layer("Act"), "On", c.Constant(1, true, (m, 8)), true));
            // What the layer holds of its own in a state without a motion or Write Defaults.
            yield return Cover("coversOnToNoneOff", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), true, -1, false));
            yield return Cover("coversNoneOnToNoneOff", "position", (c, m, o, sw) => CoverTwo(c, c.Layer("Rest"), sw, -1, true, -1, false));
            yield return Cover("coversOnToNoneOffSecond", "position", (c, m, o, sw) => { c.Layer("Base"); CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), true, -1, false); });
            yield return Cover("coversNoneOnToOffSecond", "position", (c, m, o, sw) => { c.Layer("Base"); CoverTwo(c, c.Layer("Rest"), sw, -1, true, Five(c, o), false); });
            yield return Cover("coversOffToNoneOnSecond", "position", (c, m, o, sw) => { c.Layer("Base"); CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, -1, true); });
            yield return Cover("coversOffToNoneOffSecond", "position", (c, m, o, sw) => { c.Layer("Base"); CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, -1, false); });
            yield return Cover("coversWeightZeroNoneOff", "position", (c, m, o, sw) =>
            {
                c.Layer("Base");
                CoverTwo(c, c.Layer("Rest"), sw, Five(c, o), false, -1, false);
                c.Weight(.9, 1, 0).Weight(1.0, 1, 1);
            }, back: false);
            // A transition interrupted from its source a moment in, or from its
            // destination; the three states are with Write Defaults (on), without
            // (off), or without a motion (none).
            foreach (var (shape, second, destination) in new[]
            {
                ("off on on", false, false), ("on off on", false, false), ("on on off", false, false), ("off off on", false, false),
                ("on none off", false, false), ("off none on", false, false), ("on off on", true, false), ("on none off", true, false),
                ("off on on", false, true), ("on off on", false, true), ("on on off", false, true), ("off on none", false, true),
                ("none off on", false, true), ("none off none", false, true), ("on off on", true, true),
            })
            {
                var kinds = shape.Split(' ');
                var name = "coversInterrupted" + (destination ? "Later" : "") + string.Concat(kinds.Select(kind => char.ToUpperInvariant(kind[0]) + kind.Substring(1))) + (second ? "Second" : "");
                yield return Cover(name, "position", (c, m, o, sw) =>
                {
                    if (second) c.Layer("Base");
                    var layer = c.Layer("Rest");
                    var states = kinds.Select((kind, i) => c.State(layer, "S" + i + kind, kind == "none" ? -1 : c.Constant(1, true, (o, 5 + i)), kind != "off")).ToArray();
                    var first = To(states[1], duration: .3).When(sw, "equals", 1);
                    first.InterruptionSource = destination ? "destination" : "source";
                    layer.States[states[0]].Transitions.Add(first);
                    layer.States[states[destination ? 1 : 0]].Transitions.Add(To(states[2], duration: .3).When(sw, "equals", 2));
                    layer.States[states[2]].Transitions.Add(To(states[0], duration: .3).When(sw, "equals", 0));
                }, steps: true, interrupt: true);
            }
            // A synced layer keeps values as its states say, with its own motions.
            foreach (var (name, off, motion) in new[] { ("coversSynced", true, true), ("coversSyncedSourceNone", true, false), ("coversSyncedOn", false, true) })
                yield return Cover(name, "position", (c, m, o, sw) =>
                {
                    var source = c.Layer("Source");
                    CoverTwo(c, source, sw, motion ? Five(c, o) : -1, !off, motion ? Six(c, o) : -1, !off);
                    var synced = c.Layer("Synced");
                    synced.SyncedLayer = 0;
                    synced.Machines[0].Name = source.Machines[0].Name;
                    c.State(synced, source.States[0].Name, c.Constant(1, true, (o, 7)), !off);
                    c.State(synced, source.States[1].Name, -1, !off);
                    synced.Machines[0].DefaultState = source.Machines[0].DefaultState;
                });
        }

        // Two states, to the second while Sw is 1 and back at 0, over 0.3 s.
        static void CoverTwo(Builder c, AvatarAnimatorData.Layer layer, int sw, int motionA, bool defaultsA, int motionB, bool defaultsB)
        {
            var a = c.State(layer, "A" + (defaultsA ? "on" : "off") + (motionA < 0 ? "None" : ""), motionA, defaultsA);
            var b = c.State(layer, "B" + (defaultsB ? "on" : "off") + (motionB < 0 ? "None" : ""), motionB, defaultsB);
            layer.States[a].Transitions.Add(To(b, duration: .3).When(sw, "equals", 1));
            layer.States[b].Transitions.Add(To(a, duration: .3).When(sw, "equals", 0));
        }

        // A layer of the FX without motions that blends the Action in while Sw is 1 and out at 0.
        static void CoverControl(Builder c, int sw)
        {
            var layer = c.Layer("Ctl");
            var idle = c.State(layer, "Idle", -1, true);
            var go = c.State(layer, "Go", -1, true);
            layer.States[idle].Transitions.Add(To(go).When(sw, "equals", 1));
            layer.States[go].Transitions.Add(To(idle).When(sw, "equals", 0));
            c.PlayableControl(layer, idle, "action", 0, .3);
            c.PlayableControl(layer, go, "action", 1, .3);
        }

        // The Gesture rests in a clip writing the first target (moving: goes to
        // another and back with Face; gestureOff: without Write Defaults). fx
        // and action build their layers from (the first target, the second, Sw).
        static Case Cover(string name, string kind, Action<Builder, int, int, int> fx, Action<Builder, int, int, int> action = null, bool gestureOff = false,
            bool moving = false, bool steps = false, bool interrupt = false, bool back = true)
        {
            var c = new Builder(name, steps ? 2.0 : 1.6);
            var face = c.Parameter("Face", "int");
            var sw = c.Parameter("Sw", "int");
            var moved = kind == "morph" ? c.Morph(1) : kind == "active" ? c.Target(0, true) : c.Position(1);
            var other = c.Position(1);
            c.Controller("fx");
            fx(c, moved, other, sw);
            c.Controller("gesture");
            var layer = c.Layer("Face");
            var a = c.State(layer, "A", c.Constant(1, true, (moved, kind == "active" ? 1 : 3)), !gestureOff);
            if (moving)
            {
                var b = c.State(layer, "B", c.Constant(1, true, (moved, 4)), !gestureOff);
                layer.States[a].Transitions.Add(To(b, duration: .31).When(face, "equals", 1));
                layer.States[b].Transitions.Add(To(a, duration: .29).When(face, "equals", 0));
                c.Input(.3, face, 1).Input(.9, face, 0);
            }
            if (action != null)
            {
                c.Controller("action");
                action(c, moved, other, sw);
            }
            if (interrupt) c.Input(.5, sw, 1).Input(.6, sw, 2).Input(1.3, sw, 0);
            else if (back) c.Input(.5, sw, 1).Input(1.1, sw, 0);
            else c.Input(.5, sw, 1);
            return c.Case;
        }

        // The toggle an exported avatar has: Any State into Off or On, 0 s,
        // Write Defaults off, clips of one frame.
        static Case Toggle()
        {
            var c = new Builder("toggle", 1.2);
            var hat = c.Parameter("Hat", "bool");
            var node = c.Target(1, active: true);
            var layer = c.Layer("Hat");
            var off = c.State(layer, "Off", c.Constant(1.0 / 60, false, (node, 0)), writeDefaults: false);
            var on = c.State(layer, "On", c.Constant(1.0 / 60, false, (node, 1)), writeDefaults: false);
            layer.Machines[0].AnyStateTransitions.Add(To(on).When(hat, "if"));
            layer.Machines[0].AnyStateTransitions.Add(To(off).When(hat, "ifNot"));
            c.Input(.2, hat, 1).Input(.5, hat, 0).Input(.8, hat, 1);
            return c.Case;
        }

        // A condition shared by both transitions exposes the first frame
        // on which the layer is free to leave B.
        internal static Case TransitionChain(float length, float duration, bool fixedDuration)
        {
            var c = new Builder("transitionChain", 4);
            var go = c.Parameter("Go", "bool");
            var node = c.Target(0);
            var layer = c.Layer("Chain");
            var a = c.State(layer, "A", c.Constant(length, false, (node, 0)));
            var b = c.State(layer, "B", c.Constant(1, false, (node, 0)));
            var end = c.State(layer, "C", c.Constant(1, false, (node, 1)));
            layer.States[a].Transitions.Add(To(b, duration: duration, fixedDuration: fixedDuration).When(go, "if"));
            layer.States[b].Transitions.Add(To(end, duration: .25).When(go, "if"));
            return c.Case;
        }

        // Timed transitions: fixed and normalized durations and an offset.
        static Case Fade()
        {
            var c = new Builder("fade", 2.5);
            var go = c.Parameter("Go", "bool");
            var node = c.Target(0);
            var layer = c.Layer("Fade");
            var a = c.State(layer, "A", c.Ramp(1, true, node, 0, 1));
            var b = c.State(layer, "B", c.Ramp(.8, true, node, 2, 3));
            layer.States[a].Transitions.Add(To(b, duration: .3).When(go, "if"));
            var back = To(a, duration: .5, fixedDuration: false).When(go, "ifNot");
            back.Offset = .25;
            layer.States[b].Transitions.Add(back);
            c.Input(.4, go, 1).Input(1.3, go, 0);
            return c.Case;
        }

        // Exit times without conditions: under 1 on a clip that does not loop,
        // and over 1 on one that does.
        static Case ExitTime()
        {
            var c = new Builder("exitTime", 3);
            var node = c.Target(0);
            var layer = c.Layer("Exit");
            var a = c.State(layer, "A", c.Ramp(1, false, node, 0, 1));
            var b = c.State(layer, "B", c.Ramp(.5, true, node, 5, 6));
            layer.States[a].Transitions.Add(To(b, duration: .2, exitTime: true, at: .75));
            layer.States[b].Transitions.Add(To(a, duration: .1, exitTime: true, at: 2.5));
            return c.Case;
        }

        // An exit time under 1 with a condition on a looping clip: the
        // condition is set after this loop's exit time.
        static Case ExitTimeLoop()
        {
            var c = new Builder("exitTimeLoop", 2.5);
            var go = c.Parameter("Go", "bool");
            var node = c.Target(0);
            var layer = c.Layer("Loop");
            var a = c.State(layer, "A", c.Ramp(1, true, node, 0, 1));
            var b = c.State(layer, "B", c.Constant(1, true, (node, 4)));
            layer.States[a].Transitions.Add(To(b, duration: .25, exitTime: true, at: .5).When(go, "if"));
            c.Input(.7, go, 1);
            return c.Case;
        }

        // A trigger used by the first layer, looked at by the second, and one
        // no transition uses.
        static Case Triggers()
        {
            var c = new Builder("triggers", 1);
            var fire = c.Parameter("Fire", "trigger");
            var idle = c.Parameter("Idle", "trigger");
            var node = c.Target(0);
            var other = c.Target(0);
            var first = c.Layer("First");
            var a = c.State(first, "A", c.Constant(1, true, (node, 0)));
            var b = c.State(first, "B", c.Constant(1, true, (node, 1)));
            first.States[a].Transitions.Add(To(b).When(fire, "if"));
            first.States[b].Transitions.Add(To(a).When(fire, "if"));
            var second = c.Layer("Second");
            var a2 = c.State(second, "A", c.Constant(1, true, (other, 0)));
            var b2 = c.State(second, "B", c.Constant(1, true, (other, 1)));
            second.States[a2].Transitions.Add(To(b2).When(fire, "if"));
            second.States[b2].Transitions.Add(To(a2).When(fire, "if"));
            c.Input(.2, fire, 1).Input(.5, idle, 1).Input(.6, fire, 1);
            return c.Case;
        }

        // Any State before the state's own transitions, with and without
        // Can Transition To Self.
        static Case AnyState()
        {
            var c = new Builder("anyState", 2);
            var mode = c.Parameter("Mode", "int");
            var node = c.Target(0);
            var layer = c.Layer("Any");
            var idle = c.State(layer, "Idle", c.Ramp(1, true, node, 0, 1));
            var one = c.State(layer, "One", c.Ramp(1, true, node, 10, 11));
            var two = c.State(layer, "Two", c.Ramp(1, true, node, 20, 21));
            layer.States[idle].Transitions.Add(To(two).When(mode, "equals", 1));
            var toOne = To(one, duration: .1).When(mode, "equals", 1);
            toOne.CanTransitionToSelf = true;
            layer.Machines[0].AnyStateTransitions.Add(toOne);
            layer.Machines[0].AnyStateTransitions.Add(To(two, duration: .1).When(mode, "equals", 2));
            layer.Machines[0].AnyStateTransitions.Add(To(idle, duration: .2).When(mode, "equals", 0));
            c.Input(.2, mode, 1).Input(.6, mode, 2).Input(1.2, mode, 0);
            return c.Case;
        }

        // Interruption by the source's and the destination's transitions,
        // ordered and not.
        static Case Interruption()
        {
            var c = new Builder("interruption", 3);
            var go = c.Parameter("Go", "int");
            var node = c.Target(0);
            var layer = c.Layer("Interrupt");
            var a = c.State(layer, "A", c.Ramp(1, true, node, 0, 1));
            var b = c.State(layer, "B", c.Ramp(1, true, node, 10, 11));
            var d = c.State(layer, "C", c.Ramp(1, true, node, 20, 21));
            var e = c.State(layer, "D", c.Ramp(1, true, node, 30, 31));
            var slow = To(b, duration: 1).When(go, "equals", 1);
            slow.InterruptionSource = "sourceThenDestination";
            slow.OrderedInterruption = true;
            layer.States[a].Transitions.Add(To(e, duration: .5).When(go, "equals", 3));
            layer.States[a].Transitions.Add(slow);
            layer.States[a].Transitions.Add(To(d, duration: .5).When(go, "equals", 2));
            layer.States[b].Transitions.Add(To(e, duration: .4).When(go, "equals", 4));
            c.Input(.1, go, 1).Input(.4, go, 2).Input(.6, go, 3).Input(1.8, go, 0)
             .Input(2, go, 1).Input(2.3, go, 4);
            return c.Case;
        }

        // Any State and a layer that is in a transition from a state: with an
        // interruption source other than none, Any State interrupts it, and
        // unordered, the running transition starts again while Go holds.
        static Case AnyStateInterruption(string source = "none", bool ordered = false)
        {
            var name = "anyStateInterruption" + (source == "none" ? "" : char.ToUpperInvariant(source[0]) + source.Substring(1)) + (ordered ? "Ordered" : "");
            var c = new Builder(name, 2);
            var go = c.Parameter("Go", "bool");
            var stop = c.Parameter("Stop", "bool");
            var node = c.Target(0);
            var layer = c.Layer("Any");
            var a = c.State(layer, "A", c.Ramp(1, true, node, 0, 1));
            var b = c.State(layer, "B", c.Ramp(1, true, node, 10, 11));
            var d = c.State(layer, "C", c.Ramp(1, true, node, 20, 21));
            var slow = To(b, duration: 1).When(go, "if");
            slow.InterruptionSource = source;
            slow.OrderedInterruption = ordered;
            layer.States[a].Transitions.Add(slow);
            layer.Machines[0].AnyStateTransitions.Add(To(d, duration: .5).When(stop, "if"));
            c.Input(.2, go, 1).Input(.6, stop, 1).Input(.7, stop, 0);
            return c.Case;
        }

        // A transition interrupted by Any State: anyStateRestart, one from
        // Any State that starts again while Go holds, although it may not
        // transition to itself (the layer is still in A); anyStateOrdered and
        // anyStateUnordered, one from Any State that only the earlier ones
        // interrupt, or every one; anyStateBeforeDestination, Any State before
        // the destination's transition.
        static Case AnyStateRunning(string name)
        {
            var c = new Builder(name, 2.5);
            var go = c.Parameter("Go", "bool");
            var stop = c.Parameter("Stop", "bool");
            var stop2 = c.Parameter("Stop2", "bool");
            var node = c.Target(0);
            var layer = c.Layer("Any");
            var a = c.State(layer, "A", c.Ramp(1, true, node, 0, 1));
            var b = c.State(layer, "B", c.Ramp(1, true, node, 10, 11));
            var d = c.State(layer, "C", c.Ramp(1, true, node, 20, 21));
            var e = c.State(layer, "D", c.Ramp(1, true, node, 30, 31));
            var anys = layer.Machines[0].AnyStateTransitions;
            if (name == "anyStateBeforeDestination")
            {
                var slow = To(b, duration: 1).When(go, "if");
                slow.InterruptionSource = "destination";
                layer.States[a].Transitions.Add(slow);
                layer.States[a].Transitions.Add(To(e, duration: .5).When(stop, "if"));
                layer.States[b].Transitions.Add(To(e, duration: .5).When(stop, "if"));
                anys.Add(To(d, duration: .5).When(stop, "if"));
                c.Input(.2, go, 1).Input(.3, go, 0).Input(.6, stop, 1).Input(.7, stop, 0);
                return c.Case;
            }
            var fromAny = To(b, duration: 1).When(go, "if");
            fromAny.InterruptionSource = "source";
            fromAny.OrderedInterruption = name == "anyStateOrdered";
            if (name == "anyStateRestart")
            {
                anys.Add(fromAny);
                c.Input(.2, go, 1).Input(.5, go, 0);
                return c.Case;
            }
            anys.Add(To(d, duration: .5).When(stop, "if"));
            anys.Add(fromAny);
            anys.Add(To(e, duration: .5).When(stop2, "if"));
            c.Input(.2, go, 1).Input(.3, go, 0).Input(.5, stop2, 1).Input(.6, stop2, 0)
             .Input(1.6, go, 1).Input(1.7, go, 0).Input(1.9, stop, 1).Input(2, stop, 0);
            return c.Case;
        }

        // A transition with an exit time and no ordered interruption, longer
        // than a loop of its source: it starts itself again when the source
        // crosses the exit time once more, then the source holds still and
        // it is not crossed again.
        static Case ExitTimeRestart(bool condition)
        {
            var c = new Builder(condition ? "exitTimeRestartGo" : "exitTimeRestart", 5);
            var go = c.Parameter("Go", "bool");
            var node = c.Target(0);
            var layer = c.Layer("Exit");
            var a = c.State(layer, "A", c.Ramp(1, true, node, 0, 1));
            var b = c.State(layer, "B", c.Ramp(1, true, node, 10, 11));
            var slow = To(b, duration: 2, exitTime: true, at: .9);
            if (condition) slow.When(go, "if");
            slow.InterruptionSource = "source";
            layer.States[a].Transitions.Add(slow);
            if (condition) c.Input(.5, go, 1);
            return c.Case;
        }

        // Write Defaults off, with a state that writes one target only and a
        // transition between states that write different targets.
        static Case WriteDefaultsOff()
        {
            var c = new Builder("writeDefaultsOff", 2.5);
            var step = c.Parameter("Step", "int");
            var first = c.Target(0);
            var second = c.Target(1);
            var layer = c.Layer("Hold");
            var a = c.State(layer, "A", c.Constant(1, true, (first, 3)), writeDefaults: false);
            var b = c.State(layer, "B", c.Constant(1, true, (second, 5)), writeDefaults: false);
            var empty = c.State(layer, "Empty", -1, writeDefaults: false);
            var both = c.State(layer, "Both", c.Constant(1, true, (first, -2), (second, 7)), writeDefaults: false);
            layer.States[a].Transitions.Add(To(b, duration: .5).When(step, "equals", 1));
            layer.States[b].Transitions.Add(To(empty, duration: .4).When(step, "equals", 2));
            layer.States[empty].Transitions.Add(To(both, duration: .4).When(step, "equals", 3));
            layer.States[both].Transitions.Add(To(a, duration: .4).When(step, "equals", 4));
            c.Input(.2, step, 1).Input(.9, step, 2).Input(1.4, step, 3).Input(1.9, step, 4);
            return c.Case;
        }

        // Layer weights: an override layer over a lower one, and a layer under
        // weight 1 over a target no lower layer writes, with Write Defaults on
        // and off.
        static Case Layers()
        {
            var c = new Builder("layers", 1.5);
            var go = c.Parameter("Go", "bool");
            var shared = c.Target(0);
            var alone = c.Target(1);
            var held = c.Target(0);
            var bottom = c.Layer("Bottom");
            c.State(bottom, "A", c.Ramp(1, true, shared, 1, 2));
            var middle = c.Layer("Middle", weight: .3);
            var m1 = c.State(middle, "B", c.Constant(1, true, (shared, 5), (alone, 9)));
            var m2 = c.State(middle, "Empty", -1);
            middle.States[m1].Transitions.Add(To(m2, duration: .2).When(go, "if"));
            var top = c.Layer("Top", weight: .6);
            var t1 = c.State(top, "C", c.Constant(1, true, (held, 4)), writeDefaults: false);
            var t2 = c.State(top, "Empty", -1, writeDefaults: false);
            top.States[t1].Transitions.Add(To(t2, duration: .2).When(go, "if"));
            c.Input(.7, go, 1);
            return c.Case;
        }

        // A 1D tree with thresholds out of order and children of different
        // lengths and time scales, and direct trees, normalized and not.
        static Case Trees()
        {
            var c = new Builder("trees", 3);
            var blend = c.Parameter("Blend", "float");
            var w0 = c.Parameter("W0", "float");
            var w1 = c.Parameter("W1", "float");
            var oneD = c.Target(0);
            var direct = c.Target(1);
            var normalized = c.Target(0);
            var low = c.Ramp(1, true, oneD, 0, 1);
            var mid = c.Ramp(2, true, oneD, 10, 12);
            var high = c.Ramp(.5, true, oneD, 20, 21);
            var tree = c.Tree("1d", blend, (high, 1, 1), (low, -1, 1), (mid, 0, 2));
            var first = c.Layer("1D");
            c.State(first, "Tree", tree);
            var d0 = c.Constant(1, true, (direct, 4), (normalized, 4));
            var d1 = c.Ramp(1, true, direct, 0, 10);
            var d2 = c.Ramp(1, true, normalized, 0, 10);
            var second = c.Layer("Direct");
            c.State(second, "Tree", c.Tree("direct", -1, (d0, w0, 1), (d1, w1, 1)));
            var third = c.Layer("Normalized");
            var n = c.Tree("direct", -1, (d0, w0, 1), (d2, w1, 1));
            c.Case.Data.Motions[n].NormalizedBlendValues = true;
            c.State(third, "Tree", n);
            for (var i = 0; i <= 12; i++) c.Input(i * .2, blend, -1.5 + i * .25);
            c.Input(0, w0, .5).Input(0, w1, 1).Input(.8, w0, 2).Input(1.6, w0, 0).Input(1.6, w1, 0).Input(2.2, w1, -.5);
            return c.Case;
        }

        // 2D Freeform Cartesian trees. Each child writes 1 to its own target
        // and 0 to the others, so a target holds its child's weight.
        static Case FreeformCartesian()
        {
            var c = new Builder("freeformCartesian", 4);
            var x = c.Parameter("X", "float");
            var y = c.Parameter("Y", "float");
            var w = c.Parameter("W", "float", 1);
            // Three children on one line and one off it.
            c.State(c.Layer("Line"), "Tree", c.Weights(x, y, (0, 0), (.8, 0), (1, 0), (0, 1)));
            // A child inside the others.
            c.State(c.Layer("Centre"), "Tree", c.Weights(x, y, (-1, -1), (1, -1), (-1, 1), (1, 1), (0, 0)));
            // Uneven distances, and a child far from the rest.
            c.State(c.Layer("Uneven"), "Tree", c.Weights(x, y, (0, 0), (.3, .1), (1, .2), (.4, .9), (-.6, .5), (3, 3)));
            c.State(c.Layer("One"), "Tree", c.Weights(x, y, (.5, .5)));
            // Two children at one position.
            c.State(c.Layer("Same"), "Tree", c.Weights(x, y, (0, 0), (0, 0), (1, 0), (0, 1)));
            // Children of other lengths and time scales, a 1D tree as a child,
            // a child without a motion, and the tree inside a direct tree.
            for (var kind = 0; kind < 5; kind++)
            {
                var length = c.Target(0);
                var a = c.Ramp(1, true, length, 0, 1);
                var b = c.Ramp(2, true, length, 10, 12);
                var d = c.Ramp(.5, true, length, 20, 21);
                int tree;
                if (kind == 1) tree = c.Tree2D("2dFreeformCartesian", x, y, (a, 0, 0, 1), (b, 1, 0, 2), (d, 0, 1, .5));
                else if (kind == 2) tree = c.Tree2D("2dFreeformCartesian", x, y, (a, 0, 0, 1), (b, 1, 0, 1), (c.Tree("1d", x, (a, 0, 1), (d, 1, 1)), 0, 1, 1));
                else if (kind == 3) tree = c.Tree2D("2dFreeformCartesian", x, y, (a, 0, 0, 1), (b, 1, 0, 1), (-1, 0, 1, 1));
                else tree = c.Tree2D("2dFreeformCartesian", x, y, (a, 0, 0, 1), (b, 1, 0, 1), (d, 0, 1, 1));
                c.State(c.Layer(new[] { "Lengths", "Scales", "Inner", "Missing", "Direct" }[kind]), "Tree", kind == 4 ? c.Tree("direct", -1, (tree, w, 1)) : tree);
            }
            // Inside and outside the children's positions.
            for (var i = 0; i <= 80; i++)
            {
                double u = i * .137, v = i * .291;
                c.Input(i * .05, x, -1.5 + 4 * (u - Math.Floor(u))).Input(i * .05, y, -1.5 + 4 * (v - Math.Floor(v)));
            }
            c.Input(1.2, w, .5).Input(2.2, w, 0).Input(2.6, w, 1);
            return c.Case;
        }

        // 2D Simple Directional trees, read as FreeformCartesian reads its trees.
        static Case SimpleDirectional()
        {
            var c = new Builder("simpleDirectional", 7);
            var x = c.Parameter("X", "float");
            var y = c.Parameter("Y", "float");
            var w = c.Parameter("W", "float", 1);
            const string type = "2dSimpleDirectional";
            // Four directions and the centre.
            c.State(c.Layer("Four"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (0, 1), (-1, 0), (0, -1)));
            // The same without the centre.
            c.State(c.Layer("NoCentre"), "Tree", c.Weights(type, x, y, (1, 0), (0, 1), (-1, 0), (0, -1)));
            // Uneven angles and distances, the children not in angle order.
            c.State(c.Layer("Uneven"), "Tree", c.Weights(type, x, y, (0, 2), (.5, -.3), (0, 0), (-1.5, .4), (1.2, .9), (-.2, -1)));
            // A gap of more than 180 degrees between two neighbours.
            c.State(c.Layer("Gap"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (0, 1)));
            c.State(c.Layer("GapNoCentre"), "Tree", c.Weights(type, x, y, (1, 0), (-.5, 1)));
            // One direction, with and without the centre.
            c.State(c.Layer("One"), "Tree", c.Weights(type, x, y, (0, 0), (.5, .5)));
            c.State(c.Layer("OneNoCentre"), "Tree", c.Weights(type, x, y, (.5, .5)));
            c.State(c.Layer("Centre"), "Tree", c.Weights(type, x, y, (0, 0)));
            // Two children in one direction.
            c.State(c.Layer("Same"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (2, 0), (0, 1), (-1, -1)));
            // Two children at the centre.
            c.State(c.Layer("Centres"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (0, 1), (0, 0), (-1, -1)));
            Timing(c, type, x, y, w);
            Sweep(c, x, y, (0, 0), (1, 0), (.5, 0), (2, 0), (0, 1), (-1, 0), (0, -1), (.5, .5), (-.75, -.75), (0, 2), (1.2, .9), (.25, 0), (0, .001));
            return c.Case;
        }

        // 2D Freeform Directional trees, read as FreeformCartesian reads its trees.
        static Case FreeformDirectional()
        {
            var c = new Builder("freeformDirectional", 7);
            var x = c.Parameter("X", "float");
            var y = c.Parameter("Y", "float");
            var w = c.Parameter("W", "float", 1);
            const string type = "2dFreeformDirectional";
            // Eight directions around the centre.
            c.State(c.Layer("Ring"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (.7, .7), (0, 1), (-.7, .7), (-1, 0), (-.7, -.7), (0, -1), (.7, -.7)));
            // Two rings: several children in one direction.
            c.State(c.Layer("Rings"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (0, 1), (-1, 0), (0, -1), (2, 0), (0, 2), (-2, 0), (0, -2)));
            // No centre.
            c.State(c.Layer("NoCentre"), "Tree", c.Weights(type, x, y, (1, 0), (0, 1), (-1, 0), (0, -1)));
            // Uneven angles and distances.
            c.State(c.Layer("Uneven"), "Tree", c.Weights(type, x, y, (0, 0), (.5, -.3), (0, 2), (-1.5, .4), (1.2, .9), (-.5, -1), (3, -2)));
            // Directions of other lengths without the centre.
            c.State(c.Layer("Radii"), "Tree", c.Weights(type, x, y, (1, 0), (0, 10), (-10, 0), (0, -1)));
            // Gaps of 135 and 270 degrees between two neighbours.
            c.State(c.Layer("Wide"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (0, 1), (-1, -1)));
            c.State(c.Layer("Gap"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (0, 1)));
            // One direction, with and without the centre.
            c.State(c.Layer("One"), "Tree", c.Weights(type, x, y, (0, 0), (.5, .5)));
            c.State(c.Layer("OneNoCentre"), "Tree", c.Weights(type, x, y, (.5, .5)));
            // Two children at one position.
            c.State(c.Layer("Same"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (1, 0), (0, 1), (-1, 0), (0, -1)));
            // Two children at the centre.
            c.State(c.Layer("Centres"), "Tree", c.Weights(type, x, y, (0, 0), (1, 0), (0, 1), (0, 0), (-1, 0), (0, -1)));
            Timing(c, type, x, y, w);
            Sweep(c, x, y, (0, 0), (-.7071, .7071), (1, 0), (.5, 0), (2, 0), (1.5, 0), (0, 1), (-1, 0), (0, -1), (.7, .7), (.35, .35), (-.75, -.75), (0, 2), (1.2, .9), (3, -2), (0, .001));
            return c.Case;
        }

        // Children of other lengths and time scales, a 1D tree as a child, a
        // child without a motion, and the tree inside a direct tree.
        static void Timing(Builder c, string type, int x, int y, int w)
        {
            for (var kind = 0; kind < 5; kind++)
            {
                var length = c.Target(0);
                var a = c.Ramp(1, true, length, 0, 1);
                var b = c.Ramp(2, true, length, 10, 12);
                var d = c.Ramp(.5, true, length, 20, 21);
                var e = c.Ramp(1.5, true, length, 30, 33);
                var f = c.Ramp(.75, true, length, 40, 41.5);
                int tree;
                if (kind == 1) tree = c.Tree2D(type, x, y, (a, 0, 0, 1), (b, 1, 0, 2), (d, 0, 1, .5), (e, -1, 0, 1), (f, 0, -1, 1.5));
                else if (kind == 2) tree = c.Tree2D(type, x, y, (a, 0, 0, 1), (b, 1, 0, 1), (c.Tree("1d", x, (a, 0, 1), (d, 1, 1)), 0, 1, 1), (e, -1, 0, 1), (f, 0, -1, 1));
                else if (kind == 3) tree = c.Tree2D(type, x, y, (a, 0, 0, 1), (b, 1, 0, 1), (d, 0, 1, 1), (-1, .5, .5, 1), (e, -1, 0, 1), (f, 0, -1, 1));
                else tree = c.Tree2D(type, x, y, (a, 0, 0, 1), (b, 1, 0, 1), (d, 0, 1, 1), (e, -1, 0, 1), (f, 0, -1, 1));
                c.State(c.Layer(new[] { "Lengths", "Scales", "Inner", "Missing", "Direct" }[kind]), "Tree", kind == 4 ? c.Tree("direct", -1, (tree, w, 1)) : tree);
            }
            c.Input(1.2, w, .5).Input(2.2, w, 0).Input(2.6, w, 1);
        }

        // The given points first, then points around the origin, inside and
        // outside the children, each held for 0.05 seconds.
        static void Sweep(Builder c, int x, int y, params (double X, double Y)[] points)
        {
            var time = 0.0;
            foreach (var (px, py) in points)
            {
                c.Input(time, x, px).Input(time, y, py);
                time += .05;
            }
            for (var i = 0; time < 7 - 1e-9; i++, time += .05)
            {
                double u = i * .137, v = i * .291;
                c.Input(time, x, -2.5 + 5 * (u - Math.Floor(u))).Input(time, y, -2.5 + 5 * (v - Math.Floor(v)));
            }
        }

        // A sub-state machine: Entry, Exit and the parent's transitions out
        // of it, and Exit from the root.
        static Case Machines()
        {
            var c = new Builder("machines", 2.2);
            var pick = c.Parameter("Pick", "int");
            var enter = c.Parameter("Enter", "bool");
            var leave = c.Parameter("Leave", "bool");
            var back = c.Parameter("Back", "bool");
            var node = c.Target(0);
            var layer = c.Layer("Machines");
            layer.Machines.Add(new AvatarAnimatorData.Machine { Name = "Sub", Parent = 0 });
            var idle = c.State(layer, "Idle", c.Constant(1, true, (node, 0)));
            var first = c.State(layer, "First", c.Constant(1, true, (node, 1)), machine: 1);
            var second = c.State(layer, "Second", c.Constant(1, true, (node, 2)), machine: 1);
            var after = c.State(layer, "After", c.Constant(1, true, (node, 3)));
            layer.States[idle].Transitions.Add(new AvatarAnimatorData.Transition { ToMachine = 1, Timed = true, HasFixedDuration = true, Duration = .1 }.When(enter, "if"));
            layer.Machines[1].EntryTransitions.Add(new AvatarAnimatorData.Transition { ToState = second }.When(pick, "equals", 2));
            layer.States[first].Transitions.Add(new AvatarAnimatorData.Transition { Exit = true, Timed = true, HasFixedDuration = true, Duration = .1 }.When(leave, "if"));
            layer.States[second].Transitions.Add(new AvatarAnimatorData.Transition { Exit = true, Timed = true, HasFixedDuration = true, Duration = .1 }.When(leave, "if"));
            layer.Machines[1].ExitTransitions.Add(new AvatarAnimatorData.Transition { ToState = after }.When(back, "ifNot"));
            layer.States[after].Transitions.Add(new AvatarAnimatorData.Transition { Exit = true, Timed = true, HasFixedDuration = true, Duration = .1 }.When(back, "if"));
            c.Input(.1, enter, 1).Input(.3, enter, 0).Input(.3, leave, 1).Input(.6, leave, 0).Input(.6, back, 1)
             .Input(.9, back, 0).Input(.9, pick, 2).Input(.9, enter, 1).Input(1.2, enter, 0).Input(1.2, back, 1).Input(1.2, leave, 1);
            return c.Case;
        }

        // A state without a motion and one with a clip of length 0 (their
        // length), and a state's speed, cycle offset and time parameters.
        static Case StateOptions()
        {
            var c = new Builder("stateOptions", 3);
            var speed = c.Parameter("Speed", "float", 2);
            var time = c.Parameter("Time", "float", .1);
            var offset = c.Parameter("Offset", "float", .25);
            var node = c.Target(0);
            var fast = c.Target(0);
            var scrub = c.Target(0);
            var layer = c.Layer("Empty");
            var empty = c.State(layer, "Empty", -1);
            var zero = c.State(layer, "Zero", c.Constant(0, false, (node, 1)));
            var end = c.State(layer, "End", c.Constant(1, true, (node, 2)));
            layer.States[empty].Transitions.Add(To(zero, exitTime: true, at: 1));
            layer.States[zero].Transitions.Add(To(end, exitTime: true, at: 1));
            var second = c.Layer("Speed");
            var s = c.State(second, "Fast", c.Ramp(2, true, fast, 0, 2));
            second.States[s].Speed = .75;
            second.States[s].SpeedParameter = speed;
            second.States[s].CycleOffset = .5;
            second.States[s].CycleOffsetParameter = offset;
            var third = c.Layer("Time");
            var t = c.State(third, "Scrub", c.Ramp(1, false, scrub, 0, 1));
            third.States[t].TimeParameter = time;
            c.Input(1, speed, -1).Input(.5, time, .6).Input(1, time, 1.4).Input(1.5, time, -.3);
            return c.Case;
        }

        // Transitions of 0 s whose conditions hold at once: how many a layer
        // takes in one frame.
        static Case Chain()
        {
            var c = new Builder("chain", .6);
            var go = c.Parameter("Go", "bool");
            var node = c.Target(0);
            var layer = c.Layer("Chain");
            var a = c.State(layer, "A", c.Constant(1, true, (node, 0)));
            var b = c.State(layer, "B", c.Constant(1, true, (node, 1)));
            var d = c.State(layer, "C", c.Constant(1, true, (node, 2)));
            var e = c.State(layer, "D", c.Constant(1, true, (node, 3)));
            layer.States[a].Transitions.Add(To(b).When(go, "if"));
            layer.States[b].Transitions.Add(To(d).When(go, "if"));
            layer.States[d].Transitions.Add(To(e, exitTime: true, at: 0));
            c.Input(.2, go, 1);
            return c.Case;
        }

        // A synced layer playing its own motions of the source's states.
        static Case Synced()
        {
            var c = new Builder("synced", 2);
            var go = c.Parameter("Go", "bool");
            var node = c.Target(0);
            var other = c.Target(0);
            var source = c.Layer("Source");
            var a = c.State(source, "A", c.Ramp(1, true, node, 0, 1));
            var b = c.State(source, "B", c.Ramp(1, true, node, 5, 6));
            source.States[a].Transitions.Add(To(b, duration: .4).When(go, "if"));
            source.States[b].Transitions.Add(To(a, duration: .4, exitTime: true, at: .5).When(go, "ifNot"));
            var synced = c.Layer("Synced", weight: .5);
            synced.SyncedLayer = 0;
            synced.Machines[0].Name = source.Machines[0].Name;
            c.State(synced, "A", c.Ramp(.5, true, other, 10, 11));
            c.State(synced, "B", -1);
            synced.Machines[0].DefaultState = source.Machines[0].DefaultState;
            c.Input(.3, go, 1).Input(1.1, go, 0);
            return c.Case;
        }

        // The common FX shape: a moving lower layer and a toggle layer of
        // weight 1, Write Defaults off, between an empty state and a clip,
        // switched at once and over 0.25 s.
        static Case ToggleOverRamp()
        {
            var c = new Builder("toggleOverRamp", 3);
            var mode = c.Parameter("Mode", "int");
            var shared = c.Target(0);
            var alone = c.Target(1);
            var bottom = c.Layer("Bottom");
            c.State(bottom, "A", c.Ramp(1, true, shared, 0, 2));
            var top = c.Layer("Toggle");
            var off = c.State(top, "Off", -1, writeDefaults: false);
            var on = c.State(top, "On", c.Constant(1, true, (shared, 5), (alone, 7)), writeDefaults: false);
            var slow = c.State(top, "Slow", c.Constant(1, true, (shared, 5), (alone, 7)), writeDefaults: false);
            top.States[off].Transitions.Add(To(on).When(mode, "equals", 1));
            top.States[off].Transitions.Add(To(slow, duration: .25).When(mode, "equals", 2));
            top.States[on].Transitions.Add(To(off).When(mode, "equals", 0));
            top.States[slow].Transitions.Add(To(off, duration: .25).When(mode, "equals", 0));
            c.Input(.3, mode, 1).Input(.7, mode, 0).Input(1.1, mode, 2).Input(1.6, mode, 0).Input(2.1, mode, 2).Input(2.25, mode, 0);
            return c.Case;
        }

        // The layers case and back: empty states moving to their clips again
        // in a layer of weight 0.3 (Write Defaults on) and 0.6 (off), over
        // a ramp.
        static Case LayersBack()
        {
            var c = new Builder("layersBack", 2.5);
            var go = c.Parameter("Go", "bool");
            var shared = c.Target(0);
            var alone = c.Target(1);
            var held = c.Target(0);
            var bottom = c.Layer("Bottom");
            c.State(bottom, "A", c.Ramp(1, true, shared, 1, 2));
            var middle = c.Layer("Middle", weight: .3);
            var m1 = c.State(middle, "B", c.Ramp(1, true, shared, 5, 6));
            var m2 = c.State(middle, "Empty", -1);
            middle.States[m1].Transitions.Add(To(m2, duration: .2).When(go, "if"));
            middle.States[m2].Transitions.Add(To(m1, duration: .3).When(go, "ifNot"));
            c.State(middle, "Alone", c.Constant(1, true, (alone, 9)));
            var top = c.Layer("Top", weight: .6);
            var t1 = c.State(top, "C", c.Ramp(1, true, held, 4, 5), writeDefaults: false);
            var t2 = c.State(top, "Empty", -1, writeDefaults: false);
            top.States[t1].Transitions.Add(To(t2, duration: .2).When(go, "if"));
            top.States[t2].Transitions.Add(To(t1, duration: .3).When(go, "ifNot"));
            c.Input(.5, go, 1).Input(1.2, go, 0).Input(1.9, go, 1);
            return c.Case;
        }

        // One layer of weight 0.7 with Write Defaults on and off states, with
        // and without motions, over a ramp.
        static Case MixedWriteDefaults()
        {
            var c = new Builder("mixedWriteDefaults", 3);
            var mode = c.Parameter("Mode", "int");
            var shared = c.Target(0);
            var other = c.Target(1);
            var bottom = c.Layer("Bottom");
            c.State(bottom, "A", c.Ramp(1, true, shared, 0, 2));
            var top = c.Layer("Mixed", weight: .7);
            var a = c.State(top, "OtherOn", c.Constant(1, true, (other, 3)));
            var b = c.State(top, "SharedOff", c.Constant(1, true, (shared, 6)), writeDefaults: false);
            var e = c.State(top, "EmptyOff", -1, writeDefaults: false);
            var f = c.State(top, "EmptyOn", -1);
            top.States[a].Transitions.Add(To(b, duration: .2).When(mode, "equals", 1));
            top.States[b].Transitions.Add(To(e, duration: .2).When(mode, "equals", 2));
            top.States[e].Transitions.Add(To(f, duration: .2).When(mode, "equals", 3));
            top.States[f].Transitions.Add(To(a, duration: .2).When(mode, "equals", 0));
            c.Input(.4, mode, 1).Input(1, mode, 2).Input(1.6, mode, 3).Input(2.2, mode, 0);
            return c.Case;
        }

        // An activeSelf target blended in and out, then held at -1 and at 0.3.
        static Case ActiveThreshold()
        {
            var c = new Builder("activeThreshold", 3);
            var mode = c.Parameter("Mode", "int");
            var node = c.Target(0, active: true);
            var layer = c.Layer("Active");
            var off = c.State(layer, "Off", c.Constant(1, true, (node, 0)));
            var on = c.State(layer, "On", c.Constant(1, true, (node, 1)));
            var negative = c.State(layer, "Negative", c.Constant(1, true, (node, -1)));
            var low = c.State(layer, "Low", c.Constant(1, true, (node, .3)));
            layer.States[off].Transitions.Add(To(on, duration: 1).When(mode, "equals", 1));
            layer.States[off].Transitions.Add(To(negative).When(mode, "equals", 2));
            layer.States[off].Transitions.Add(To(low).When(mode, "equals", 3));
            foreach (var state in new[] { on, negative, low })
                layer.States[state].Transitions.Add(To(off, duration: state == on ? .6 : 0).When(mode, "equals", 0));
            c.Input(.1, mode, 1).Input(1.3, mode, 0).Input(2.1, mode, 2).Input(2.4, mode, 0).Input(2.6, mode, 3).Input(2.8, mode, 0);
            return c.Case;
        }

        // Parameters a clip animates (M11), every state with Write Defaults:
        // Drive follows a ramp and is read by transitions, Count has a curve
        // and so stays at its default. The inputs try to change both while a
        // curve writes them and while none does.
        static Case ParameterCurves()
        {
            var c = new Builder("parameterCurves", 3);
            var go = c.Parameter("Go", "bool");
            var drive = c.Parameter("Drive", "float", .25);
            var count = c.Parameter("Count", "int", 3);
            var node = c.Target(0);
            var reader = c.Target(0);
            var driven = c.ParameterTarget(drive);
            c.ParameterTarget(count);
            var curve = c.Layer("Curve");
            var rest = c.State(curve, "Rest", c.Constant(1, true, (node, 2)));
            var ramp = c.State(curve, "Ramp", c.Ramp(1, true, driven, 0, 1));
            curve.States[rest].Transitions.Add(To(ramp, duration: .3).When(go, "if"));
            curve.States[ramp].Transitions.Add(To(rest).When(go, "ifNot"));
            var read = c.Layer("Reader");
            var below = c.State(read, "Below", c.Constant(1, true, (reader, 0)));
            var above = c.State(read, "Above", c.Constant(1, true, (reader, 1)));
            read.States[below].Transitions.Add(To(above).When(drive, "greater", .5));
            read.States[below].Transitions.Add(To(above).When(count, "notEqual", 3));
            read.States[above].Transitions.Add(To(below).When(drive, "less", .5));
            c.Input(.2, drive, .9).Input(.5, go, 1).Input(1.2, count, 5).Input(1.6, drive, .1).Input(2.2, go, 0).Input(2.5, drive, .9);
            return c.Case;
        }

        // M11 with M6: a layer without Write Defaults keeps a parameter a clip
        // animates in an empty state, and the host cannot change it there.
        // stacked: as the FX over a Gesture that holds a position (M15).
        static Case ParameterHold(bool stacked = false)
        {
            var c = new Builder(stacked ? "parameterHoldStacked" : "parameterHold", 2);
            var go = c.Parameter("Go", "bool");
            var held = c.Parameter("Held", "float", .1);
            var kept = c.ParameterTarget(held);
            var moved = stacked ? c.Position(1) : -1;
            if (stacked) c.Controller("fx");
            var hold = c.Layer("Hold");
            var holding = c.State(hold, "Holding", c.Ramp(1, true, kept, .2, .8), writeDefaults: false);
            var empty = c.State(hold, "Empty", -1, writeDefaults: false);
            hold.States[holding].Transitions.Add(To(empty, duration: .2).When(go, "if"));
            hold.States[empty].Transitions.Add(To(holding, duration: .2).When(go, "ifNot"));
            if (stacked)
            {
                c.Controller("gesture");
                c.State(c.Layer("Body"), "Idle", c.Constant(1, true, (moved, 2)));
            }
            c.Input(.5, go, 1).Input(.9, held, .3).Input(1.3, go, 0).Input(1.6, held, .9);
            return c.Case;
        }

        // M11 with M6: a state without Write Defaults whose motion does not
        // write a parameter the layer animates, over a layer that does not
        // write it either, and a tree that writes it with part of its weight.
        static Case ParameterPass()
        {
            var c = new Builder("parameterPass", 2.5);
            var go = c.Parameter("Go", "bool");
            var mix = c.Parameter("Mix", "float", .5);
            var held = c.Parameter("Held", "float", .1);
            var node = c.Target(0);
            var kept = c.ParameterTarget(held);
            var layer = c.Layer("Pass");
            var writing = c.State(layer, "Writing", c.Ramp(1, true, kept, .2, .8), writeDefaults: false);
            var other = c.State(layer, "Other", c.Constant(1, true, (node, 3)), writeDefaults: false);
            var part = c.State(layer, "Part", c.Tree("1d", mix, (c.Constant(1, true, (kept, .9)), 0, 1), (c.Constant(1, true, (node, 1)), 1, 1)), writeDefaults: false);
            layer.States[writing].Transitions.Add(To(other, duration: .2).When(go, "if"));
            layer.States[other].Transitions.Add(To(part, duration: .2).When(go, "ifNot"));
            c.Input(.5, go, 1).Input(1.2, go, 0);
            return c.Case;
        }

        // Layers whose weight drops to 0 at once after they wrote (as a 0 s
        // Layer Control does), one at a time and then together, over a ramp:
        // a Write Defaults motion, a motion without Write Defaults that passes
        // the others through, and an empty state without Write Defaults
        // holding its own values. Targets no other layer writes rest at 1.
        static Case LayerZero()
        {
            var c = new Builder("layerZero", 3);
            var go = c.Parameter("Go", "bool");
            var shared = c.Target(0);
            var aloneOn = c.Target(1);
            var aloneOff = c.Target(1);
            var held = c.Target(1);
            var bottom = c.Layer("Bottom");
            c.State(bottom, "A", c.Ramp(1, true, shared, 0, 2));
            var on = c.Layer("On");
            c.State(on, "A", c.Constant(1, true, (shared, 5), (aloneOn, 7)));
            var off = c.Layer("Off");
            c.State(off, "B", c.Constant(1, true, (aloneOff, 4)), writeDefaults: false);
            var hold = c.Layer("Hold");
            var full = c.State(hold, "C", c.Constant(1, true, (held, 6), (shared, -3)), writeDefaults: false);
            var empty = c.State(hold, "Empty", -1, writeDefaults: false);
            hold.States[full].Transitions.Add(To(empty).When(go, "if"));
            c.Input(.2, go, 1);
            c.Weight(.5, 1, 0).Weight(.9, 2, 0).Weight(1.3, 3, 0);
            foreach (var layer in new[] { 1, 2, 3 }) c.Weight(1.7, layer, 1).Weight(2.1, layer, .5).Weight(2.5, layer, 0);
            return c.Case;
        }

        // VRChat's hand gestures in the gesture controller (the FX has no
        // layer): a base layer without a mask moving the spine and an arm, a
        // left hand layer whose mask lets only the left fingers move, and a
        // right hand layer without Write Defaults whose mask lets only the
        // right fingers move. Each hand's gesture also writes an arm muscle
        // its mask keeps off. Muscles are HumanTrait.MuscleName's indexes.
        static Case Hands()
        {
            var c = new Builder("hands", 2.4);
            var left = c.Parameter("GestureLeft", "int");
            var right = c.Parameter("GestureRight", "int");
            var sway = c.Parameter("Sway", "float");
            var spine = c.Muscle(0);
            var leftArm = c.Muscle(39);
            var rightArm = c.Muscle(48);
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            var rightIndex = c.Muscle(79);
            c.Controller("fx");
            c.Controller("gesture");
            var body = c.Layer("AllParts");
            var swing = c.Ramp(1.5, true, leftArm, -.5, .5);
            var still = c.Constant(1, true, (spine, .3), (leftArm, .2));
            c.State(body, "Idle", c.Tree("1d", sway, (swing, 0, 1), (still, 1, 1)));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var open = c.State(leftHand, "Open", c.Constant(1, true, (leftThumb, 0), (leftIndex, 0)));
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6), (leftArm, 1)));
            leftHand.States[open].Transitions.Add(To(fist, duration: .2).When(left, "equals", 1));
            leftHand.States[fist].Transitions.Add(To(open, duration: .15).When(left, "notEqual", 1));
            var rightHand = c.Layer("Right Hand", mask: Mask(new[] { 8 }));
            var idle = c.State(rightHand, "Idle", c.Constant(1, true, (rightIndex, 0)), writeDefaults: false);
            var point = c.State(rightHand, "Point", c.Constant(1, true, (rightIndex, .7), (rightArm, -1)), writeDefaults: false);
            rightHand.States[idle].Transitions.Add(To(point, duration: .25).When(right, "equals", 2));
            rightHand.States[point].Transitions.Add(To(idle, duration: .1).When(right, "notEqual", 2));
            c.Input(.3, left, 1).Input(.7, right, 2).Input(1, sway, .5).Input(1.2, left, 0).Input(1.6, right, 0).Input(1.9, left, 1);
            return c.Case;
        }

        // Which body part each muscle belongs to: a base layer sets every
        // muscle, and then a layer for each body part with muscles (Body to
        // RightFingers), whose mask lets only that part move, sets every
        // muscle again to a value of its own.
        static Case MaskParts()
        {
            var c = new Builder("maskParts", .1);
            var muscles = Enumerable.Range(0, AvatarAnimatorData.MuscleCount).Select(c.Muscle).ToArray();
            c.Controller("fx");
            c.Controller("gesture");
            // Small values: with every muscle moved, Unity reads the limbs
            // back up to 2e-3 off at .5.
            c.State(c.Layer("Base"), "All", c.Constant(1, true, muscles.Select(m => (m, -.01)).ToArray()));
            for (var part = 1; part <= 8; part++)
            {
                var value = .02 * part;
                c.State(c.Layer("Part " + part, mask: Mask(new[] { part })), "All", c.Constant(1, true, muscles.Select(m => (m, value)).ToArray()));
            }
            return c.Case;
        }

        // Transform masks: an upper layer whose mask names only the first
        // position's transform, and one whose mask names none. A mask keeps
        // a layer off the positions of the transforms it leaves out, but
        // not off a GameObject, a blend shape or a parameter a clip animates
        // there. Unity's masks also name the root, left out.
        static Case NodeMask()
        {
            var c = new Builder("nodeMask", 1.6);
            var go = c.Parameter("Go", "bool");
            var blend = c.Parameter("Blend", "float");
            var first = c.Position(0);
            var second = c.Position(0);
            var shown = c.Target(1, active: true);
            var face = c.Morph(0);
            var value = c.ParameterTarget(blend);
            var allParts = Enumerable.Range(0, AvatarAnimatorData.BodyPartCount).ToArray();
            var bottom = c.Layer("Bottom");
            c.State(bottom, "A", c.Constant(1, true, (first, 1), (second, 1), (shown, 1), (face, 10), (value, .25)));
            var top = c.Layer("Top", mask: Mask(allParts, new[] { c.Case.Data.Targets[first].Node }));
            var a = c.State(top, "A", c.Constant(1, true, (first, 3), (second, 4), (shown, 0), (face, 30), (value, .5)));
            var b = c.State(top, "B", c.Constant(1, true, (first, 5), (second, 6), (shown, 1), (face, 60), (value, .75)));
            top.States[a].Transitions.Add(To(b, duration: .3).When(go, "if"));
            top.States[b].Transitions.Add(To(a, duration: .2).When(go, "ifNot"));
            var none = c.Layer("None", mask: Mask(allParts, new int[0]));
            c.State(none, "C", c.Constant(1, true, (second, 9), (value, .1)), writeDefaults: false);
            c.Input(.4, go, 1).Input(1, go, 0);
            return c.Case;
        }

        // VRChat's three playable layers together (M15): the Gesture's left
        // hand drives Emote from its Fist, which the Action and the FX read.
        // The Action plays at weight 0 until its Wave's Playable Layer
        // Control blends it to 1, and its Wait's back to 0. The FX's base
        // layer has no mask, so the arm muscle its clip writes does not move
        // (M16). The Gesture's body layer and the Action's Wave both move the
        // spine and the left arm.
        static Case GestureAction()
        {
            var c = new Builder("gestureAction", 2.8);
            var left = c.Parameter("GestureLeft", "int");
            var emote = c.Parameter("Emote", "int");
            var spine = c.Muscle(0);
            var leftArm = c.Muscle(39);
            var leftIndex = c.Muscle(59);
            var lamp = c.Position(0);
            c.Controller("fx");
            var fx = c.Layer("Lamp");
            var dark = c.State(fx, "Dark", c.Constant(1, true, (lamp, 0), (leftArm, 0)));
            var lit = c.State(fx, "Lit", c.Constant(1, true, (lamp, 2), (leftArm, -1)));
            fx.States[dark].Transitions.Add(To(lit, duration: .1).When(emote, "equals", 1));
            fx.States[lit].Transitions.Add(To(dark, duration: .1).When(emote, "notEqual", 1));
            c.Controller("gesture");
            c.State(c.Layer("Body"), "Idle", c.Constant(1, true, (spine, .2), (leftArm, .1)));
            var hand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var open = c.State(hand, "Open", c.Constant(1, true, (leftIndex, 0)));
            var fist = c.State(hand, "Fist", c.Constant(1, true, (leftIndex, -.6)));
            c.Driver(hand, open, (emote, 0));
            c.Driver(hand, fist, (emote, 1));
            hand.States[open].Transitions.Add(To(fist, duration: .2).When(left, "equals", 1));
            hand.States[fist].Transitions.Add(To(open, duration: .15).When(left, "notEqual", 1));
            c.Controller("action");
            var action = c.Layer("Action");
            var wait = c.State(action, "Wait", c.Constant(1, true, (spine, 0), (leftArm, 0)));
            var wave = c.State(action, "Wave", c.Ramp(1, true, leftArm, .3, .9));
            c.PlayableControl(action, wait, "action", 0, .25);
            c.PlayableControl(action, wave, "action", 1, .3);
            action.States[wait].Transitions.Add(To(wave, duration: .2).When(emote, "equals", 1));
            action.States[wave].Transitions.Add(To(wait, duration: .2).When(emote, "notEqual", 1));
            c.Input(.3, left, 1).Input(1.3, left, 0).Input(1.9, left, 1);
            return c.Case;
        }

        // An Action over the Gesture with masks: its base layer's mask lets
        // only the left arm move, and its second layer at half weight only
        // the body. Pose's Playable Layer Control blends the Action to 1 over
        // 0.2 s when Go enters it.
        static Case ActionMask()
        {
            var c = new Builder("actionMask", 1.4);
            var go = c.Parameter("Go", "bool");
            var spine = c.Muscle(0);
            var leftArm = c.Muscle(39);
            var rightArm = c.Muscle(48);
            c.Controller("fx");
            c.Controller("gesture");
            c.State(c.Layer("Body"), "Idle", c.Constant(1, true, (spine, .2), (leftArm, .1), (rightArm, .3)));
            c.Controller("action");
            var arm = c.Layer("Arm", mask: Mask(new[] { 5 }));
            var wait = c.State(arm, "Wait", c.Constant(1, true, (leftArm, 0)));
            var pose = c.State(arm, "Pose", c.Constant(1, true, (spine, .6), (leftArm, .9), (rightArm, -.5)));
            c.PlayableControl(arm, pose, "action", 1, .2);
            arm.States[wait].Transitions.Add(To(pose, duration: .25).When(go, "if"));
            c.State(c.Layer("Lean", .5, Mask(new[] { 1 })), "Lean", c.Constant(1, true, (spine, -.4), (rightArm, .8)));
            c.Input(.4, go, 1);
            return c.Case;
        }

        // The Gesture moves only the left hand, as most avatars' do, so the
        // body is left to what lies under the controllers (the host's pose
        // in CompareOverHost). The Action's idle writes the spine; at weight
        // 0 it leaves the host's pose, and Go blends it to 1 over 0.3 s and
        // back to 0 over 0.25 s, writing the rest where its clips have none.
        static Case ActionOverHands()
        {
            var c = new Builder("actionOverHands", 1.6);
            var go = c.Parameter("Go", "bool");
            var spine = c.Muscle(0);
            var leftArm = c.Muscle(39);
            var rightArm = c.Muscle(48);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Controller("gesture");
            var hand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            c.State(hand, "Point", c.Constant(1, true, (leftIndex, -.5)));
            c.Controller("action");
            var action = c.Layer("Action");
            var idle = c.State(action, "Idle", c.Constant(1, true, (spine, .4)));
            var wave = c.State(action, "Wave", c.Ramp(1, true, leftArm, .2, .8));
            c.PlayableControl(action, idle, "action", 0, .25);
            c.PlayableControl(action, wave, "action", 1, .3);
            action.States[idle].Transitions.Add(To(wave, duration: .2).When(go, "if"));
            action.States[wave].Transitions.Add(To(idle, duration: .2).When(go, "ifNot"));
            c.Input(.3, go, 1).Input(1, go, 0);
            return c.Case;
        }

        // Transform masks on a humanoid Animator: an upper layer whose mask
        // names only the first position's transform, over a base layer
        // moving both positions, a GameObject, a blend shape and a muscle.
        // The mask keeps the second position, and lets the muscle of its
        // body part through.
        static Case HumanoidNodeMask()
        {
            var c = new Builder("humanoidNodeMask", 1.2);
            var go = c.Parameter("Go", "bool");
            var first = c.Position(0);
            var second = c.Position(0);
            var shown = c.Target(1, active: true);
            var face = c.Morph(0);
            var spine = c.Muscle(0);
            var leftArm = c.Muscle(39);
            c.Controller("fx");
            c.Controller("gesture");
            c.State(c.Layer("Bottom"), "A", c.Constant(1, true, (first, 1), (second, 1), (shown, 1), (face, 10), (spine, .1), (leftArm, .1)));
            var top = c.Layer("Top", mask: Mask(new[] { 1 }, new[] { c.Case.Data.Targets[first].Node }));
            var a = c.State(top, "A", c.Constant(1, true, (first, 3), (second, 4), (shown, 0), (face, 30), (spine, .4), (leftArm, .5)));
            var b = c.State(top, "B", c.Constant(1, true, (first, 5), (second, 6), (shown, 1), (face, 60), (spine, -.2), (leftArm, -.5)));
            top.States[a].Transitions.Add(To(b, duration: .3).When(go, "if"));
            c.Input(.4, go, 1);
            return c.Case;
        }

        // An FX made from a hands controller, over the Gesture: its base
        // layer's mask lets the fingers move, and each hand's layer rests in
        // a state that writes no muscle: an empty clip (clip) with or without
        // Write Defaults, or no motion with Write Defaults. The Gesture moves
        // the left hand only, and its base layer's mask keeps it off the
        // right, so what lies under the controllers shows there (the host's
        // pose in CompareOverHost). The left hand goes to a fist, the right
        // to a point, and each back while the other still holds. Unity:
        // while both hands rest, the FX poses nothing and the Gesture's hand
        // shows; while either hand's layer plays or nears a clip that writes
        // a muscle, the FX covers every finger of both hands, the rest where
        // no clip writes one, the resting side of a transition being the
        // rest too. (Resting in a state with neither a motion nor Write
        // Defaults, the layer does pose, the rest; the transition out of it
        // is the one the comparison plays unlike an Animator, so it is not a
        // case here.)
        static Case FxHands(string name, bool clip, bool writeDefaults)
        {
            var c = new Builder(name, 2.2);
            var left = c.Parameter("GestureLeft", "int");
            var right = c.Parameter("GestureRight", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            var rightThumb = c.Muscle(75);
            var rightIndex = c.Muscle(79);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var leftIdle = c.State(leftHand, "Idle", clip ? c.Constant(1, true) : -1, writeDefaults);
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6), (rightIndex, .9)), writeDefaults);
            // Not a whole number of frames (see HandsOverEmpty).
            leftHand.States[leftIdle].Transitions.Add(To(fist, duration: .17).When(left, "equals", 1));
            leftHand.States[fist].Transitions.Add(To(leftIdle, duration: .13).When(left, "notEqual", 1));
            var rightHand = c.Layer("Right Hand", mask: Mask(new[] { 8 }));
            var rightIdle = c.State(rightHand, "Idle", clip ? c.Constant(1, true) : -1, writeDefaults);
            var point = c.State(rightHand, "Point", c.Constant(1, true, (rightThumb, .3), (rightIndex, .7)), writeDefaults);
            rightHand.States[rightIdle].Transitions.Add(To(point, duration: .23).When(right, "equals", 2));
            rightHand.States[point].Transitions.Add(To(rightIdle, duration: .11).When(right, "notEqual", 2));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, left, 1).Input(.8, right, 2).Input(1.2, left, 0).Input(1.7, right, 0);
            return c.Case;
        }

        // Hand muscles under a humanoid layer without Write Defaults whose
        // resting state has an empty clip (clip) or no motion: the hand layers
        // below move the fingers, and the top layer moves to a state writing
        // them and back. Unity passes the hands through while the empty clip
        // plays, but gives the rest on the empty side of each transition; the
        // state without a motion gives the rest until the layer has written
        // the hands, and then holds what it last wrote.
        static Case HandsOverEmpty(string name, bool clip)
        {
            var c = new Builder(name, 1.6);
            var left = c.Parameter("GestureLeft", "int");
            var go = c.Parameter("Go", "bool");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            var rightIndex = c.Muscle(79);
            c.Controller("fx");
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var hand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(hand, "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)), writeDefaults: false);
            var fist = c.State(hand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), writeDefaults: false);
            hand.States[idle].Transitions.Add(To(fist, duration: .2).When(left, "equals", 1));
            hand.States[fist].Transitions.Add(To(idle, duration: .15).When(left, "notEqual", 1));
            c.State(c.Layer("Right Hand", mask: Mask(new[] { 8 })), "Idle", c.Constant(1, true, (rightIndex, .5)), writeDefaults: false);
            var top = c.Layer("Control", mask: Mask(new[] { 7, 8 }));
            var empty = c.State(top, "Empty", clip ? c.Constant(1, true) : -1, writeDefaults: false);
            var crouch = c.State(top, "Crouch", c.Constant(1, true, (leftThumb, .3), (leftIndex, -.9), (rightIndex, -.9)), writeDefaults: false);
            top.States[empty].Transitions.Add(To(crouch, duration: .2).When(go, "if"));
            // Not a whole number of frames: a transition ending exactly on a frame
            // can stay just under its end in Unity's float time that frame.
            top.States[crouch].Transitions.Add(To(empty, duration: .18).When(go, "ifNot"));
            c.Input(.3, left, 1).Input(.7, go, 1).Input(1.1, go, 0);
            return c.Case;
        }

        // A humanoid layer whose clips write one finger's muscle, over a hand
        // layer moving two: Unity gives the other finger the rest while the
        // upper clip plays, with or without Write Defaults, as it poses the
        // layer whole, and the lower layer's again once the upper layer moves
        // to an empty clip.
        static Case HandsUnderThumb()
        {
            var c = new Builder("handsUnderThumb", 1.4);
            var go = c.Parameter("Go", "bool");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)), writeDefaults: false);
            var top = c.Layer("Thumb", mask: Mask(new[] { 7 }));
            var thumb = c.State(top, "Thumb", c.Constant(1, true, (leftThumb, .6)), writeDefaults: false);
            var defaults = c.State(top, "Defaults", c.Constant(1, true, (leftThumb, -.3)));
            var empty = c.State(top, "Empty", c.Constant(1, true), writeDefaults: false);
            top.States[thumb].Transitions.Add(To(defaults, duration: .17).When(go, "if"));
            top.States[defaults].Transitions.Add(To(empty, duration: .17).When(go, "ifNot"));
            c.Input(.4, go, 1).Input(.85, go, 0);
            return c.Case;
        }

        // HandsUnderThumb with the upper layer at a weight below 1, lowered
        // again on the way: the finger its clips do not write is the rest of
        // that layer, blended over the lower layer's by the weight.
        static Case HandsUnderThumbHalf()
        {
            var c = new Builder("handsUnderThumbHalf", 1.4);
            var go = c.Parameter("Go", "bool");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)), writeDefaults: false);
            var top = c.Layer("Thumb", weight: .5, mask: Mask(new[] { 7 }));
            var thumb = c.State(top, "Thumb", c.Constant(1, true, (leftThumb, .6)), writeDefaults: false);
            var defaults = c.State(top, "Defaults", c.Constant(1, true, (leftThumb, -.3)));
            var empty = c.State(top, "Empty", c.Constant(1, true), writeDefaults: false);
            top.States[thumb].Transitions.Add(To(defaults, duration: .17).When(go, "if"));
            top.States[defaults].Transitions.Add(To(empty, duration: .17).When(go, "ifNot"));
            c.Input(.4, go, 1).Input(.85, go, 0);
            c.Weight(.6, 2, .25);
            return c.Case;
        }

        // A 1D tree whose children write different targets, without Write
        // Defaults and then with: what a child that does not write a target
        // gives, over the FX's ramp and under a half weight layer writing the
        // same position. On the hand, a tree of a clip writing the thumb and
        // an empty clip.
        static Case TreeFallback()
        {
            var c = new Builder("treeFallback", 1.6);
            var go = c.Parameter("Go", "bool");
            var mix = c.Parameter("Mix", "float", .5);
            var shared = c.Position(1);
            var other = c.Position(2);
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.State(c.Layer("Bottom"), "Ramp", c.Ramp(1, true, shared, 0, 2));
            var tree = c.Layer("Tree");
            var off = c.State(tree, "Off", c.Tree("1d", mix, (c.Constant(1, true, (shared, 5)), 0, 1), (c.Constant(1, true, (other, 7)), 1, 1)), writeDefaults: false);
            var on = c.State(tree, "On", c.Tree("1d", mix, (c.Constant(1, true, (shared, 5)), 0, 1), (c.Constant(1, true, (other, 7)), 1, 1)));
            tree.States[off].Transitions.Add(To(on).When(go, "if"));
            c.State(c.Layer("Above", weight: .5), "Shared", c.Constant(1, true, (shared, 9)), writeDefaults: false);
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)), writeDefaults: false);
            var hand = c.Layer("Tree Hand", mask: Mask(new[] { 7 }));
            c.State(hand, "Thumb", c.Tree("1d", mix, (c.Constant(1, true, (leftThumb, .6)), 0, 1), (c.Constant(1, true), 1, 1)), writeDefaults: false);
            c.Input(.4, mix, .25).Input(.8, go, 1).Input(1.2, mix, .75);
            return c.Case;
        }

        // Direct trees whose children write different blend shapes, as
        // material values are blended: with Write Defaults over a ramp below,
        // without, and inside a 1D tree inside a direct tree (a brightness
        // menu: an off clip, or a direct tree of one slider per value). What
        // a child that does not write a target gives while the weights sum to
        // under, exactly and over 1, and all 0.
        static Case DirectFallback(string kind)
        {
            var c = new Builder("directFallback" + kind, 3);
            var w0 = c.Parameter("W0", "float", 1);
            var w1 = c.Parameter("W1", "float", 1);
            var mix = c.Parameter("Mix", "float", 1);
            var one = c.Parameter("One", "float", 1);
            var a = c.Morph(30);
            var b = c.Morph(20);
            if (kind == "Nested")
            {
                var sliders = c.Tree("direct", -1, (c.Constant(1, true, (a, 8)), w0, 1), (c.Constant(1, true, (b, 9)), w1, 1));
                var gate = c.Tree("1d", mix, (c.Constant(1, true, (a, 1), (b, 0)), 0, 1), (sliders, 1, 1));
                c.State(c.Layer("Nested"), "Tree", c.Tree("direct", -1, (gate, one, 1)));
            }
            else
            {
                c.State(c.Layer("Bottom"), "Ramp", c.Ramp(1, true, a, 0, 20));
                c.State(c.Layer("Direct"), "Tree", c.Tree("direct", -1, (c.Constant(1, true, (a, 10)), w0, 1), (c.Constant(1, true, (b, 5)), w1, 1)),
                    writeDefaults: kind != "Off");
            }
            // Without Write Defaults the last frame's value comes back with the
            // weight of the child that does not write it, so a weight over 1
            // there grows it past what float holds exactly.
            c.Input(.5, w0, .5).Input(1, w0, kind == "Off" ? .8 : 2).Input(1, w1, .5).Input(1.5, w0, .3).Input(1.5, w1, .2)
                .Input(2, w0, 0).Input(2, w1, 0).Input(2.4, w0, 1).Input(2.4, mix, .5).Input(2.7, w1, 1.5);
            return c.Case;
        }

        // Modular Avatar 1.19.0's toggles: a 1D tree whose only child writing
        // the targets gets a weight of 0, the rest going to an empty clip, in
        // a direct tree of weight 1 (MA's AlwaysOne). With Write Defaults the
        // layers below keep the targets (an object, a position on a ramp and
        // a muscle) as if the tree did not write them, but a weight just over
        // 0 gives the rest for what is left.
        static Case ZeroWeight(string name, bool writeDefaults)
        {
            var c = new Builder(name, 1.2);
            var p = c.Parameter("P", "float", 1);
            var one = c.Parameter("One", "float", 1);
            var node = c.Target(0, active: true);
            var position = c.Position(0);
            var thumb = c.Muscle(55);
            c.Controller("fx");
            c.State(c.Layer("Bottom"), "Ramp", c.Ramp(1.2, false, position, 1, 2));
            c.State(c.Layer("Object"), "On", c.Constant(1, false, (node, 1)));
            var empty = c.Constant(1, false);
            var effect = c.Constant(1, false, (node, 0), (position, .25));
            var tree = c.Tree("1d", p, (empty, 0, 1), (effect, 1, 1));
            c.State(c.Layer("Toggle"), "Apply", c.Tree("direct", -1, (c.Constant(1, false), one, 1), (tree, one, 1)), writeDefaults);
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, false, (thumb, -.5)));
            var hand = c.Layer("Hand Toggle", mask: Mask(new[] { 7 }));
            c.State(hand, "Apply", c.Tree("1d", p, (c.Constant(1, false), 0, 1), (c.Constant(1, false, (thumb, .6)), 1, 1)), writeDefaults);
            c.Input(.3, p, .5).Input(.6, p, 0).Input(.8, p, 1e-4).Input(1, p, .75);
            return c.Case;
        }

        // ZeroWeight's hand with the other child writing the index finger:
        // the thumb's child gets a weight of 0, but the weighted child writes
        // a muscle, so the thumb is the rest, not the lower layer's.
        static Case ZeroWeightMuscle()
        {
            var c = new Builder("zeroWeightMuscle", 1.2);
            var p = c.Parameter("P", "float", 1);
            var thumb = c.Muscle(55);
            var index = c.Muscle(59);
            c.Controller("fx");
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, false, (thumb, -.5)));
            var hand = c.Layer("Hand Toggle", mask: Mask(new[] { 7 }));
            c.State(hand, "Apply", c.Tree("1d", p, (c.Constant(1, false, (index, .8)), 0, 1), (c.Constant(1, false, (thumb, .6)), 1, 1)));
            c.Input(.3, p, .5).Input(.6, p, 0).Input(1, p, .75);
            return c.Case;
        }

        // Transitions with Write Defaults between a clip writing the targets
        // and ZeroWeight's tree with the writing child at a weight of 0, both
        // ways, over a ramp below.
        static Case ZeroWeightTransition()
        {
            var c = new Builder("zeroWeightTransition", 1.4);
            var go = c.Parameter("Go", "bool");
            var p = c.Parameter("P", "float");
            var node = c.Target(0, active: true);
            var position = c.Position(0);
            c.Controller("fx");
            c.State(c.Layer("Bottom"), "Ramp", c.Ramp(1.4, false, position, 1, 2));
            c.State(c.Layer("Object"), "On", c.Constant(1, false, (node, 1)));
            var toggle = c.Layer("Toggle");
            var written = c.State(toggle, "Written", c.Constant(1, true, (node, 0), (position, .25)));
            var tree = c.State(toggle, "Tree", c.Tree("1d", p, (c.Constant(1, true), 0, 1), (c.Constant(1, true, (node, 0), (position, .25)), 1, 1)));
            toggle.States[written].Transitions.Add(To(tree, duration: .3).When(go, "if"));
            toggle.States[tree].Transitions.Add(To(written, duration: .3).When(go, "ifNot"));
            c.Input(.2, go, 1).Input(.8, go, 0);
            return c.Case;
        }

        // A transition from a clip writing the thumb to an empty clip,
        // interrupted by the destination's transition to another empty clip
        // (all without Write Defaults): the frozen blend's muscles and the
        // ones it did not write, while no side that plays writes a muscle.
        static Case FrozenMuscles()
        {
            var c = new Builder("frozenMuscles", 1.4);
            var go = c.Parameter("Go", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)), writeDefaults: false);
            var top = c.Layer("Control", mask: Mask(new[] { 7 }));
            var a = c.State(top, "Thumb", c.Constant(1, true, (leftThumb, .6)), writeDefaults: false);
            var b = c.State(top, "Empty", c.Constant(1, true), writeDefaults: false);
            var d = c.State(top, "Other", c.Constant(1, true), writeDefaults: false);
            var slow = To(b, duration: .47).When(go, "equals", 1);
            slow.InterruptionSource = "destination";
            top.States[a].Transitions.Add(slow);
            top.States[b].Transitions.Add(To(d, duration: .28).When(go, "equals", 2));
            c.Input(.2, go, 1).Input(.45, go, 2);
            return c.Case;
        }

        // The FX of FxHands, its left hand going from the empty clip toward a
        // first state and, a frame later, interrupted by the source's
        // transition to a second: each is a clip that writes fingers (poses)
        // or another empty clip. The still copy of the interrupted blend is
        // taken before the first state has any weight, over the Gesture's hand.
        static Case FxHandsInterrupted(string name, bool firstPoses, bool secondPoses)
        {
            var c = new Builder(name, 1.3);
            var left = c.Parameter("GestureLeft", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), false);
            var first = c.State(leftHand, "First", firstPoses ? c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)) : c.Constant(1, true), false);
            var second = c.State(leftHand, "Second", secondPoses ? c.Constant(1, true, (leftThumb, .5)) : c.Constant(1, true), false);
            // The controller has a clip that writes fingers in every variant.
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), false);
            var slow = To(first, duration: .31).When(left, "equals", 1);
            slow.InterruptionSource = "source";
            leftHand.States[idle].Transitions.Add(slow);
            leftHand.States[idle].Transitions.Add(To(second, duration: .29).When(left, "equals", 2));
            leftHand.States[idle].Transitions.Add(To(fist, duration: .17).When(left, "equals", 3));
            leftHand.States[second].Transitions.Add(To(idle, duration: .13).When(left, "equals", 0));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, left, 1).Input(.31, left, 2).Input(.9, left, 0);
            return c.Case;
        }

        // The FX of FxHands, its left hand going from the empty clip to a
        // state with neither a motion nor Write Defaults, which poses: the
        // fingers go from the rest to the rest, over the Gesture's hand.
        static Case FxHandsToNoMotion()
        {
            var c = new Builder("fxHandsToNoMotion", 1);
            var left = c.Parameter("GestureLeft", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), false);
            var none = c.State(leftHand, "None", -1, false);
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), false);
            leftHand.States[idle].Transitions.Add(To(none, duration: .11).When(left, "equals", 1));
            leftHand.States[idle].Transitions.Add(To(fist, duration: .17).When(left, "equals", 3));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, left, 1);
            return c.Case;
        }

        // The FX of FxHands, its left hand going from the empty clip to a 1D
        // tree of an empty clip and a fist by the gesture's weight, with or
        // without Write Defaults: the weight is 0 (only the empty clip has
        // weight), 1, 0 again and a half, and the hand leaves at a half.
        static Case FxHandsTree(string name, bool writeDefaults)
        {
            var c = new Builder(name, 2.4);
            var left = c.Parameter("GestureLeft", "int");
            var weight = c.Parameter("GestureLeftWeight", "float");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), writeDefaults);
            var fist = c.State(leftHand, "Fist", c.Tree("1d", weight, (c.Constant(1, true), 0, 1), (c.Constant(1, true, (leftThumb, .8)), 1, 1)), writeDefaults);
            leftHand.States[idle].Transitions.Add(To(fist, duration: .11).When(left, "equals", 1));
            leftHand.States[fist].Transitions.Add(To(idle, duration: .13).When(left, "notEqual", 1));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, left, 1).Input(.7, weight, 1).Input(1.1, weight, 0).Input(1.5, weight, .5).Input(1.9, left, 0);
            return c.Case;
        }

        // The FX of FxHandsTree without Write Defaults, the gesture's weight
        // staying 0 (only the tree's empty clip has weight): the hand goes
        // from the empty clip to the tree, on to a point and back to the
        // tree, so the tree is one side of a transition that poses.
        static Case FxHandsTreePoint()
        {
            var c = new Builder("fxHandsTreePoint", 2);
            var left = c.Parameter("GestureLeft", "int");
            var weight = c.Parameter("GestureLeftWeight", "float");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), false);
            var fist = c.State(leftHand, "Fist", c.Tree("1d", weight, (c.Constant(1, true), 0, 1), (c.Constant(1, true, (leftThumb, .8)), 1, 1)), false);
            var point = c.State(leftHand, "Point", c.Constant(1, true, (leftThumb, .5)), false);
            leftHand.States[idle].Transitions.Add(To(fist, duration: .11).When(left, "equals", 1));
            leftHand.States[fist].Transitions.Add(To(point, duration: .29).When(left, "equals", 2));
            leftHand.States[point].Transitions.Add(To(fist, duration: .31).When(left, "equals", 1));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, left, 1).Input(.6, left, 2).Input(1.2, left, 1);
            return c.Case;
        }

        // The FX of FxHands with one more layer, whose mask lets no body part
        // move and which rests in a state with neither a motion nor Write
        // Defaults: whether a layer that poses makes its controller pose
        // when its own mask keeps it off every muscle.
        static Case FxHandsMaskedNoMotion()
        {
            var c = new Builder("fxHandsMaskedNoMotion", 1.4);
            var left = c.Parameter("GestureLeft", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), false);
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), false);
            leftHand.States[idle].Transitions.Add(To(fist, duration: .17).When(left, "equals", 1));
            leftHand.States[fist].Transitions.Add(To(idle, duration: .13).When(left, "notEqual", 1));
            c.State(c.Layer("Toggle", mask: Mask(new int[0])), "Off", -1, false);
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.4, left, 1).Input(.9, left, 0);
            return c.Case;
        }

        // The FX of FxHands with one more layer without a mask, whose states
        // all have Write Defaults and write a position, no muscle: its
        // transition starts itself again each frame and is then interrupted
        // by the source's other one, while the hand rests in its empty clip,
        // so the still copy of the interrupted blend is the source of a layer
        // that holds no muscle. The case ends with that transition: what the
        // layer's later transitions do is not reproduced (see the decision
        // record of 2026-12-29).
        static Case FxHandsInterruptedFace()
        {
            var c = new Builder("fxHandsInterruptedFace", .85);
            var left = c.Parameter("GestureLeft", "int");
            var face = c.Parameter("Face", "int");
            var moved = c.Position(1);
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), false);
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), false);
            leftHand.States[idle].Transitions.Add(To(fist, duration: .17).When(left, "equals", 1));
            var faces = c.Layer("Face");
            var neutral = c.State(faces, "Neutral", c.Constant(1, true, (moved, 0)));
            var first = c.State(faces, "First", c.Constant(1, true, (moved, 1)));
            var second = c.State(faces, "Second", c.Constant(1, true, (moved, 2)));
            var slow = To(first, duration: .31).When(face, "equals", 1);
            slow.InterruptionSource = "source";
            faces.States[neutral].Transitions.Add(slow);
            faces.States[neutral].Transitions.Add(To(second, duration: .29).When(face, "equals", 2));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, face, 1).Input(.4, face, 2);
            return c.Case;
        }

        // The FX of FxHands with one more layer going between two states and
        // back while the hand rests in its empty clip: the layer has a mask of
        // the left fingers or none, and its states have Write Defaults or
        // not. Their clips write a position, no muscle.
        static Case FxHandsFace(string name, bool masked, bool writeDefaults)
        {
            var c = new Builder(name, 1.6);
            var left = c.Parameter("GestureLeft", "int");
            var face = c.Parameter("Face", "int");
            var moved = c.Position(1);
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), false);
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), false);
            leftHand.States[idle].Transitions.Add(To(fist, duration: .17).When(left, "equals", 1));
            leftHand.States[fist].Transitions.Add(To(idle, duration: .13).When(left, "notEqual", 1));
            var faces = c.Layer("Face", mask: masked ? Mask(new[] { 7 }) : null);
            var neutral = c.State(faces, "Neutral", c.Constant(1, true, (moved, 0)), writeDefaults);
            var other = c.State(faces, "Other", c.Constant(1, true, (moved, 2)), writeDefaults);
            faces.States[neutral].Transitions.Add(To(other, duration: .29).When(face, "equals", 1));
            faces.States[other].Transitions.Add(To(neutral, duration: .13).When(face, "equals", 0));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, face, 1).Input(.9, face, 0).Input(1.2, left, 1);
            return c.Case;
        }

        // The FX of FxHands, its left hand changing its shape without resting
        // in between: from the resting state (an empty clip without Write
        // Defaults, or no motion with Write Defaults) to a fist, on to a
        // point, back to rest, to the point again and back. Unity: resting
        // after two states that write fingers shows the Gesture's hand as
        // resting before them does. (A resting clip that writes something
        // other than a muscle is not a case here: Unity then covers the
        // fingers while the hand rests, by what the layer played before,
        // which is not reproduced; see the decision record of 2026-12-29.)
        static Case FxHandsChange(string name, bool clip)
        {
            var c = new Builder(name, 2.3);
            var left = c.Parameter("GestureLeft", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", clip ? c.Constant(1, true) : -1, !clip);
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), !clip);
            var point = c.State(leftHand, "Point", c.Constant(1, true, (leftThumb, .3), (leftIndex, .7)), !clip);
            // Not a whole number of frames (see HandsOverEmpty).
            leftHand.States[idle].Transitions.Add(To(fist, duration: .17).When(left, "equals", 1));
            leftHand.States[idle].Transitions.Add(To(point, duration: .23).When(left, "equals", 2));
            leftHand.States[fist].Transitions.Add(To(point, duration: .19).When(left, "equals", 2));
            leftHand.States[fist].Transitions.Add(To(idle, duration: .13).When(left, "equals", 0));
            leftHand.States[point].Transitions.Add(To(idle, duration: .11).When(left, "equals", 0));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, left, 1).Input(.7, left, 2).Input(1.1, left, 0).Input(1.5, left, 2).Input(1.9, left, 0);
            return c.Case;
        }

        // FxHandsInterruptedFace with an empty clip as the state the
        // interrupting transition goes to, and the layer then going back and
        // forth between that state and the default state: after an
        // interruption that ends in a state of an empty clip, Unity covers the
        // fingers in none of the layer's later transitions. (After one that
        // ends in a clip that writes something it does, which is not
        // reproduced; see the decision record of 2026-12-29.)
        static Case FxHandsInterruptedFaceToEmpty()
        {
            var c = new Builder("fxHandsInterruptedFaceToEmpty", 1.7);
            var left = c.Parameter("GestureLeft", "int");
            var face = c.Parameter("Face", "int");
            var moved = c.Position(1);
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), false);
            var fist = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), false);
            leftHand.States[idle].Transitions.Add(To(fist, duration: .17).When(left, "equals", 1));
            var faces = c.Layer("Face");
            var neutral = c.State(faces, "Neutral", c.Constant(1, true, (moved, 0)));
            var first = c.State(faces, "First", c.Constant(1, true, (moved, 1)));
            var second = c.State(faces, "Second", c.Constant(1, true));
            var slow = To(first, duration: .31).When(face, "equals", 1);
            slow.InterruptionSource = "source";
            faces.States[neutral].Transitions.Add(slow);
            faces.States[neutral].Transitions.Add(To(second, duration: .29).When(face, "equals", 2));
            faces.States[second].Transitions.Add(To(neutral, duration: .13).When(face, "equals", 0));
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, face, 1).Input(.31, face, 2).Input(.8, face, 0).Input(1.1, face, 2);
            return c.Case;
        }

        // The FX of FxHands with one more layer "Face" without a mask, whose
        // transition out of its first state is interrupted by another one out
        // of that state (a frame after it starts, or midway) while the hand
        // rests in its empty clip: the still copy of a blend one side of which
        // is a state without a motion with Write Defaults. Unity holds a value
        // in the copy only by the weight of the side that had one, and the
        // layer writes it over the layers below by that weight (measured in
        // these cases; see the decision record of 2026-12-29).
        //   kinds: per state of Face, W (a clip writing a position, the
        //     state's index), M (a blend shape, 10 times the index), A
        //     (activeSelf, the index's parity), X (the left thumb and index
        //     finger), R (a node's rotation, each state another way), E (an
        //     empty clip) or N (no motion); all with Write Defaults.
        //   transitions: "from>to:duration=value[:interruptionSource[:ordered]]",
        //     taken when the parameter Face equals value.
        //   inputs: "time=value" of Face.
        //   fist: whether the hand has a state whose clip writes fingers (without
        //     it no clip of the FX writes a muscle). handDefaults: whether the
        //     hand's resting state has Write Defaults (without them it passes the
        //     last frame's values through to Face). rightOnly: the base layer's
        //     mask lets only the right fingers move. gestureTurns: the Gesture
        //     turns the node of R too.
        static Case StillCopy(string name, string kinds, string transitions, string inputs, double seconds = 1.2,
            bool fist = true, bool handDefaults = false, bool rightOnly = false, bool gestureTurns = false)
        {
            var c = new Builder(name, seconds);
            var left = c.Parameter("GestureLeft", "int");
            var face = c.Parameter("Face", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            var moved = c.Position(1);
            var shape = c.Morph(0);
            var active = c.Target(0, true);
            var turn = kinds.Contains("R") ? c.Turn(5, 10, 15) : -1;
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(rightOnly ? new[] { 8 } : new[] { 7, 8 }));
            var leftHand = c.Layer("Left Hand", mask: Mask(new[] { 7 }));
            var idle = c.State(leftHand, "Idle", c.Constant(1, true), handDefaults);
            if (fist)
            {
                var closed = c.State(leftHand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6)), false);
                leftHand.States[idle].Transitions.Add(To(closed, duration: .17).When(left, "equals", 1));
            }
            var faces = c.Layer("Face");
            var kind = kinds.Split(' ');
            for (var i = 0; i < kind.Length; i++)
                c.State(faces, "S" + i + kind[i],
                    kind[i] == "W" ? c.Constant(1, true, (moved, i))
                    : kind[i] == "M" ? c.Constant(1, true, (shape, 10 * i))
                    : kind[i] == "A" ? c.Constant(1, true, (active, i % 2))
                    : kind[i] == "X" ? c.Constant(1, true, (leftThumb, .5), (leftIndex, -.3))
                    : kind[i] == "R" ? c.Constant(1, true, c.Turned(turn, Turns[i].X, Turns[i].Y, Turns[i].Z, far: i % 2 == 0))
                    : kind[i] == "E" ? c.Constant(1, true)
                    : -1);
            foreach (var entry in transitions.Split(';'))
            {
                var parts = entry.Trim().Split(':');
                var ends = parts[0].Split('>');
                var timing = parts[1].Split('=');
                var transition = To(int.Parse(ends[1], CultureInfo.InvariantCulture), duration: double.Parse(timing[0], CultureInfo.InvariantCulture))
                    .When(face, "equals", double.Parse(timing[1], CultureInfo.InvariantCulture));
                if (parts.Length > 2) transition.InterruptionSource = parts[2];
                transition.OrderedInterruption = parts.Length > 3;
                faces.States[int.Parse(ends[0], CultureInfo.InvariantCulture)].Transitions.Add(transition);
            }
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", gestureTurns
                ? c.Constant(1, true, c.Turned(turn, 40, -30, 20).Concat(new[] { (leftThumb, -1.5), (leftIndex, .4) }).ToArray())
                : c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            foreach (var entry in inputs.Split(' '))
            {
                var parts = entry.Split('=');
                c.Input(double.Parse(parts[0], CultureInfo.InvariantCulture), face, double.Parse(parts[1], CultureInfo.InvariantCulture));
            }
            return c.Case;
        }

        // An FX whose hand layer (under a base layer without a state) goes from
        // a state without a motion with Write Defaults toward a fist and is
        // interrupted a frame later by the transition to a point, over the
        // Gesture's hand: the still copy holds no pose, so the fingers near the
        // point from the rest by the weight the point has (measured).
        static Case StillCopyHand()
        {
            var c = new Builder("stillCopyHand", 1.3);
            var left = c.Parameter("GestureLeft", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            var moved = c.Position(1);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            var hand = c.Layer("Hand", mask: Mask(new[] { 7, 8 }));
            var none = c.State(hand, "None", -1);
            var fist = c.State(hand, "Fist", c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6), (moved, 3)));
            var point = c.State(hand, "Point", c.Constant(1, true, (leftThumb, .3), (leftIndex, .7), (moved, 4)));
            hand.States[none].Transitions.Add(To(point, duration: .29).When(left, "equals", 2));
            var slow = To(fist, duration: .31).When(left, "equals", 1);
            slow.InterruptionSource = "source";
            slow.OrderedInterruption = true;
            hand.States[none].Transitions.Add(slow);
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            c.Input(.3, left, 1).Input(.31, left, 2);
            return c.Case;
        }

        // An FX none of whose clips writes a muscle, with a layer resting in a
        // state without a motion or Write Defaults: the layer poses, so the FX
        // covers the Gesture's fingers with the rest from the first frame (measured).
        static Case FxRestsWithoutDefaults()
        {
            var c = new Builder("fxRestsWithoutDefaults", .5);
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            var moved = c.Position(1);
            c.Controller("fx");
            c.Layer("AllParts", mask: Mask(new[] { 7, 8 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true), false);
            var faces = c.Layer("Face");
            c.State(faces, "None", -1, false);
            c.State(faces, "Other", c.Constant(1, true, (moved, 2)), false);
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            return c.Case;
        }

        // One controller without muscles: a layer goes from a state without a
        // motion (Write Defaults) to a clip writing a position and back (back:
        // the clip is the default state), as the controller's base layer or
        // (under) above a layer of one state without a motion. Unity's base
        // layer does not blend the two: the clip shows whole from the first
        // frame of the transition into it, and through the transition out of
        // it and one frame more (M17). Above the base layer they blend.
        static Case BaseLayerNone(string name, bool under, bool back)
        {
            var c = new Builder(name, 1.6);
            var face = c.Parameter("Face", "int");
            var moved = c.Position(1);
            if (under) c.State(c.Layer("Base"), "Idle", -1);
            var layer = c.Layer("Face");
            var first = c.State(layer, back ? "Three" : "None", back ? c.Constant(1, true, (moved, 3)) : -1);
            var second = c.State(layer, back ? "None" : "Three", back ? -1 : c.Constant(1, true, (moved, 3)));
            layer.States[first].Transitions.Add(To(second, duration: .31).When(face, "equals", 1));
            layer.States[second].Transitions.Add(To(first, duration: .29).When(face, "equals", 0));
            c.Input(.3, face, 1).Input(.9, face, 0);
            return c.Case;
        }

        // BaseLayerNone's base layer with a second clip: the transition from
        // the state without a motion to the first clip is interrupted at the
        // given time by the one to the second. The still copy holds the first
        // clip's value whole, and the layer nears the second's from it (M17).
        static Case BaseLayerNoneInterrupted(string name, double at)
        {
            var c = new Builder(name, 1.2);
            var face = c.Parameter("Face", "int");
            var moved = c.Position(1);
            var layer = c.Layer("Face");
            c.State(layer, "None", -1);
            c.State(layer, "Three", c.Constant(1, true, (moved, 3)));
            c.State(layer, "Four", c.Constant(1, true, (moved, 4)));
            var slow = To(1, duration: .31).When(face, "equals", 1);
            slow.InterruptionSource = "source";
            layer.States[0].Transitions.Add(To(2, duration: .29).When(face, "equals", 2));
            layer.States[0].Transitions.Add(slow);
            slow.OrderedInterruption = true;
            c.Input(.3, face, 1).Input(at, face, 2);
            return c.Case;
        }

        // Two controllers without muscles, as VRChat stacks them: one (where)
        // has BaseLayerNone's layer as its base layer or (under) above a layer
        // of one state without a motion, the other rests in a clip writing
        // another position. empty: the layer's first state has an empty clip,
        // which blends as any clip. interrupted: the layer of
        // BaseLayerNoneInterrupted, interrupted a frame after it starts.
        static Case BaseLayerStacked(string name, string where, bool under, bool interrupted, bool empty = false)
        {
            var c = new Builder(name, interrupted ? 1.2 : 1.6);
            var face = c.Parameter("Face", "int");
            var moved = c.Position(1);
            var other = c.Position(1);
            void Rest() => c.State(c.Layer("Rest"), "Rest", c.Constant(1, true, (other, 5)));
            void Moving()
            {
                if (under) c.State(c.Layer("Base"), "Idle", -1);
                var layer = c.Layer("Face");
                var none = c.State(layer, "None", empty ? c.Constant(1, true) : -1);
                var three = c.State(layer, "Three", c.Constant(1, true, (moved, 3)));
                if (!interrupted)
                {
                    layer.States[none].Transitions.Add(To(three, duration: .31).When(face, "equals", 1));
                    layer.States[three].Transitions.Add(To(none, duration: .29).When(face, "equals", 0));
                    return;
                }
                var four = c.State(layer, "Four", c.Constant(1, true, (moved, 4)));
                var slow = To(three, duration: .31).When(face, "equals", 1);
                slow.InterruptionSource = "source";
                layer.States[none].Transitions.Add(slow);
                layer.States[none].Transitions.Add(To(four, duration: .29).When(face, "equals", 2));
            }
            c.Controller("fx");
            if (where == "fx") Moving(); else Rest();
            c.Controller("gesture");
            if (where == "gesture") Moving(); else Rest();
            if (interrupted) c.Input(.3, face, 1).Input(.31, face, 2);
            else c.Input(.3, face, 1).Input(.9, face, 0);
            return c.Case;
        }

        // An FX whose base layer (masked to the fingers) goes between a state
        // without a motion and a fist over the Gesture's hand: the fist shows
        // whole from the first frame of the transition into it, and through
        // the transition out of it and one frame more (M17). interrupt: the
        // transition out of the state without a motion goes to a fist (or,
        // noneFirst, to another state without a motion) and is interrupted a
        // frame after it starts (midway: after 0.15 s) by the one to a point
        // or to a third state without a motion. The still copy holds what the
        // blend showed (the rest when it showed nothing) and counts as a side
        // that holds a value: toward a state without a motion it stays whole
        // to the end of the transition and one frame more.
        static Case BaseLayerHand(string name, string interrupt, bool noneFirst, bool midway)
        {
            var c = new Builder(name, interrupt == null ? 1.6 : 1.3);
            var left = c.Parameter("GestureLeft", "int");
            var leftThumb = c.Muscle(55);
            var leftIndex = c.Muscle(59);
            var moved = c.Position(1);
            c.Controller("fx");
            var hand = c.Layer("Hand", mask: Mask(new[] { 7, 8 }));
            var none = c.State(hand, "None", -1);
            var first = c.State(hand, "First", noneFirst ? -1 : c.Constant(1, true, (leftThumb, .8), (leftIndex, -.6), (moved, 3)));
            if (interrupt == null)
            {
                hand.States[none].Transitions.Add(To(first, duration: .31).When(left, "equals", 1));
                hand.States[first].Transitions.Add(To(none, duration: .29).When(left, "equals", 0));
            }
            else
            {
                var second = c.State(hand, "Second", interrupt == "none" ? -1 : c.Constant(1, true, (leftThumb, .3), (leftIndex, .7), (moved, 4)));
                var slow = To(first, duration: .31).When(left, "equals", 1);
                slow.InterruptionSource = "source";
                slow.OrderedInterruption = true;
                hand.States[none].Transitions.Add(To(second, duration: .29).When(left, "equals", 2));
                hand.States[none].Transitions.Add(slow);
            }
            c.Controller("gesture");
            c.Layer("AllParts", mask: Mask(new[] { 7 }));
            c.State(c.Layer("Left Hand", mask: Mask(new[] { 7 })), "Idle", c.Constant(1, true, (leftThumb, -1.5), (leftIndex, .4)));
            if (interrupt == null) c.Input(.3, left, 1).Input(.9, left, 0);
            else c.Input(.3, left, 1).Input(midway ? .45 : .31, left, 2);
            return c.Case;
        }

        // Rotations far from each other, by the index of the state that holds one.
        static readonly (double X, double Y, double Z)[] Turns = { (60, 0, -80), (-50, 20, 100), (30, 160, -40), (0, -120, 70) };

        // A node's rotation under two controllers, as VRChat stacks them. The
        // Gesture rests in a clip that turns the node (below) or leaves it,
        // and holds a position the upper controller writes wherever it turns
        // the node. The upper controller is the FX, at weight 1, or (sweep)
        // the Action, whose states' Playable Layer Controls move its weight:
        // to 0.5 from the start, to 1 with Go and back to 0.5. Its layer goes
        // from S0 to S1 with Go and back. S1's clip turns the node (written
        // as the quaternion of the other sign), except for "unbound", and S0
        // is, by top:
        //   unbound: a clip, and no clip of the controller turns the node.
        //   defaults: a clip that leaves the node, with Write Defaults.
        //   kept: the same without Write Defaults, in both states.
        //   none, noneUpper: no motion, with Write Defaults; the layer is the
        //     controller's base layer, or above one resting without a motion.
        //   writes: a clip that turns the node another way.
        // humanoid: the Gesture holds a muscle too, so the rig is a humanoid.
        static Case TurnStacked(string name, bool below, string top, bool sweep, bool humanoid = false)
        {
            var c = new Builder(name, 1.8);
            var go = c.Parameter("Go", "bool");
            var turn = c.Turn(5, 10, 15);
            var slid = c.Position(1);
            var moved = c.Position(1);
            var other = c.Position(1);
            var spine = humanoid ? c.Muscle(0) : -1;
            void Top()
            {
                if (top == "noneUpper") c.State(c.Layer("Base"), "Idle", -1);
                var layer = c.Layer("Top");
                var defaults = top != "kept";
                var s0 = c.State(layer, "S0",
                    top == "writes" ? c.Constant(1, true, c.Turned(turn, -50, 20, 100).Append((slid, 3)).ToArray())
                    : top == "none" || top == "noneUpper" ? -1
                    : c.Constant(1, true, (moved, 2)), defaults);
                var s1 = c.State(layer, "S1",
                    top == "unbound" ? c.Constant(1, true, (moved, 3))
                    : c.Constant(1, true, c.Turned(turn, 30, 160, -40, far: true).Append((slid, 4)).ToArray()), defaults);
                layer.States[s0].Transitions.Add(To(s1, duration: .3).When(go, "if"));
                layer.States[s1].Transitions.Add(To(s0, duration: .25).When(go, "ifNot"));
                if (!sweep) return;
                c.PlayableControl(layer, s0, "action", .5, .2);
                c.PlayableControl(layer, s1, "action", 1, .3);
            }
            c.Controller("fx");
            if (!sweep) Top();
            c.Controller("gesture");
            var held = new List<(int, double)> { (other, 5) };
            if (below) held.AddRange(c.Turned(turn, 40, -30, 20).Append((slid, 2)));
            if (humanoid) held.Add((spine, .2));
            c.State(c.Layer("Body"), "Idle", c.Constant(1, true, held.ToArray()));
            if (sweep)
            {
                c.Controller("action");
                Top();
            }
            c.Input(.5, go, 1).Input(1.2, go, 0);
            return c.Case;
        }

        // Three controllers that turn one node: the Gesture rests in a turn,
        // the Action goes from one turn to another with Go and back, its
        // weight to 1 and back to 0 with it, and over them the FX, by fx:
        //   unbound: writes a position only.
        //   kept: goes with Hat from a clip that leaves the node to one that
        //     turns it and back, without Write Defaults.
        //   half: goes with Hat from one turn to another and back, its weight
        //     at 0.5 from the start, to 1 with Hat and back to 0.5.
        static Case TurnStackedThree(string name, string fx)
        {
            var c = new Builder(name, 2);
            var go = c.Parameter("Go", "bool");
            var hat = c.Parameter("Hat", "bool");
            var turn = c.Turn(5, 10, 15);
            var moved = c.Position(1);
            c.Controller("fx");
            var top = c.Layer("Top");
            if (fx == "unbound") c.State(top, "Idle", c.Constant(1, true, (moved, 2)));
            else
            {
                var off = c.State(top, "Off", fx == "kept" ? c.Constant(1, true, (moved, 2)) : c.Constant(1, true, c.Turned(turn, 0, -120, 70)), fx != "kept");
                var on = c.State(top, "On", c.Constant(1, true, c.Turned(turn, 60, 0, -80, far: true)), fx != "kept");
                top.States[off].Transitions.Add(To(on, duration: .2).When(hat, "if"));
                top.States[on].Transitions.Add(To(off, duration: .2).When(hat, "ifNot"));
                if (fx == "half")
                {
                    c.PlayableControl(top, off, "fx", .5, .2);
                    c.PlayableControl(top, on, "fx", 1, .25);
                }
            }
            c.Controller("gesture");
            c.State(c.Layer("Body"), "Idle", c.Constant(1, true, c.Turned(turn, 40, -30, 20)));
            c.Controller("action");
            var action = c.Layer("Action");
            var wait = c.State(action, "Wait", c.Constant(1, true, c.Turned(turn, -50, 20, 100)));
            var wave = c.State(action, "Wave", c.Constant(1, true, c.Turned(turn, 30, 160, -40, far: true)));
            c.PlayableControl(action, wait, "action", 0, .25);
            c.PlayableControl(action, wave, "action", 1, .3);
            action.States[wait].Transitions.Add(To(wave, duration: .2).When(go, "if"));
            action.States[wave].Transitions.Add(To(wait, duration: .2).When(go, "ifNot"));
            c.Input(.3, go, 1).Input(.7, hat, 1).Input(1, go, 0).Input(1.4, hat, 0);
            return c.Case;
        }

        // A direct tree whose children turn a node or leave it: its layer
        // goes with Go from a clip that turns the node to the tree and back.
        // children: T for a child that turns the node, each another way, N
        // for one that writes a position only. weights: the children's, and
        // later theirs from 0.9 s on. lower: a layer below holds the node at
        // one more turn. The rest is no turn, and the turns are far enough
        // apart that the order they are added in shows.
        static Case TurnTree(string name, string children, double[] weights, double[] later, bool writeDefaults, bool lower)
        {
            var c = new Builder(name, 1.6);
            var go = c.Parameter("Go", "bool");
            var turn = c.Turn(0, 0, 0);
            var moved = c.Position(1);
            var turns = new[] { (X: 10.0, Y: 170.0, Z: 0.0), (X: 0.0, Y: -60.0, Z: 20.0), (X: -70.0, Y: 30.0, Z: 110.0) };
            if (lower) c.State(c.Layer("Lower"), "Held", c.Constant(1, true, c.Turned(turn, 0, 90, 45)));
            var layer = c.Layer("Tree");
            var kinds = children.Split(' ');
            var parameters = kinds.Select((_, i) => c.Parameter("W" + i, "float", weights[i])).ToArray();
            var turned = 0;
            var motions = new List<(int, double, double)>();
            for (var i = 0; i < kinds.Length; i++)
            {
                if (kinds[i] == "T")
                {
                    motions.Add((c.Constant(1, true, c.Turned(turn, turns[turned].X, turns[turned].Y, turns[turned].Z)), parameters[i], 1));
                    turned++;
                }
                else motions.Add((c.Constant(1, true, (moved, 2 + i)), parameters[i], 1));
            }
            var off = c.State(layer, "Off", c.Constant(1, true, c.Turned(turn, 80, 0, -60)), writeDefaults);
            var on = c.State(layer, "On", c.Tree("direct", 0, motions.ToArray()), writeDefaults);
            layer.States[off].Transitions.Add(To(on, duration: .25).When(go, "if"));
            layer.States[on].Transitions.Add(To(off, duration: .25).When(go, "ifNot"));
            c.Input(.3, go, 1).Input(1.2, go, 0);
            for (var i = 0; i < kinds.Length; i++) c.Input(.9, parameters[i], later[i]);
            return c.Case;
        }

        // BaseLayerNone and BaseLayerNoneInterrupted with a node's rotation:
        // one controller whose layer (under: above a layer of one state
        // without a motion) goes with Face from a state without a motion
        // (Write Defaults) to a clip that turns a node; at the time, Face
        // becomes next: 0 takes it back, and 2 interrupts the transition with
        // the one to a second turn.
        static Case BaseLayerTurn(string name, bool under, double at, int next)
        {
            var c = new Builder(name, next == 0 ? 1.6 : 1.2);
            var face = c.Parameter("Face", "int");
            var turn = c.Turn(5, 10, 15);
            if (under) c.State(c.Layer("Base"), "Idle", -1);
            var layer = c.Layer("Face");
            c.State(layer, "None", -1);
            c.State(layer, "First", c.Constant(1, true, c.Turned(turn, Turns[1].X, Turns[1].Y, Turns[1].Z)));
            var slow = To(1, duration: .31).When(face, "equals", 1);
            if (next == 0)
            {
                layer.States[0].Transitions.Add(slow);
                layer.States[1].Transitions.Add(To(0, duration: .29).When(face, "equals", 0));
            }
            else
            {
                c.State(layer, "Second", c.Constant(1, true, c.Turned(turn, Turns[2].X, Turns[2].Y, Turns[2].Z, far: true)));
                slow.InterruptionSource = "source";
                slow.OrderedInterruption = true;
                layer.States[0].Transitions.Add(To(2, duration: .29).When(face, "equals", 2));
                layer.States[0].Transitions.Add(slow);
            }
            c.Input(.3, face, 1).Input(at, face, next);
            return c.Case;
        }

        // What an upper controller covers of the Gesture, which rests in a
        // clip that turns a node and holds two positions, a blend shape and
        // a GameObject on. Only the turn and the first position (in Turns)
        // are written by a clip of the upper controller: the FX at weight 1
        // or (sweep) the Action, which goes to weight 0.5 from the start.
        // Its layer Top goes with Go from S0 to S1 and back, by top:
        //   keptEmpty, keptNone: S0 an empty clip or no motion, S1 Turns,
        //     both without Write Defaults.
        //   onThenOff, offThenOn: S0 a clip that leaves them, S1 Turns; one
        //     with Write Defaults and the other without.
        //   bothLeave: S0 and S1 clips that leave them, with Write Defaults
        //     (a state never entered has Turns).
        //   treeZero: one state, a direct tree of a clip that leaves them
        //     and Turns by Mix, which goes from 0 to 0.5 and back.
        //   upper...: Top rests in a clip that leaves them, with Write
        //     Defaults, and a layer above it at weight 0 (Zero), 0.5 (Half)
        //     or 1 goes from a clip that leaves them to Turns, with Write
        //     Defaults or (Kept) without.
        //   keptMasked: as upperKept, the upper layer's mask naming only the
        //     position its own clips write.
        //   noneKeptOn: S0 no motion without Write Defaults, S1 Turns with them.
        //   keptNoneAgain: as keptNone, and once back in S0, which then keeps
        //     S1's values, the layer goes on to a clip that writes others.
        //   copy...: S0's transition to S1 (Turns) is interrupted midway by
        //     one to a clip that leaves them, with Write Defaults; Kept: S0
        //     is a clip that leaves them without Write Defaults and S1 has
        //     them; Defaults: S0 has Write Defaults and S1 none. Upper: in a
        //     layer above one resting in a state without a motion.
        static Case CoverOwn(string name, string top, bool sweep = false, bool alone = false)
        {
            var c = new Builder(name, 1.8);
            var go = c.Parameter("Go", "bool");
            var one = c.Parameter("One", "float", 1);
            var mix = c.Parameter("Mix", "float");
            var turn = c.Turn(5, 10, 15);
            var shared = c.Position(1);
            var moved = c.Position(1);
            var second = c.Position(1);
            var other = c.Position(1);
            var shape = c.Morph(0);
            var shown = c.Target(0, active: true);
            int Leaves(double value) => c.Constant(1, true, (moved, value));
            int Turns() => c.Constant(1, true, c.Turned(turn, 30, 160, -40, far: true).Append((shared, 4)).ToArray());
            void Switch(AvatarAnimatorData.Layer layer, int off, int on)
            {
                layer.States[off].Transitions.Add(To(on, duration: .3).When(go, "if"));
                layer.States[on].Transitions.Add(To(off, duration: .25).When(go, "ifNot"));
            }
            void Top()
            {
                var layer = c.Layer("Top");
                switch (top)
                {
                    case "keptEmpty": Switch(layer, c.State(layer, "S0", c.Constant(1, true), false), c.State(layer, "S1", Turns(), false)); break;
                    case "keptNone": Switch(layer, c.State(layer, "S0", -1, false), c.State(layer, "S1", Turns(), false)); break;
                    case "onThenOff": Switch(layer, c.State(layer, "S0", Leaves(2)), c.State(layer, "S1", Turns(), false)); break;
                    case "offThenOn": Switch(layer, c.State(layer, "S0", Leaves(2), false), c.State(layer, "S1", Turns())); break;
                    case "noneKeptOn": Switch(layer, c.State(layer, "S0", -1, false), c.State(layer, "S1", Turns())); break;
                    case "keptNoneAgain":
                        var none = c.State(layer, "S0", -1, false);
                        Switch(layer, none, c.State(layer, "S1", Turns(), false));
                        layer.States[none].Transitions.Add(To(c.State(layer, "S2", c.Constant(1, true, c.Turned(turn, -50, 20, 100).Append((shared, 7)).ToArray()), false), duration: .29).When(mix, "greater", .25));
                        break;
                    case "copyKept":
                    case "copyDefaults":
                    case "copyKeptUpper":
                    case "copyDefaultsUpper":
                        if (top.EndsWith("Upper"))
                        {
                            c.State(layer, "Idle", -1);
                            layer = c.Layer("Upper");
                        }
                        var kept = top.StartsWith("copyKept");
                        var from = c.State(layer, "S0", Leaves(2), !kept);
                        var slow = To(c.State(layer, "S1", Turns(), kept), duration: .31).When(go, "if");
                        slow.InterruptionSource = "source";
                        slow.OrderedInterruption = true;
                        layer.States[from].Transitions.Add(To(c.State(layer, "S2", Leaves(3)), duration: .29).When(mix, "greater", .25));
                        layer.States[from].Transitions.Add(slow);
                        break;
                    case "bothLeave":
                        Switch(layer, c.State(layer, "S0", Leaves(2)), c.State(layer, "S1", Leaves(3)));
                        c.State(layer, "Never", Turns());
                        break;
                    case "treeZero":
                        c.State(layer, "S0", c.Tree("direct", 0, (Leaves(2), one, 1), (Turns(), mix, 1)));
                        break;
                    default:
                        c.State(layer, "Rest", Leaves(2));
                        var defaults = !top.EndsWith("Kept") && top != "keptMasked";
                        var upper = c.Layer("Upper", top.StartsWith("upperZero") ? 0 : top.StartsWith("upperHalf") ? .5 : 1,
                            top == "keptMasked" ? Mask(new int[0], new[] { c.Case.Data.Targets[second].Node }) : null);
                        Switch(upper, c.State(upper, "S0", c.Constant(1, true, (second, 2)), defaults),
                            c.State(upper, "S1", top == "keptMasked" ? c.Constant(1, true, (second, 3)) : Turns(), defaults));
                        break;
                }
                if (sweep) c.PlayableControl(layer, 0, "action", .5, .2);
            }
            c.Controller("fx");
            if (!sweep) Top();
            if (!alone)
            {
                c.Controller("gesture");
                c.State(c.Layer("Body"), "Idle", c.Constant(1, true, c.Turned(turn, 40, -30, 20).Concat(new[] { (shared, 2.0), (other, 5.0), (shape, 40.0), (shown, 1.0) }).ToArray()));
            }
            if (sweep)
            {
                c.Controller("action");
                Top();
            }
            if (top.StartsWith("copy")) c.Input(.5, go, 1).Input(.65, mix, .5);
            else if (top == "keptNoneAgain") c.Input(.5, go, 1).Input(1.2, go, 0).Input(1.5, mix, .5);
            else c.Input(.5, go, 1).Input(1.2, go, 0).Input(.5, mix, .5).Input(1.2, mix, 0);
            return c.Case;
        }

        // Three controllers: the Gesture rests in a clip that turns a node
        // and holds two positions; the Action, without Write Defaults, goes
        // with Go from an empty clip to one that turns the node and back,
        // its weight to 1 and back to 0 with it; the FX, with Write
        // Defaults, goes with Hat from a clip that leaves the node to one
        // that turns it and back.
        static Case CoverThree(string name)
        {
            var c = new Builder(name, 2.2);
            var go = c.Parameter("Go", "bool");
            var hat = c.Parameter("Hat", "bool");
            var turn = c.Turn(5, 10, 15);
            var shared = c.Position(1);
            var moved = c.Position(1);
            var other = c.Position(1);
            c.Controller("fx");
            var top = c.Layer("Top");
            var off = c.State(top, "Off", c.Constant(1, true, (moved, 2)));
            var on = c.State(top, "On", c.Constant(1, true, c.Turned(turn, 0, -120, 70).Append((shared, 6)).ToArray()));
            top.States[off].Transitions.Add(To(on, duration: .21).When(hat, "if"));
            top.States[on].Transitions.Add(To(off, duration: .21).When(hat, "ifNot"));
            c.Controller("gesture");
            c.State(c.Layer("Body"), "Idle", c.Constant(1, true, c.Turned(turn, 40, -30, 20).Concat(new[] { (shared, 2.0), (other, 5.0) }).ToArray()));
            c.Controller("action");
            var action = c.Layer("Action");
            var wait = c.State(action, "Wait", c.Constant(1, true), false);
            var wave = c.State(action, "Wave", c.Constant(1, true, c.Turned(turn, 30, 160, -40, far: true).Append((shared, 4)).ToArray()), false);
            c.PlayableControl(action, wait, "action", 0, .25);
            c.PlayableControl(action, wave, "action", 1, .3);
            action.States[wait].Transitions.Add(To(wave, duration: .21).When(go, "if"));
            action.States[wave].Transitions.Add(To(wait, duration: .21).When(go, "ifNot"));
            c.Input(.3, go, 1).Input(.8, hat, 1).Input(1.2, go, 0).Input(1.7, hat, 0);
            return c.Case;
        }

        // A Gesture without Write Defaults under an FX with them: the Gesture
        // goes with Step from a clip that turns a node and holds a position
        // to a clip that leaves both (none: to a state without a motion),
        // and keeps them. The FX then goes with Go from a clip that leaves
        // them to one that writes them, and back.
        static Case CoverLowerKept(string name, bool none)
        {
            var c = new Builder(name, 2);
            var go = c.Parameter("Go", "bool");
            var step = c.Parameter("Step", "bool");
            var turn = c.Turn(5, 10, 15);
            var shared = c.Position(1);
            var moved = c.Position(1);
            var other = c.Position(1);
            c.Controller("fx");
            var top = c.Layer("Top");
            var off = c.State(top, "Off", c.Constant(1, true, (moved, 2)));
            var on = c.State(top, "On", c.Constant(1, true, c.Turned(turn, 30, 160, -40, far: true).Append((shared, 4)).ToArray()));
            top.States[off].Transitions.Add(To(on, duration: .21).When(go, "if"));
            top.States[on].Transitions.Add(To(off, duration: .21).When(go, "ifNot"));
            c.Controller("gesture");
            var body = c.Layer("Body");
            var a = c.State(body, "A", c.Constant(1, true, c.Turned(turn, 40, -30, 20).Concat(new[] { (shared, 2.0), (other, 5.0) }).ToArray()), false);
            var b = c.State(body, "B", none ? -1 : c.Constant(1, true, (other, 6)), false);
            body.States[a].Transitions.Add(To(b, duration: .1).When(step, "if"));
            c.Input(.3, step, 1).Input(.7, go, 1).Input(1.3, go, 0);
            return c.Case;
        }

        // The body parts a mask lets move and, unless null, the nodes of the
        // transforms it lets move (it names the others too).
        static AvatarAnimatorData.Mask Mask(int[] humanoid, int[] nodes = null)
        {
            var mask = new AvatarAnimatorData.Mask();
            mask.Humanoid.AddRange(humanoid);
            if (nodes != null) mask.Nodes = new List<int>(nodes);
            return mask;
        }

        static AvatarAnimatorData.Transition To(int state, double duration = 0, bool exitTime = false, double at = 0, bool fixedDuration = true) =>
            new AvatarAnimatorData.Transition { ToState = state, Timed = true, Duration = duration, HasFixedDuration = fixedDuration, HasExitTime = exitTime, ExitTime = at };

        static AvatarAnimatorData.Transition When(this AvatarAnimatorData.Transition transition, int parameter, string mode, double threshold = 0)
        {
            transition.Conditions.Add(new AvatarAnimatorData.Condition { Parameter = parameter, Mode = mode, Threshold = threshold });
            return transition;
        }

        sealed class Builder
        {
            internal readonly Case Case;
            AvatarAnimatorData Data => Case.Data;
            AvatarAnimatorData.Controller controller;

            internal Builder(string name, double seconds) { Case = new Case { Name = name, Seconds = seconds }; }

            internal Builder Input(double time, int parameter, double value) { Case.Inputs.Add((time, parameter, value)); return this; }

            internal Builder Weight(double time, int layer, double weight) { Case.LayerWeights.Add((time, layer, weight)); return this; }

            internal int Parameter(string name, string type, double value = 0)
            {
                Data.Parameters.Add(new AvatarAnimatorData.Parameter { Name = name, Type = type, Default = value, Origin = "animator" });
                return Data.Parameters.Count - 1;
            }

            internal int Target(int rest, bool active = false)
            {
                Data.Targets.Add(new AvatarAnimatorData.Target { Node = Data.Targets.Count, Rest = rest });
                if (active) Case.ActiveTargets.Add(Data.Targets.Count - 1);
                return Data.Targets.Count - 1;
            }

            // The x of a node's position, which a transform mask filters.
            internal int Position(int rest)
            {
                Data.Targets.Add(new AvatarAnimatorData.Target { Node = Data.Targets.Count, Property = "translation", Channel = "x", Rest = rest });
                return Data.Targets.Count - 1;
            }

            // A node's rotation, resting at the Euler angles: its four
            // quaternion targets, the first of which is returned.
            internal int Turn(double x, double y, double z)
            {
                var node = Data.Targets.Count;
                var rest = Quaternion(x, y, z);
                for (var k = 0; k < 4; k++)
                    Data.Targets.Add(new AvatarAnimatorData.Target { Node = node, Property = "rotation", Channel = AvatarAnimatorData.QuaternionChannels[k], Rest = rest[k] });
                return node;
            }

            // The tracks that hold a turn at the Euler angles; far: as the
            // quaternion of the other sign, which is the same rotation.
            internal (int Target, double Value)[] Turned(int turn, double x, double y, double z, bool far = false) =>
                Quaternion(x, y, z).Select((value, k) => (turn + k, far ? -value : value)).ToArray();

            // A node's first blend shape, which Unity plays on a SkinnedMeshRenderer.
            internal int Morph(int rest)
            {
                Data.Targets.Add(new AvatarAnimatorData.Target { Node = Data.Targets.Count, Property = "morph", Rest = rest, End = 100 });
                return Data.Targets.Count - 1;
            }

            // A Humanoid muscle (HumanTrait.MuscleName's index) at the T-pose's 0.
            internal int Muscle(int muscle)
            {
                Data.Targets.Add(new AvatarAnimatorData.Target { Node = -1, Property = "muscle", Muscle = muscle, Rest = 0 });
                return Data.Targets.Count - 1;
            }

            // The layers after this go to a new controller of the playable.
            internal Builder Controller(string playable)
            {
                controller = new AvatarAnimatorData.Controller { Playable = playable };
                Data.Controllers.Add(controller);
                return this;
            }

            // A parameter a clip animates, at the controller's default.
            internal int ParameterTarget(int parameter)
            {
                Data.Targets.Add(new AvatarAnimatorData.Target { Node = -1, Property = "parameter", Parameter = parameter, Rest = Data.Parameters[parameter].Default });
                return Data.Targets.Count - 1;
            }

            internal int Constant(double duration, bool loop, params (int Target, double Value)[] tracks)
            {
                var clip = Clip(duration, loop);
                foreach (var (target, value) in tracks)
                {
                    var curve = new ExpressionAnimationData.Curve();
                    curve.Keys.Add(new ExpressionAnimationData.Key { Time = 0, Value = value, InTangent = 0, OutTangent = 0 });
                    if (duration > 0) curve.Keys.Add(new ExpressionAnimationData.Key { Time = duration, Value = value, InTangent = 0, OutTangent = 0 });
                    Track(clip, target, curve);
                }
                return Motion(clip);
            }

            // A straight line from start to end over the clip.
            internal int Ramp(double duration, bool loop, int target, double start, double end)
            {
                var clip = Clip(duration, loop);
                var slope = (end - start) / duration;
                var curve = new ExpressionAnimationData.Curve();
                curve.Keys.Add(new ExpressionAnimationData.Key { Time = 0, Value = start, InTangent = slope, OutTangent = slope });
                curve.Keys.Add(new ExpressionAnimationData.Key { Time = duration, Value = end, InTangent = slope, OutTangent = slope });
                Track(clip, target, curve);
                return Motion(clip);
            }

            AvatarAnimatorData.Clip Clip(double duration, bool loop)
            {
                var clip = new AvatarAnimatorData.Clip { Name = "Clip " + Data.Clips.Count, Duration = duration, Loop = loop };
                Data.Clips.Add(clip);
                return clip;
            }

            static void Track(AvatarAnimatorData.Clip clip, int target, ExpressionAnimationData.Curve curve)
            {
                var track = new AvatarAnimatorData.Track { Target = target };
                track.Curves.Add(curve);
                clip.Tracks.Add(track);
            }

            int Motion(AvatarAnimatorData.Clip clip)
            {
                Data.Motions.Add(new AvatarAnimatorData.Motion { Type = "clip", Clip = Data.Clips.IndexOf(clip) });
                return Data.Motions.Count - 1;
            }

            // Children are (motion, threshold or direct parameter, time scale).
            internal int Tree(string blendType, int parameter, params (int Motion, double Threshold, double TimeScale)[] children)
            {
                var tree = new AvatarAnimatorData.Motion { Type = "blendTree", BlendType = blendType };
                if (blendType == "1d") tree.Parameters.Add(parameter);
                foreach (var (motion, threshold, timeScale) in children)
                {
                    var child = new AvatarAnimatorData.Child { Motion = motion, TimeScale = timeScale };
                    if (blendType == "direct") child.DirectParameter = (int)threshold;
                    else child.Threshold = threshold;
                    tree.Children.Add(child);
                }
                Data.Motions.Add(tree);
                return Data.Motions.Count - 1;
            }

            // Children are (motion, x, y, time scale).
            internal int Tree2D(string blendType, int x, int y, params (int Motion, double X, double Y, double TimeScale)[] children)
            {
                var tree = new AvatarAnimatorData.Motion { Type = "blendTree", BlendType = blendType };
                tree.Parameters.Add(x);
                tree.Parameters.Add(y);
                foreach (var child in children)
                    tree.Children.Add(new AvatarAnimatorData.Child { Motion = child.Motion, X = child.X, Y = child.Y, TimeScale = child.TimeScale });
                Data.Motions.Add(tree);
                return Data.Motions.Count - 1;
            }

            // A Freeform Cartesian tree with a child at each position, and a target for each child's weight.
            internal int Weights(int x, int y, params (double X, double Y)[] positions) => Weights("2dFreeformCartesian", x, y, positions);

            internal int Weights(string blendType, int x, int y, params (double X, double Y)[] positions)
            {
                var targets = positions.Select(_ => Target(0)).ToArray();
                return Tree2D(blendType, x, y, positions.Select((position, i) =>
                    (Constant(1, true, targets.Select((target, t) => (target, t == i ? 1.0 : 0.0)).ToArray()), position.X, position.Y, 1.0)).ToArray());
            }

            internal AvatarAnimatorData.Layer Layer(string name, double weight = 1, AvatarAnimatorData.Mask mask = null)
            {
                if (controller == null) { controller = new AvatarAnimatorData.Controller(); Data.Controllers.Add(controller); }
                var layer = new AvatarAnimatorData.Layer { Name = name, Weight = controller.Layers.Count == 0 ? 1 : weight, Mask = mask };
                layer.Machines.Add(new AvatarAnimatorData.Machine { Name = name });
                controller.Layers.Add(layer);
                return layer;
            }

            // A Parameter Driver on the state that sets each parameter.
            internal void Driver(AvatarAnimatorData.Layer layer, int state, params (int Parameter, double Value)[] sets)
            {
                var behaviour = new AvatarAnimatorData.Behaviour { Type = "parameterDriver" };
                foreach (var (parameter, value) in sets) behaviour.Operations.Add(new AvatarAnimatorData.Operation { Type = "set", Parameter = parameter, Value = value });
                layer.States[state].Behaviours.Add(behaviour);
            }

            // A Playable Layer Control on the state.
            internal void PlayableControl(AvatarAnimatorData.Layer layer, int state, string playable, double goal, double duration) =>
                layer.States[state].Behaviours.Add(new AvatarAnimatorData.Behaviour { Type = "playableLayerControl", Playable = playable, GoalWeight = goal, BlendDuration = duration });

            internal int State(AvatarAnimatorData.Layer layer, string name, int motion, bool writeDefaults = true, int machine = 0)
            {
                layer.States.Add(new AvatarAnimatorData.State { Name = name, Machine = machine, Motion = motion, WriteDefaults = writeDefaults });
                var index = layer.States.Count - 1;
                if (layer.Machines[machine].DefaultState < 0) layer.Machines[machine].DefaultState = index;
                return index;
            }
        }
    }
}
