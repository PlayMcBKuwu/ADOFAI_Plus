using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ADOFAIPlus
{
    public static partial class Patches
    {
        private sealed class FloorColorState
        {
            public TrackColorType Type;
            public Color Special1, Special2, Face, Deselected, Top, Bottom;
        }

        private static readonly Dictionary<scrFloor, FloorColorState> OriginalFloorColors =
            new Dictionary<scrFloor, FloorColorState>();

        private static void RememberFloorState(scrFloor floor)
        {
            if (OriginalFloorColors.ContainsKey(floor)) return;
            OriginalFloorColors[floor] = new FloorColorState {
                Type = floor.specialColorType, Special1 = floor.specialColor1, Special2 = floor.specialColor2,
                Face = floor.floorRenderer != null ? floor.floorRenderer.color : Color.white,
                Deselected = floor.floorRenderer != null ? floor.floorRenderer.deselectedColor : Color.white,
                Top = floor.topGlow != null ? floor.topGlow.color : Color.white,
                Bottom = floor.bottomGlow != null ? floor.bottomGlow.color : Color.white
            };
        }

        private static void RestoreColoredFloorStates()
        {
            // ClearColoredFloors removes the override map before restoration, so ColorFloor
            // cannot immediately reapply the previous attempt's judgment color.
            foreach (KeyValuePair<scrFloor, FloorColorState> entry in OriginalFloorColors)
            {
                scrFloor floor = entry.Key;
                if (floor == null) continue;
                FloorColorState state = entry.Value;
                floor.specialColorType = state.Type;
                floor.specialColor1 = state.Special1;
                floor.specialColor2 = state.Special2;
                if (floor.floorRenderer != null)
                {
                    floor.floorRenderer.color = state.Face;
                    floor.floorRenderer.deselectedColor = state.Deselected;
                }
                if (floor.topGlow != null) floor.topGlow.color = state.Top;
                if (floor.bottomGlow != null) floor.bottomGlow.color = state.Bottom;
            }
            OriginalFloorColors.Clear();
            CurrentIndicator = null;
            _hasCachedHitParams = false;
        }

        [HarmonyPatch(typeof(scrPlayer), "Rewind")]
        public static class Patch_Indicator_Rewind
        {
            public static void Prefix() { ClearColoredFloors(); }
        }

        // This is a single-use token consumed by exactly one Hit invocation.
        // A nested Hit from Die() cannot inherit the outer input's provenance.
        [ThreadStatic] private static scrPlayer _pendingIndicatorInput;
        [ThreadStatic] private static bool _indicatorHitHasInput;

        public static bool HitWithIndicatorInput(scrPlayer player, long? hitTick, bool isAuto)
        {
            scrPlayer previous = _pendingIndicatorInput;
            _pendingIndicatorInput = player;
            try { return player.Hit(hitTick, isAuto); }
            finally { _pendingIndicatorInput = previous; }
        }

        [HarmonyPatch(typeof(scrPlayer), "Hit")]
        public static class Patch_Indicator_HitSource
        {
            [HarmonyPriority(Priority.First)]
            public static void Prefix(scrPlayer __instance, out bool __state)
            {
                __state = _indicatorHitHasInput;
                _indicatorHitHasInput = !ReferenceEquals(__instance, null) &&
                    ReferenceEquals(_pendingIndicatorInput, __instance);
                _pendingIndicatorInput = null;
                CurrentIndicator = null;
                _hasCachedHitParams = false;
            }

            public static void Finalizer(bool __state)
            {
                _indicatorHitHasInput = __state;
            }
        }

        [HarmonyPatch]
        public static class Patch_Indicator_InputCallSites
        {
            public static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(scrPlayer), "UpdateHoldKeys");
                yield return AccessTools.Method(typeof(scrPlayer), "UpdateHoldBehavior");
                yield return AccessTools.Method(typeof(scrPlayer), "OttoHoldHit");
            }

            public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
            {
                MethodInfo hit = AccessTools.Method(typeof(scrPlayer), "Hit");
                MethodInfo wrapper = AccessTools.Method(typeof(Patches), "HitWithIndicatorInput");
                int replaced = 0;
                foreach (CodeInstruction instruction in instructions)
                {
                    if (instruction.Calls(hit))
                    {
                        // Same stack signature; keep all existing labels and exception blocks.
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = wrapper;
                        replaced++;
                    }
                    yield return instruction;
                }
                if (replaced == 0)
                    throw new InvalidOperationException("No player Hit call found for indicator input tracking.");
            }
        }
    }
}
