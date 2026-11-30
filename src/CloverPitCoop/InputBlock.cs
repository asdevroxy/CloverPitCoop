using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Panik;

namespace CloverPitCoop
{
    /// <summary>While the co-op menu is open, the game sees no button presses or axis movement.</summary>
    internal static class InputBlock
    {
        public static bool Blocked;

        private static IEnumerable<MethodBase> Find(Type returns, params string[] names)
        {
            foreach (var m in AccessTools.GetDeclaredMethods(typeof(Controls)))
            {
                if (m.ReturnType != returns || Array.IndexOf(names, m.Name) < 0) continue;
                var ps = m.GetParameters();
                if (ps.Length > 0 && ps[0].ParameterType == typeof(Controls.PlayerExt)) yield return m;
            }
        }

        [HarmonyPatch]
        private static class Buttons
        {
            private static IEnumerable<MethodBase> TargetMethods() => Find(typeof(bool), "ActionButton_PressedGet", "ActionButton_ReleasedGet", "ActionButton_HoldGet");
            private static bool Prefix(ref bool __result) { if (!Blocked) return true; __result = false; return false; }
        }

        [HarmonyPatch]
        private static class Axes
        {
            private static IEnumerable<MethodBase> TargetMethods() => Find(typeof(float), "ActionAxis_GetValue", "ActionAxisPair_GetValue", "MouseAxis_ValueGet", "JoystickAxis_ValueGet");
            private static bool Prefix(ref float __result) { if (!Blocked) return true; __result = 0f; return false; }
        }
    }
}
